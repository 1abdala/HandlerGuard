using HandlerGuard.Core.Faults;

namespace HandlerGuard.Core.Simulation;

public sealed partial class SimulationEngine
{
    private sealed class DeviceState
    {
        public DeviceState(string id, int slot)
        {
            Id = id;
            Slot = slot;
        }

        public string Id { get; }

        public int Slot { get; }

        public DeviceLocation Location { get; set; } = DeviceLocation.Tray;

        public DeviceStatus Status { get; set; } = DeviceStatus.Queued;

        public int BinIndex { get; set; }

        public double SlideProgress { get; set; }

        public double DropX { get; set; }

        public bool WillPass { get; set; }
    }

    private sealed record InjectedFaultState(FaultType Type, double InjectedAt, bool RecoveryFailsOnce);

    private readonly List<DeviceState> _tray = [];
    private readonly Queue<DeviceState> _passBin = new();
    private readonly Queue<DeviceState> _failBin = new();
    private readonly Queue<DeviceState> _droppedDevices = new();
    private readonly Queue<bool> _pickWindow = new();

    private DeviceState? _current;
    private InjectedFaultState? _injected;
    private TelemetrySample _latest = null!;

    private int _trayNumber;
    private int _deviceCounter;
    private int _passBinCount;
    private int _failBinCount;
    private double _trayOffsetX;
    private double _trayOffsetY;
    private double _trayFromX;
    private double _trayFromY;
    private double _trayToX;
    private double _trayToY;

    private int _stepIndex;
    private double _stepElapsed;
    private double _stepDuration = 1;
    private double _armX;
    private double _armZ;
    private double _fromX;
    private double _fromZ;
    private bool _vacuumCommand;
    private bool _lidClosed;
    private bool _idleRequested;
    private bool _dropChecked;
    private SortGatePosition _gate;
    private TestStatus _testStatus;
    private double _cycleStart;
    private double _lastCycleTime;
    private bool _lastPickOk = true;
    private bool _cycleHadDrop;

    private int _passed;
    private int _failed;
    private int _dropCount;
    private int _pickFailures;
    private int _purged;
    private int _consecutivePickFails;

    private void InitializeState()
    {
        _tray.Clear();
        _passBin.Clear();
        _failBin.Clear();
        _droppedDevices.Clear();
        _pickWindow.Clear();
        _current = null;
        _injected = null;
        _recovery = null;
        _trayNumber = 0;
        _deviceCounter = 0;
        _passBinCount = 0;
        _failBinCount = 0;
        _trayOffsetX = _trayOffsetY = _trayFromX = _trayFromY = _trayToX = _trayToY = 0;
        _stepIndex = 0;
        _stepElapsed = 0;
        _stepDuration = 1;
        _armX = _fromX = _o.TrayX;
        _armZ = _fromZ = 0;
        _vacuumCommand = false;
        _lidClosed = false;
        _idleRequested = false;
        _dropChecked = false;
        _gate = SortGatePosition.Neutral;
        _testStatus = TestStatus.None;
        _cycleStart = 0;
        _lastCycleTime = 0;
        _lastPickOk = true;
        _cycleHadDrop = false;
        _passed = _failed = _dropCount = _pickFailures = _purged = _consecutivePickFails = 0;
        _startedAt = _clock();
        ResetTelemetryState();
    }

    // ----- Cycle control -----

    private void BeginCycle()
    {
        EnterStep(StepId.TrayIndex, newCycle: true);
    }

    private void EnterStep(StepId id, bool newCycle = false)
    {
        var def = _steps[(int)id];
        if (_sm.Current != def.State)
        {
            var previous = _sm.Current;
            _sm.TransitionTo(def.State);
            Emit(EventType.StateChanged, $"{previous} → {def.State}");
        }

        _stepIndex = (int)id;
        _stepElapsed = 0;
        _fromX = _armX;
        _fromZ = _armZ;
        _stepDuration = CycleProgram.BaseDuration(id, _o.Durations);
        _dropChecked = false;

        switch (id)
        {
            case StepId.TrayIndex:
                _gate = SortGatePosition.Neutral;
                _lidClosed = false;
                _vacuumCommand = false;
                if (newCycle)
                {
                    SelectNextDevice();
                }

                _trayFromX = _trayOffsetX;
                _trayFromY = _trayOffsetY;
                (_trayToX, _trayToY) = TrayOffsetFor(_current!.Slot);
                break;
            case StepId.VacuumGrip:
            case StepId.RegripStage:
                _vacuumCommand = true;
                break;
            case StepId.PickSocket:
                _vacuumCommand = true;
                _lidClosed = false;
                break;
            case StepId.AlignInspect:
                EnterAlignInspect();
                break;
            case StepId.Test:
                _lidClosed = true;
                _testStatus = TestStatus.InProgress;
                _current!.Status = DeviceStatus.Testing;
                break;
        }
    }

