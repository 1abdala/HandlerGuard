using HandlerGuard.Core.Faults;

namespace HandlerGuard.Core.Simulation;

public sealed partial class SimulationEngine
{
    private double _vacuumFiltered;
    private double _vacuumOnTime;
    private double _currentLowPass;
    private double _temperature;
    private double _prevArmX;
    private double _prevArmZ;
    private double _runTime;
    private double _upTime;
    private readonly Dictionary<string, double> _conditionOn = [];
    private readonly Dictionary<string, double> _conditionOff = [];

    private void ResetTelemetryState()
    {
        _vacuumFiltered = 0;
        _vacuumOnTime = 0;
        _currentLowPass = _o.MotorTypicalA;
        _temperature = _o.TemperatureBaselineC;
        _prevArmX = _armX;
        _prevArmZ = _armZ;
        _runTime = 0;
        _upTime = 0;
        _conditionOn.Clear();
        _conditionOff.Clear();
        _latest = new TelemetrySample(
            0,
            _startedAt,
            0,
            false,
            false,
            _o.MotorIdleA / 2,
            _armX,
            _armZ,
            _o.PositioningErrorUm,
            _o.TemperatureBaselineC,
            _o.VisionResponseMs,
            0,
            100,
            true,
            TestStatus.None,
            100,
            true);
    }

    /// <summary>Effects of the currently injected fault. Suppressed once a recovery has physically repaired it.</summary>
    private FaultEffects CurrentFaultEffects()
    {
        if (_injected is null || _recovery is { RepairApplied: true })
        {
            return FaultEffects.None;
        }

        return FaultCatalog.Evaluate(_injected.Type, SimTime - _injected.InjectedAt, _o);
    }

    private TelemetrySample GenerateTelemetry(double dt)
    {
        var fx = CurrentFaultEffects();
        var state = _sm.Current;
        var operating = state is not (MachineState.Idle or MachineState.Faulted or MachineState.Recovering);

        // Gantry motor: load follows axis speed (derived from the actual arm motion, not invented).
        var vx = Math.Abs(_armX - _prevArmX) / dt;
        var vz = Math.Abs(_armZ - _prevArmZ) / dt;
        _prevArmX = _armX;
        _prevArmZ = _armZ;
        var activity = Math.Clamp((vx / 900.0) + (vz / 300.0), 0, 1);
        var baseCurrent = operating ? _o.MotorIdleA : _o.MotorIdleA / 2;
        var current = Math.Max(0, baseCurrent + (_o.MotorLoadA * activity) + (operating ? fx.MotorCurrentAddA : 0) + (_o.MotorNoiseA * _rng.NextGaussian()));

        // Vacuum: first-order build-up/decay towards the commanded level, reduced by any leak.
        var target = _vacuumCommand ? Math.Max(0, _o.VacuumHoldKpa - fx.VacuumDropKpa) : 0;
        var tau = _vacuumCommand ? 0.1 : 0.15;
        _vacuumFiltered += (target - _vacuumFiltered) * (1 - Math.Exp(-dt / tau));
        _vacuumOnTime = _vacuumCommand ? _vacuumOnTime + dt : 0;
        var vacNoise = _o.VacuumNoiseKpa * _rng.NextGaussian();
        var vacuum = Math.Max(0, _vacuumFiltered + (_vacuumFiltered > 1 ? vacNoise : 0));

        var positioning = Math.Max(0, _o.PositioningErrorUm + (_o.PositioningNoiseUm * _rng.NextGaussian()) + fx.PositionErrorAddUm);

        // Temperature: slow first-order response to motor load plus friction heating from positioning drift.
        _currentLowPass += (current - _currentLowPass) * (1 - Math.Exp(-dt / 5.0));
        var tempTarget = _o.AmbientC + (10.0 * (_currentLowPass / _o.MotorTypicalA)) + (0.2 * fx.PositionErrorAddUm);
        _temperature += (tempTarget - _temperature) * (1 - Math.Exp(-dt / 25.0));
        var temperature = _temperature + (_o.TemperatureNoiseC * _rng.NextGaussian());

        var vision = Math.Max(1, _o.VisionResponseMs + (_o.VisionNoiseMs * _rng.NextGaussian()) + fx.VisionAddMs);

        _runTime += dt;
        var available = state is not (MachineState.Faulted or MachineState.Recovering);
        if (available)
        {
            _upTime += dt;
        }

        var window = _pickWindow.Count == 0 ? 100.0 : 100.0 * _pickWindow.Count(x => x) / _pickWindow.Count;

        _latest = new TelemetrySample(
            Math.Round(SimTime, 3),
            NowSim,
            Math.Round(vacuum, 2),
            _vacuumCommand,
            _vacuumCommand && _vacuumOnTime >= 0.35,
            Math.Round(current, 3),
            Math.Round(_armX, 2),
            Math.Round(_armZ, 2),
            Math.Round(positioning, 2),
            Math.Round(temperature, 2),
            Math.Round(vision, 1),
            Math.Round(_lastCycleTime, 2),
            Math.Round(window, 1),
            _lastPickOk,
            _testStatus,
            Math.Round(100.0 * _upTime / _runTime, 2),
            available);

        _telemetry.Add(_latest);
        if (_telemetry.Count > MaxTelemetry)
        {
            _telemetry.RemoveRange(0, _telemetry.Count - MaxTelemetry);
        }

        return _latest;
    }

