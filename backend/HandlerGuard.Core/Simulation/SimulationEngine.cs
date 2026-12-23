using HandlerGuard.Core.Common;
using HandlerGuard.Core.Faults;

namespace HandlerGuard.Core.Simulation;

/// <summary>
/// Deterministic, tick-driven simulation of a semiconductor test handler. It owns the state machine,
/// generates telemetry, applies fault ramps, raises alarms and records events. It is not thread-safe;
/// <c>SimulationHost</c> serialises access.
/// </summary>
public sealed partial class SimulationEngine
{
    private const int MaxEvents = 5000;
    private const int MaxTelemetry = 6000;
    private const int PickWindow = 20;
    private const int TrayColumns = 4;
    private const double TrayPitch = 22;

    /// <summary>Longer than the most ticks one real-time step can run (0.5 s of catch-up at 8x).</summary>
    private const int MaxMotionFrames = 64;

    private readonly SimulationOptions _o;
    private readonly Func<DateTimeOffset> _clock;
    private readonly IReadOnlyList<StepDef> _steps;
    private readonly List<MachineEvent> _events = [];
    private readonly List<TelemetrySample> _telemetry = [];

    private MachineStateMachine _sm = new();
    private AlarmManager _alarms = new();
    private SeededRandom _rng;
    private DateTimeOffset _startedAt;
    private double _accumulator;
    private int _sessionNumber = 1;
    private int _nextEventId = 1;
    private long _sequence;

    public SimulationEngine(SimulationOptions? options = null, Func<DateTimeOffset>? clock = null)
    {
        _o = options ?? new SimulationOptions();
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _steps = CycleProgram.Build(_o);
        _rng = new SeededRandom(_o.Seed);
        InitializeState();
    }

    /// <summary>Raised for every machine event. Handlers run synchronously inside the engine call.</summary>
    public event Action<MachineEvent>? EventRaised;

    public SimulationOptions Options => _o;

    public SimulationMode Mode { get; private set; } = SimulationMode.Stopped;

    public MachineState State => _sm.Current;

    public double SimTime { get; private set; }

    public int SessionNumber => _sessionNumber;

    public double SpeedMultiplier { get; private set; } = 1;

    public DateTimeOffset SessionStartedAt => _startedAt;

    public IReadOnlyList<MachineEvent> Events => _events;

    public IReadOnlyList<AlarmInfo> Alarms => _alarms.All;

    public IReadOnlyList<AlarmInfo> ActiveAlarms => _alarms.Active;

    public IReadOnlyList<TelemetrySample> RecentTelemetry => _telemetry;

    public TelemetrySample CurrentTelemetry => _latest;

    /// <summary>Operator-visible bench information. Diagnostic tools must NOT use this (it is ground truth).</summary>
    public ActiveFaultInfo? InjectedFault => _injected is null ? null : new ActiveFaultInfo(_injected.Type.ToString(), _injected.InjectedAt, _injected.RecoveryFailsOnce);

    public CounterSnapshot Counters => new(_passed + _failed, _passed, _failed, _dropCount, _pickFailures, _purged);

    // ----- Operator commands -----

    public void Start()
    {
        if (Mode == SimulationMode.Running)
        {
            throw new ConflictException("The simulation is already running.", "already_running");
        }

        if (Mode == SimulationMode.Paused)
        {
            Resume();
            return;
        }

        _startedAt = _clock();
        Mode = SimulationMode.Running;
        _idleRequested = false;
        Emit(EventType.SimulationStarted, $"Simulation session {_sessionNumber} started.");
    }

    public void Pause()
    {
        if (Mode != SimulationMode.Running)
        {
            throw new ConflictException("Only a running simulation can be paused.", "not_running");
        }

        Mode = SimulationMode.Paused;
        Emit(EventType.SimulationPaused, "Simulation paused.");
    }

    public void Resume()
    {
        if (Mode != SimulationMode.Paused)
        {
            throw new ConflictException("Only a paused simulation can be resumed.", "not_paused");
        }

        Mode = SimulationMode.Running;
        _idleRequested = false;
        Emit(EventType.SimulationResumed, "Simulation resumed.");
    }

    /// <summary>Finish the device in flight, then go Idle instead of starting another cycle.</summary>
    public void RequestIdle()
    {
        if (Mode != SimulationMode.Running)
        {
            throw new ConflictException("The simulation is not running.", "not_running");
        }

        _idleRequested = true;
    }

    /// <summary>Hard reset: discards all session state and starts a fresh session in the Stopped mode.</summary>
    public void Reset()
    {
        var number = _sessionNumber + 1;
        _events.Clear();
        _telemetry.Clear();
        _rng = new SeededRandom(_o.Seed);
        _sessionNumber = number;
        SimTime = 0;
        _accumulator = 0;
        _sequence = 0;
        _nextEventId = 1;
        _alarms = new AlarmManager();
        _sm = new MachineStateMachine();
        Mode = SimulationMode.Stopped;
        InitializeState();
        Emit(EventType.SimulationReset, $"Simulation reset; session {_sessionNumber} ready.");
    }

    public void SetSpeed(double multiplier)
    {
        if (multiplier is < 0.25 or > 8 || double.IsNaN(multiplier))
        {
            throw new ValidationException("Speed multiplier must be between 0.25 and 8.", "invalid_speed");
        }

        SpeedMultiplier = multiplier;
    }

    // ----- Time -----