    private void SelectNextDevice()
    {
        if (!_tray.Any(d => d.Location == DeviceLocation.Tray))
        {
            RefillTray();
        }

        _current = _tray.Where(d => d.Location == DeviceLocation.Tray).OrderBy(d => d.Slot).First();
        _cycleStart = SimTime;
        _cycleHadDrop = false;
        _testStatus = TestStatus.None;
        Emit(EventType.CycleStarted, $"Cycle started for {_current.Id} (tray slot {_current.Slot + 1}).");
    }

    private void RefillTray()
    {
        _tray.Clear();
        _trayNumber++;
        for (var slot = 0; slot < _o.TrayCapacity; slot++)
        {
            _deviceCounter++;
            _tray.Add(new DeviceState($"D-{_deviceCounter:D4}", slot));
        }

        _trayOffsetX = _trayOffsetY = 0;
        Emit(EventType.TrayRefilled, $"Input tray #{_trayNumber} loaded with {_o.TrayCapacity} devices.", ComponentId.InputTray);
    }

    private (double X, double Y) TrayOffsetFor(int slot)
    {
        var (lx, ly) = SlotLocal(slot);
        return (-lx, -ly);
    }

    private static (double X, double Y) SlotLocal(int slot) => ((slot % TrayColumns - (TrayColumns - 1) / 2.0) * TrayPitch, (slot / TrayColumns - 1) * TrayPitch);

    private void AdvanceStep(double dt)
    {
        _stepElapsed += dt;
        var def = _steps[_stepIndex];
        var p = Math.Clamp(_stepElapsed / _stepDuration, 0, 1);

        switch (def.Id)
        {
            case StepId.TrayIndex:
                var tp = Smooth(p);
                _trayOffsetX = Lerp(_trayFromX, _trayToX, tp);
                _trayOffsetY = Lerp(_trayFromY, _trayToY, tp);
                break;
            case StepId.MoveToStage:
            case StepId.MoveToSocket:
            case StepId.MoveToGate:
                if (!_dropChecked && p >= 0.5)
                {
                    _dropChecked = true;
                    if (CheckDrop())
                    {
                        return;
                    }
                }

                break;
            case StepId.GateSlide:
                _current!.SlideProgress = Smooth(p);
                break;
        }

        UpdatePose(def, p);
        if (_stepElapsed + 1e-9 >= _stepDuration)
        {
            CompleteStep(def);
        }
    }

    private void CompleteStep(StepDef def)
    {
        switch (def.Id)
        {
            case StepId.TrayIndex:
                EnterStep(StepId.PickDescend);
                break;
            case StepId.PickDescend:
                EnterStep(StepId.VacuumGrip);
                break;
            case StepId.VacuumGrip:
                if (VerifyGrip("tray"))
                {
                    _current!.Location = DeviceLocation.Gripper;
                    _current.Status = DeviceStatus.Picked;
                    _tray.Remove(_current);
                    Emit(EventType.DevicePicked, $"{_current.Id} picked from tray.", ComponentId.PickArm);
                    EnterStep(StepId.PickAscend);
                }
                else if (_sm.Current != MachineState.Faulted)
                {
                    EnterStep(StepId.TrayIndex);
                }

                break;
            case StepId.PickAscend:
                EnterStep(StepId.MoveToStage);
                break;
            case StepId.MoveToStage:
                EnterStep(StepId.PlaceStage);
                break;
            case StepId.PlaceStage:
                _vacuumCommand = false;
                _current!.Location = DeviceLocation.Stage;
                EnterStep(StepId.AlignInspect);
                break;
            case StepId.AlignInspect:
                _current!.Status = DeviceStatus.Inspected;
                Emit(
                    EventType.DeviceInspected,
                    $"{_current.Id} aligned (error {_latest.PositioningErrorUm:F1} µm) and inspected ({_latest.VisionResponseMs:F0} ms).",
                    ComponentId.VisionCamera);
                EnterStep(StepId.RegripStage);
                break;
            case StepId.RegripStage:
                if (VerifyGrip("stage"))
                {
                    _current!.Location = DeviceLocation.Gripper;
                    EnterStep(StepId.MoveToSocket);
                }
                else if (_sm.Current != MachineState.Faulted)
                {
                    EnterStep(StepId.RegripStage);
                }

                break;
            case StepId.MoveToSocket:
                EnterStep(StepId.PlaceSocket);
                break;
            case StepId.PlaceSocket:
                _vacuumCommand = false;
                _current!.Location = DeviceLocation.Socket;
                EnterStep(StepId.Test);
                break;
            case StepId.Test:
                CompleteTest();
                EnterStep(StepId.PickSocket);
                break;
            case StepId.PickSocket:
                if (VerifyGrip("socket"))
                {
                    _current!.Location = DeviceLocation.Gripper;
                    EnterStep(StepId.MoveToGate);
                }
                else if (_sm.Current != MachineState.Faulted)
                {
                    EnterStep(StepId.PickSocket);
                }

                break;
            case StepId.MoveToGate:
                EnterStep(StepId.ReleaseGate);
                break;
            case StepId.ReleaseGate:
                _vacuumCommand = false;
                _current!.Location = DeviceLocation.Gate;
                _gate = _current.WillPass ? SortGatePosition.Pass : SortGatePosition.Fail;
                EnterStep(StepId.GateSlide);
                break;
            case StepId.GateSlide:
                CompleteSort();
                break;
        }
    }

