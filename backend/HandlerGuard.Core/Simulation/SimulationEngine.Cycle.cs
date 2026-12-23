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

        public double DroppedAt { get; set; }

        public DevicePose DroppedFrom { get; set; }

        public double LandX { get; set; }

        public double LandY { get; set; }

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
    private double _contactorSlide;
    private double _contactorPress;
    private double _gateAngle;
    private DeviceState? _justSorted;
    private readonly List<(long Sequence, MotionFrame Frame)> _motion = [];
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
        _trayOffsetX = _trayOffsetY = _trayFromX = _trayFromY = _trayToX = _trayToY = 0;
        _stepIndex = 0;
        _stepElapsed = 0;
        _stepDuration = 1;
        _armX = _fromX = _o.TrayX;
        _armZ = _fromZ = 0;
        _vacuumCommand = false;
        _contactorSlide = _contactorPress = _gateAngle = 0;
        _justSorted = null;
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
        _motion.Clear();
        RecordMotion();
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
                break;
            case StepId.MoveToGate:
                ReserveBinCell(_current!);
                break;
            case StepId.AlignInspect:
                EnterAlignInspect();
                break;
            case StepId.Test:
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
                _current!.SlideProgress = p;
                break;
            case StepId.Test:
                (_contactorSlide, _contactorPress) = HandlerMechanics.Contactor(_stepElapsed, _stepDuration);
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
            _passBin.Enqueue(device);
            _passed++;
        }
        else
        {
            device.Location = DeviceLocation.FailBin;
            _failBin.Enqueue(device);
            _failed++;
        }

        _lastCycleTime = SimTime - _cycleStart;
        Emit(EventType.DeviceSorted, $"{device.Id} sorted to {(device.WillPass ? "PASS" : "FAIL")} bin.", device.WillPass ? ComponentId.PassBin : ComponentId.FailBin);
        Emit(EventType.CycleCompleted, $"Cycle completed for {device.Id} in {_lastCycleTime:F1} s.");
        if (!_cycleHadDrop)
        {
            ClearAlarm(FaultCatalog.AlarmDeviceDropped, "clean cycle completed");
        }

        _justSorted = device;
        _current = null;
        if (_idleRequested)
        {
            _gate = SortGatePosition.Neutral;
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

    /// <summary>Chooses the device's place in its bin while the arm carries it to the gate. A full bin is emptied first.</summary>
    private void ReserveBinCell(DeviceState device)
    {
        var bin = device.WillPass ? _passBin : _failBin;
        if (bin.Count >= HandlerMechanics.BinCapacity)
        {
            bin.Clear();
        }

        device.BinIndex = bin.Count;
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
        device.DroppedAt = SimTime;
        device.DroppedFrom = new DevicePose(_armX, 0, CarriedZ);
        (device.LandX, device.LandY) = LandingSpot(_steps[_stepIndex].Id, _dropCount);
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
        // At a station the arm gets out of the way first: the contactor, the camera and the gate only work once it is up.
        p = def.Id switch
        {
            StepId.Test => Math.Clamp(_stepElapsed / Math.Min(HandlerMechanics.ArmClearSeconds, 0.2 * _stepDuration), 0, 1),
            StepId.AlignInspect => Math.Clamp(_stepElapsed / Math.Min(HandlerMechanics.ArmClearSeconds, _stepDuration), 0, 1),
            StepId.GateSlide => Math.Clamp(_stepElapsed / Math.Min(HandlerMechanics.GateClearSeconds, _stepDuration / 2), 0, 1),
            _ => p,
        };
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

    // ----- Sort gate -----

    /// <summary>The flap follows the device being sorted and swings back once nothing is on it. It stays put while the machine is stopped.</summary>
    private void UpdateGate(double dt)
    {
        if (_current is { Location: DeviceLocation.Gate } d)
        {
            _gateAngle = HandlerMechanics.GateAngle(d.SlideProgress, d.WillPass);
        }
        else if (_sm.Current is not (MachineState.Faulted or MachineState.Recovering))
        {
            var step = HandlerMechanics.GateTiltRad * dt / 0.2;
            _gateAngle -= Math.Clamp(_gateAngle, -step, step);
        }
    }

    /// <summary>A fault stops the drives, not gravity: a device that is already sliding still ends up in the bin.</summary>
    private void AdvanceSlidingDevice(double dt)
    {
        if (_current is { Location: DeviceLocation.Gate } d && HandlerMechanics.IsSliding(d.SlideProgress))
        {
            d.SlideProgress = Math.Min(1, d.SlideProgress + (dt / _o.Durations.GateSlide));
        }
    }

    // ----- Device positions (machine coordinates, mm) -----

    /// <summary>Centre height of a device hanging on the nozzle; at pick height it equals the height of a resting device.</summary>
    private double CarriedZ => _o.GripperTopHeight - _armZ - 2;

    /// <summary>Free deck next to the station the arm was heading for. Three spots side by side, one per device kept on the deck.</summary>
    private (double X, double Y) LandingSpot(StepId leg, int dropNumber)
    {
        var x = leg switch
        {
            StepId.MoveToStage => _o.StageX - 92,
            StepId.MoveToSocket => _o.SocketX - 92,
            _ => _o.GateX - 77,
        };
        return (x, ((dropNumber % 3) - 1) * 26);
    }

    private DeviceSnapshot ToSnapshot(DeviceState d)
    {
        var p = PoseOf(d);
        return new DeviceSnapshot(d.Id, d.Location, d.Status, Math.Round(p.X, 1), Math.Round(p.Y, 1), Math.Round(p.Z, 1));
    }

    private DevicePose PoseOf(DeviceState d)
    {
        switch (d.Location)
        {
            case DeviceLocation.Tray:
            {
                var (lx, ly) = SlotLocal(d.Slot);
                return new DevicePose(_o.TrayX + lx + _trayOffsetX, ly + _trayOffsetY, 10);
            }

            case DeviceLocation.Gripper:
                return new DevicePose(_armX, 0, CarriedZ);
            case DeviceLocation.Stage:
                return new DevicePose(_o.StageX, 0, 10);
            case DeviceLocation.Socket:
                return new DevicePose(_o.SocketX, 0, 10);
            case DeviceLocation.Gate:
                return HandlerMechanics.Sorting(d.SlideProgress, d.WillPass, _o.GateX, BinPosition(d, d.WillPass));
            case DeviceLocation.PassBin:
                return BinPosition(d, true);
            case DeviceLocation.FailBin:
                return BinPosition(d, false);
            default:
                return HandlerMechanics.Falling(SimTime - d.DroppedAt, d.DroppedFrom, d.LandX, d.LandY);
        }
    }

    private DevicePose BinPosition(DeviceState d, bool pass) => HandlerMechanics.BinCell(d.BinIndex, pass, _o.GateX, _o.BinOffsetY);

    // ----- Motion history -----

    private void RecordMotion()
    {
        // One extra frame after landing, so a viewer sees the final position of a sorted or dropped device.
        var device = _justSorted
            ?? _droppedDevices.LastOrDefault(d => SimTime - d.DroppedAt < HandlerMechanics.FallSeconds + (1.5 * _o.TickSeconds))
            ?? (_current is { Location: not DeviceLocation.Tray } c ? c : null);
        _justSorted = null;
        MovingDevice? moving = null;
        if (device is not null)
        {
            var p = PoseOf(device);
            moving = new MovingDevice(device.Id, device.Location, device.Status, Math.Round(p.X, 2), Math.Round(p.Y, 2), Math.Round(p.Z, 2), Math.Round(p.Tilt, 4));
        }

        var inspecting = _sm.Current == MachineState.Moving && _steps[_stepIndex].Id == StepId.AlignInspect && _armZ < 5;
        _motion.Add((_sequence, new MotionFrame(
            Math.Round(SimTime, 3),
            Math.Round(_armX, 2),
            Math.Round(_armZ, 2),
            _vacuumCommand,
            inspecting,
            Math.Round(_trayOffsetX, 2),
            Math.Round(_trayOffsetY, 2),
            Math.Round(_contactorSlide, 4),
            Math.Round(_contactorPress, 4),
            Math.Round(_gateAngle, 4),
            moving)));
        if (_motion.Count > MaxMotionFrames)
        {
            _motion.RemoveAt(0);
        }
    }

    private List<MotionFrame> MotionSince(long sequence)
    {
        var frames = _motion.Where(m => m.Sequence > sequence).Select(m => m.Frame).ToList();
        return frames.Count > 0 ? frames : [_motion[^1].Frame];
    }
}