    // ----- Monitors: turn telemetry into alarms and (for fault-level conditions) machine faults -----

    private void EvaluateMonitors(TelemetrySample s, double dt)
    {
        // Vacuum is only meaningful while the gripper holds vacuum and it has stabilised.
        if (s.VacuumStable)
        {
            var v = _vacuumFiltered;
            Watch(FaultCatalog.AlarmVacLow, v < _o.VacuumWarnKpa, dt, AlarmSeverity.Warning, ComponentId.PickArm, $"Hold vacuum low: {v:F1} kPa (baseline {_o.VacuumHoldKpa:F0} kPa, warn < {_o.VacuumWarnKpa:F0} kPa).");
            if (Watch(FaultCatalog.AlarmVacLeak, v < _o.VacuumFaultKpa, dt, AlarmSeverity.Fault, ComponentId.PickArm, $"Vacuum leak: hold vacuum {v:F1} kPa below fault limit {_o.VacuumFaultKpa:F0} kPa.", latch: true))
            {
                TripFault("vacuum leak");
                return;
            }
        }

        Watch(FaultCatalog.AlarmPosWarn, s.PositioningErrorUm > _o.PositioningWarnUm, dt, AlarmSeverity.Warning, ComponentId.PositioningStage, $"Positioning error {s.PositioningErrorUm:F1} µm exceeds warning limit {_o.PositioningWarnUm:F0} µm (misalignment).");
        Watch(FaultCatalog.AlarmMotorHigh, s.MotorCurrentA > _o.MotorWarnA, dt, AlarmSeverity.Warning, ComponentId.GantryAxis, $"Gantry motor current {s.MotorCurrentA:F2} A above {_o.MotorWarnA:F1} A.");
        Watch(FaultCatalog.AlarmTempHigh, s.TemperatureC > _o.TemperatureWarnC, dt, AlarmSeverity.Warning, ComponentId.GantryAxis, $"Axis temperature {s.TemperatureC:F1} °C above {_o.TemperatureWarnC:F0} °C.");
        Watch(FaultCatalog.AlarmVisionSlow, s.VisionResponseMs > _o.VisionWarnMs, dt, AlarmSeverity.Warning, ComponentId.VisionCamera, $"Vision response {s.VisionResponseMs:F0} ms exceeds {_o.VisionWarnMs:F0} ms.");
        if (_lastCycleTime > 0)
        {
            Watch(FaultCatalog.AlarmCycleTimeHigh, _lastCycleTime > _o.CycleTimeWarnSec, dt, AlarmSeverity.Warning, ComponentId.GantryAxis, $"Cycle time {_lastCycleTime:F1} s exceeds {_o.CycleTimeWarnSec:F1} s.");
        }

        if (Watch(FaultCatalog.AlarmAxisDrift, s.PositioningErrorUm > _o.PositioningFaultUm, dt, AlarmSeverity.Fault, ComponentId.PositioningStage, $"Axis drift: positioning error {s.PositioningErrorUm:F1} µm exceeds fault limit {_o.PositioningFaultUm:F0} µm.", latch: true))
        {
            TripFault("axis positioning drift");
        }
    }

    /// <summary>
    /// Debounced alarm monitor. Raises <paramref name="code"/> after the condition has held for the debounce time;
    /// clears (unless latched) after it has been false for one second. Returns true when a latched fault alarm was just raised.
    /// </summary>
    private bool Watch(string code, bool condition, double dt, AlarmSeverity severity, ComponentId component, string message, bool latch = false)
    {
        _conditionOn.TryGetValue(code, out var on);
        _conditionOff.TryGetValue(code, out var off);
        if (condition)
        {
            on += dt;
            off = 0;
        }
        else
        {
            on = 0;
            off += dt;
        }

        _conditionOn[code] = on;
        _conditionOff[code] = off;

        if (condition && on >= _o.DebounceSeconds && !_alarms.IsActive(code))
        {
            RaiseAlarm(code, severity, component, message);
            return latch;
        }

        if (!condition && !latch && off >= 1.0 && _alarms.IsActive(code))
        {
            ClearAlarm(code, "condition cleared");
        }

        return false;
    }
}