    private void CompleteTest()
    {
        var device = _current!;
        device.WillPass = _rng.NextDouble() < _o.PassYield;
        _testStatus = device.WillPass ? TestStatus.Pass : TestStatus.Fail;
        device.Status = device.WillPass ? DeviceStatus.Passed : DeviceStatus.Failed;
        Emit(EventType.TestCompleted, $"{device.Id} test {(device.WillPass ? "PASS" : "FAIL")}.", ComponentId.TestSocket);
    }

    private void CompleteSort()
    {
        var device = _current!;
        device.SlideProgress = 1;
        if (device.WillPass)
        {
            device.Location = DeviceLocation.PassBin;
            device.BinIndex = _passBinCount++;
            _passBin.Enqueue(device);
            Trim(_passBin);
            _passed++;
        }
        else
        {
            device.Location = DeviceLocation.FailBin;
            device.BinIndex = _failBinCount++;
            _failBin.Enqueue(device);
            Trim(_failBin);
            _failed++;
        }

        _lastCycleTime = SimTime - _cycleStart;
        Emit(EventType.DeviceSorted, $"{device.Id} sorted to {(device.WillPass ? "PASS" : "FAIL")} bin.", device.WillPass ? ComponentId.PassBin : ComponentId.FailBin);
        Emit(EventType.CycleCompleted, $"Cycle completed for {device.Id} in {_lastCycleTime:F1} s.");
        if (!_cycleHadDrop)
        {
            ClearAlarm(FaultCatalog.AlarmDeviceDropped, "clean cycle completed");
        }

        _current = null;
        if (_idleRequested)
        {
            var previous = _sm.Current;
            _sm.TransitionTo(MachineState.Idle);
            Emit(EventType.StateChanged, $"{previous} → {MachineState.Idle}");
            _vacuumCommand = false;
            UpdatePoseHome();
        }
        else
        {
            EnterStep(StepId.TrayIndex, newCycle: true);
        }
    }

    private static void Trim(Queue<DeviceState> queue)
    {
        while (queue.Count > 16)
        {
            queue.Dequeue();
        }
    }

    private void UpdatePoseHome()
    {
        _fromX = _armX;
        _fromZ = _armZ;
    }

    // ----- Gripping & dropping -----

    private bool VerifyGrip(string where)
    {
        var v = _vacuumFiltered;
        bool ok;
        if (v < _o.PickMinKpa)
        {
            ok = false;
        }
        else if (v < _o.VacuumWarnKpa)
        {
            var pFail = (_o.VacuumWarnKpa - v) / (_o.VacuumWarnKpa - _o.PickMinKpa) * 0.8;
            ok = _rng.NextDouble() >= pFail;
        }
        else
        {
            ok = true;
        }

        _lastPickOk = ok;
        _pickWindow.Enqueue(ok);
        while (_pickWindow.Count > PickWindow)
        {
            _pickWindow.Dequeue();
        }

        if (ok)
        {
            _consecutivePickFails = 0;
            ClearAlarm(FaultCatalog.AlarmPickFail, "successful pick");
            return true;
        }

        _consecutivePickFails++;
        _pickFailures++;
        _vacuumCommand = false;
        Emit(EventType.PickFailed, $"Pick failure #{_consecutivePickFails} at {where} (hold vacuum {v:F1} kPa).", ComponentId.PickArm);
        RaiseAlarm(
            FaultCatalog.AlarmPickFail,
            AlarmSeverity.Warning,
            ComponentId.PickArm,
            $"Pick failure at {where}: hold vacuum {v:F1} kPa (expected ≥ {_o.VacuumWarnKpa:F0} kPa).");
        if (_consecutivePickFails >= _o.ConsecutivePickFailLimit)
        {
            RaiseAlarm(
                FaultCatalog.AlarmPickFailRepeat,
                AlarmSeverity.Fault,
                ComponentId.PickArm,
                $"{_consecutivePickFails} consecutive pick failures; hold vacuum {v:F1} kPa.");
            TripFault("repeated pick failures");
        }

        return false;
    }