    /// <summary>Advances simulated time by <paramref name="simulated"/>, in whole fixed ticks. Returns the number of ticks run.</summary>
    public int Advance(TimeSpan simulated)
    {
        if (Mode != SimulationMode.Running)
        {
            return 0;
        }

        _accumulator += simulated.TotalSeconds;
        var ticks = 0;
        while (_accumulator + 1e-9 >= _o.TickSeconds)
        {
            _accumulator -= _o.TickSeconds;
            Tick();
            ticks++;
        }

        return ticks;
    }

    /// <summary>Runs exactly one fixed tick regardless of the accumulator (used by tests).</summary>
    public void Tick()
    {
        if (Mode != SimulationMode.Running)
        {
            return;
        }

        var dt = _o.TickSeconds;
        SimTime += dt;
        _sequence++;

        switch (_sm.Current)
        {
            case MachineState.Idle:
                if (!_idleRequested)
                {
                    BeginCycle();
                }

                break;
            case MachineState.Faulted:
                AdvanceSlidingDevice(dt);
                break;
            case MachineState.Recovering:
                AdvanceSlidingDevice(dt);
                AdvanceRecovery(dt);
                break;
            default:
                AdvanceStep(dt);
                break;
        }

        var sample = GenerateTelemetry(dt);
        if (_sm.Current is not (MachineState.Faulted or MachineState.Recovering))
        {
            EvaluateMonitors(sample, dt);
        }

        UpdateGate(dt);
        RecordMotion();
    }

    // ----- Snapshot -----

    /// <param name="motionAfter">Include the motion of every tick after this sequence number; by default only the current position.</param>
    public MachineSnapshot GetSnapshot(long? motionAfter = null)
    {
        var devices = new List<DeviceSnapshot>();
        foreach (var d in _tray)
        {
            devices.Add(ToSnapshot(d));
        }

        if (_current is { } c && c.Location is not (DeviceLocation.Tray or DeviceLocation.PassBin or DeviceLocation.FailBin))
        {
            devices.Add(ToSnapshot(c));
        }

        foreach (var d in _passBin.Concat(_failBin).Concat(_droppedDevices))
        {
            devices.Add(ToSnapshot(d));
        }

        return new MachineSnapshot(
            _sequence,
            _sessionNumber,
            Mode,
            _sm.Current,
            CurrentStepLabel(),
            _sm.Current == MachineState.Recovering ? "Recovery" : _steps[_stepIndex].Id.ToString(),
            SimTime,
            _clock(),
            SpeedMultiplier,
            _latest,
            new ArmSnapshot(_armX, _armZ, _vacuumCommand, _current is { Location: DeviceLocation.Gripper } ? _current.Id : null),
            new TraySnapshot(_trayNumber, _trayOffsetX, _trayOffsetY, _tray.Count, _o.TrayCapacity),
            _gate,
            _contactorPress >= 1,
            BuildComponents(),
            devices,
            _alarms.Active,
            Counters,
            _recovery is null ? null : _recovery.ToSnapshot(),
            InjectedFault,
            MotionSince(motionAfter ?? _sequence - 1));
    }

    // ----- Helpers shared by partial files -----

    /// <summary>
    /// The time stamped on events and alarms: the real (server) clock at the moment the engine raises them, so it agrees with
    /// the audit trail and the database. Simulated elapsed time is carried separately in every record as SimTime and is NOT a
    /// clock time: above 1x speed it runs ahead of the wall clock.
    /// </summary>
    private DateTimeOffset NowSim => _clock();

    private void Emit(EventType type, string message, ComponentId? component = null, string? code = null)
    {
        var ev = new MachineEvent(_nextEventId++, SimTime, NowSim, type, message, _sm.Current, component, code);
        _events.Add(ev);
        if (_events.Count > MaxEvents)
        {
            _events.RemoveRange(0, _events.Count - MaxEvents);
        }

        EventRaised?.Invoke(ev);
    }

    private void RaiseAlarm(string code, AlarmSeverity severity, ComponentId component, string message)
    {
        var alarm = _alarms.Raise(code, severity, component, message, SimTime, NowSim);
        if (alarm is not null)
        {
            Emit(EventType.AlarmRaised, $"{severity} alarm {code}: {message}", component, code);
        }
    }

    private void ClearAlarm(string code, string reason)
    {
        var cleared = _alarms.Clear(code, reason, SimTime, NowSim);
        if (cleared is not null)
        {
            Emit(EventType.AlarmCleared, $"Alarm {code} cleared ({reason}).", cleared.Component, code);
        }
    }

    private IReadOnlyList<ComponentSnapshot> BuildComponents()
    {
        var active = _alarms.Active;
        var list = new List<ComponentSnapshot>();
        foreach (var id in Enum.GetValues<ComponentId>())
        {
            var forComponent = active.Where(a => a.Component == id && a.Severity != AlarmSeverity.Info).ToList();
            var worst = forComponent.OrderByDescending(a => a.Severity).FirstOrDefault();
            var status = worst is null ? ComponentStatus.Normal : worst.Severity == AlarmSeverity.Fault ? ComponentStatus.Fault : ComponentStatus.Warning;
            list.Add(new ComponentSnapshot(id, status, worst?.Message));
        }

        return list;
    }

    private string CurrentStepLabel()
    {
        return _sm.Current switch
        {
            MachineState.Idle => Mode == SimulationMode.Stopped ? "Stopped" : "Idle",
            MachineState.Faulted => $"Halted: {_steps[_stepIndex].Label}",
            MachineState.Recovering => _recovery?.CurrentStepName ?? "Recovering",
            _ => _steps[_stepIndex].Label,
        };
    }
}