    private bool CheckDrop()
    {
        var v = _vacuumFiltered;
        if (!_vacuumCommand || _current is not { Location: DeviceLocation.Gripper } || v >= _o.DropRiskKpa)
        {
            return false;
        }

        var pDrop = Math.Clamp((_o.DropRiskKpa - v) / 20.0, 0, 1);
        if (_rng.NextDouble() >= pDrop)
        {
            return false;
        }

        var device = _current;
        device.Location = DeviceLocation.Dropped;
        device.Status = DeviceStatus.Dropped;
        device.DropX = _armX;
        _droppedDevices.Enqueue(device);
        while (_droppedDevices.Count > 3)
        {
            _droppedDevices.Dequeue();
        }

        _dropCount++;
        _cycleHadDrop = true;
        _vacuumCommand = false;
        _current = null;
        Emit(EventType.DeviceDropped, $"{device.Id} dropped in transit (vacuum {v:F1} kPa).", ComponentId.PickArm);
        RaiseAlarm(
            FaultCatalog.AlarmDeviceDropped,
            AlarmSeverity.Warning,
            ComponentId.PickArm,
            $"{device.Id} dropped in transit; hold vacuum {v:F1} kPa.");
        EnterStep(StepId.TrayIndex, newCycle: true);
        return true;
    }

    private void EnterAlignInspect()
    {
        var latency = _latest.VisionResponseMs;
        if (latency > _o.VisionTimeoutMs)
        {
            RaiseAlarm(
                FaultCatalog.AlarmVisionTimeout,
                AlarmSeverity.Fault,
                ComponentId.VisionCamera,
                $"Vision inspection timed out: response {latency:F0} ms exceeds {_o.VisionTimeoutMs:F0} ms limit.");
            _current!.Status = DeviceStatus.Held;
            TripFault("vision inspection timeout");
            return;
        }

        var settle = Math.Max(0, _latest.PositioningErrorUm - _o.PositioningErrorUm) * _o.SettleSecPerUm;
        _stepDuration = _o.Durations.AlignInspectBase + settle + latency / 1000.0;
    }

    // ----- Arm pose -----

    private void UpdatePose(StepDef def, double p)
    {
        if (Math.Abs(_fromX - def.ToX) < 0.5)
        {
            _armX = def.ToX;
            _armZ = Lerp(_fromZ, def.ToZ, Smooth(p));
            return;
        }

        // Travel between stations: lift first, traverse, lower last, so the arm never sweeps through machinery.
        _armX = Lerp(_fromX, def.ToX, Smooth(Math.Clamp((p - 0.15) / 0.7, 0, 1)));
        _armZ = p < 0.5
            ? Lerp(_fromZ, 0, Smooth(Math.Clamp(p / 0.25, 0, 1)))
            : Lerp(0, def.ToZ, Smooth(Math.Clamp((p - 0.75) / 0.25, 0, 1)));
    }

    private static double Smooth(double t) => t * t * (3 - 2 * t);

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    // ----- Device positions (machine coordinates, mm) -----

    private DeviceSnapshot ToSnapshot(DeviceState d)
    {
        var (x, y, z) = PositionOf(d);
        return new DeviceSnapshot(d.Id, d.Location, d.Status, Math.Round(x, 1), Math.Round(y, 1), Math.Round(z, 1));
    }

    private (double X, double Y, double Z) PositionOf(DeviceState d)
    {
        switch (d.Location)
        {
            case DeviceLocation.Tray:
            {
                var (lx, ly) = SlotLocal(d.Slot);
                return (_o.TrayX + lx + _trayOffsetX, ly + _trayOffsetY, 10);
            }

            case DeviceLocation.Gripper:
                return (_armX, 0, Math.Max(2, _o.GripperTopHeight - _armZ - 1));
            case DeviceLocation.Stage:
                return (_o.StageX, 0, 10);
            case DeviceLocation.Socket:
                return (_o.SocketX, 0, 10);
            case DeviceLocation.Gate:
            {
                var target = BinPosition(d, d.WillPass);
                var s = d.SlideProgress;
                return (Lerp(_o.GateX, target.X, s), Lerp(0, target.Y, s), Lerp(20, target.Z, s));
            }

            case DeviceLocation.PassBin:
                return BinPosition(d, true);
            case DeviceLocation.FailBin:
                return BinPosition(d, false);
            default:
                return (d.DropX, 0, 1);
        }
    }

    private (double X, double Y, double Z) BinPosition(DeviceState d, bool pass)
    {
        var cell = Math.Max(0, d.BinIndex) % 16;
        var sign = pass ? 1 : -1;
        return (_o.GateX + (cell % 4 - 1.5) * 10, sign * _o.BinOffsetY + (cell / 4 - 1.5) * 10, 4);
    }
}
