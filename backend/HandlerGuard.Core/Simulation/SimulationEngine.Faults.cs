using HandlerGuard.Core.Common;
using HandlerGuard.Core.Faults;
using HandlerGuard.Core.Recovery;

namespace HandlerGuard.Core.Simulation;

public sealed partial class SimulationEngine
{
    private RecoveryRun? _recovery;

    // ----- Fault injection (test-bench controls) -----

    /// <summary>Injects a reproducible fault scenario. The fault only changes telemetry; alarms and the Faulted state follow from thresholds.</summary>
    public void InjectFault(FaultType type, bool recoveryFailsOnce = false)
    {
        if (Mode == SimulationMode.Stopped)
        {
            throw new ConflictException("Start the simulation before injecting a fault.", "not_started");
        }

        if (_sm.Current is MachineState.Faulted or MachineState.Recovering)
        {
            throw new ConflictException("The machine is already faulted; recover it before injecting another fault.", "machine_faulted");
        }

        if (_injected is not null)
        {
            throw new ConflictException($"Fault {_injected.Type} is already injected; clear it first.", "fault_already_injected");
        }

        _injected = new InjectedFaultState(type, SimTime, recoveryFailsOnce);
        _recoveryAttempts = 0;
        var def = FaultCatalog.Get(type);
        // The scenario travels in the event itself: consumers (persistence) must not depend on the machine still having it injected
        // when they handle the event, because an operator may withdraw it within the same publish interval.
        Emit(EventType.FaultInjected, $"Fault scenario injected: {def.DisplayName}.", def.AffectedComponent, recoveryFailsOnce ? $"{type};failsOnce" : type.ToString());
    }

    /// <summary>
    /// Withdraws an injected scenario. Refused while the machine is Faulted/Recovering: a fault that has
    /// stopped the machine may only be cleared through an approved recovery.
    /// </summary>
    public void ClearInjectedFault()
    {
        if (_injected is null)
        {
            throw new ConflictException("No fault is currently injected.", "no_fault_injected");
        }

        if (_sm.Current is MachineState.Faulted or MachineState.Recovering)
        {
            throw new ConflictException("The machine is faulted; the fault can only be cleared by an approved recovery action.", "recovery_required");
        }

        var def = FaultCatalog.Get(_injected.Type);
        _injected = null;
        Emit(EventType.FaultCleared, $"Fault scenario withdrawn: {def.DisplayName}.", def.AffectedComponent, "withdrawn");
    }

    private int _recoveryAttempts;

    private void TripFault(string reason)
    {
        if (_sm.Current is MachineState.Faulted or MachineState.Recovering)
        {
            return;
        }

        var previous = _sm.Current;
        _sm.TransitionTo(MachineState.Faulted);

        // Monitors run after this tick's sample was produced; make the sample reflect that the machine is now unavailable.
        if (_telemetry.Count > 0 && _telemetry[^1] == _latest)
        {
            _latest = _latest with { Available = false };
            _telemetry[^1] = _latest;
        }

        // Keep holding a device that is already on the gripper; otherwise release vacuum.
        _vacuumCommand = _current is { Location: DeviceLocation.Gripper };
        if (_current is { Location: DeviceLocation.Gripper or DeviceLocation.Stage or DeviceLocation.Socket or DeviceLocation.Gate })
        {
            _current.Status = DeviceStatus.Held;
        }

        var component = _alarms.Active.Where(a => a.Severity == AlarmSeverity.Fault).Select(a => (ComponentId?)a.Component).FirstOrDefault();
        Emit(EventType.StateChanged, $"{previous} → {MachineState.Faulted}");
        Emit(EventType.MachineFaulted, $"Machine faulted: {reason}.", component);
    }

    // ----- Recovery -----

    /// <summary>
    /// Starts an operator-approved, allowlisted recovery. Requires a <see cref="RecoveryAuthorization"/>, which can only be
    /// created by <see cref="RecoveryPolicy.Authorize"/>; the diagnostic tools/LLM have no access to this method.
    /// </summary>
    public void BeginRecovery(RecoveryAuthorization authorization)
    {
        ArgumentNullException.ThrowIfNull(authorization);
        if (Mode != SimulationMode.Running)
        {
            throw new ConflictException("The simulation must be running to execute a recovery.", "not_running");
        }

        var validation = RecoveryPolicy.Validate(authorization.Action, _sm.Current, _alarms.Active);
        if (!validation.IsValid)
        {
            throw new ConflictException(validation.Reason!, validation.Code!);
        }

        _recoveryAttempts++;
        var definition = FaultCatalog.GetAction(authorization.Action);
        _sm.TransitionTo(MachineState.Recovering);
        _recovery = new RecoveryRun(definition, _recoveryAttempts, _armX, _armZ, authorization.ProposalId);
        Emit(EventType.StateChanged, $"{MachineState.Faulted} → {MachineState.Recovering}");
        Emit(EventType.RecoveryStarted, $"Recovery started: {definition.DisplayName} (attempt {_recoveryAttempts}, proposal {authorization.ProposalId}).", null, authorization.ProposalId);
    }

    private void AdvanceRecovery(double dt)
    {
        var run = _recovery!;
        run.Elapsed += dt;
        var stepDuration = run.Definition.Steps[run.StepIndex].DurationSec;

        // Home the arm during the first step.
        var homing = Math.Clamp(run.Elapsed / Math.Max(1.0, run.Definition.Steps[0].DurationSec), 0, 1);
        if (run.StepIndex == 0)
        {
            // Straight up first, then sideways: the arm may have stopped inside a station.
            _armZ = Lerp(run.StartZ, 0, Smooth(Math.Clamp(homing / 0.4, 0, 1)));
            _armX = Lerp(run.StartX, _o.TrayX, Smooth(Math.Clamp((homing - 0.4) / 0.6, 0, 1)));
        }

        // A contactor that stopped during a test lifts its plunger, then parks.
        if (_contactorPress > 0)
        {
            _contactorPress = Math.Max(0, _contactorPress - (dt / 0.2));
        }
        else
        {
            _contactorSlide = Math.Max(0, _contactorSlide - (dt / 0.3));
        }

        _vacuumCommand = run.Definition.Action == RecoveryAction.ReplaceVacuumCup && run.StepIndex >= 2;

        if (run.Elapsed + 1e-9 < stepDuration)
        {
            return;
        }

        run.Elapsed = 0;
        run.StepIndex++;
        if (run.StepIndex - 1 == run.Definition.RepairStepIndex && !(_injected is { RecoveryFailsOnce: true } && run.Attempt == 1))
        {
            run.RepairApplied = true;
        }

        if (run.StepIndex >= run.Definition.Steps.Count)
        {
            FinishRecovery(run);
        }
    }

    private void FinishRecovery(RecoveryRun run)
    {
        _armX = _o.TrayX;
        _armZ = 0;
        _vacuumCommand = false;
        var failsOnce = _injected is { RecoveryFailsOnce: true } && run.Attempt == 1;
        if (failsOnce)
        {
            var component = _injected is null ? ComponentId.PickArm : FaultCatalog.Get(_injected.Type).AffectedComponent;
            _sm.TransitionTo(MachineState.Faulted);
            _recovery = null;
            RaiseAlarm(FaultCatalog.AlarmRecoveryFailed, AlarmSeverity.Fault, component, $"{run.Definition.DisplayName} failed verification; the fault condition is still present.");
            Emit(EventType.StateChanged, $"{MachineState.Recovering} → {MachineState.Faulted}");
            Emit(EventType.RecoveryFailed, $"Recovery failed: {run.Definition.DisplayName} did not clear the fault (attempt {run.Attempt}).", component, run.ProposalId);
            return;
        }

        if (_current is { Status: DeviceStatus.Held })
        {
            var held = _current;
            held.Status = DeviceStatus.Purged;
            _tray.Remove(held);
            _current = null;
            _purged++;
            Emit(EventType.DevicePurged, $"{held.Id} removed from the machine during recovery.");
        }

        _consecutivePickFails = 0;
        _contactorSlide = _contactorPress = 0;
        _gate = SortGatePosition.Neutral;
        var faultName = _injected is null ? "fault" : FaultCatalog.Get(_injected.Type).DisplayName;
        _injected = null;
        _recovery = null;
        foreach (var cleared in _alarms.ClearAll("recovered", SimTime, NowSim))
        {
            Emit(EventType.AlarmCleared, $"Alarm {cleared.Code} cleared (recovered).", cleared.Component, cleared.Code);
        }

        _conditionOn.Clear();
        _conditionOff.Clear();
        _sm.TransitionTo(MachineState.Idle);
        _stepIndex = 0;
        Emit(EventType.StateChanged, $"{MachineState.Recovering} → {MachineState.Idle}");
        Emit(EventType.FaultCleared, $"Fault cleared: {faultName}.", null, "recovered");
        Emit(EventType.RecoveryCompleted, $"Recovery completed: {run.Definition.DisplayName}. Machine returned to Idle.", null, run.ProposalId);
    }

    private sealed class RecoveryRun
    {
        public RecoveryRun(RecoveryActionDefinition definition, int attempt, double startX, double startZ, string proposalId)
        {
            Definition = definition;
            Attempt = attempt;
            StartX = startX;
            StartZ = startZ;
            ProposalId = proposalId;
        }

        public RecoveryActionDefinition Definition { get; }

        public int Attempt { get; }

        public double StartX { get; }

        public double StartZ { get; }

        public string ProposalId { get; }

        public int StepIndex { get; set; }

        public double Elapsed { get; set; }

        public bool RepairApplied { get; set; }

        public string CurrentStepName => Definition.Steps[Math.Min(StepIndex, Definition.Steps.Count - 1)].Name;

        public RecoverySnapshot ToSnapshot()
        {
            var done = Definition.Steps.Take(StepIndex).Sum(s => s.DurationSec) + Elapsed;
            return new RecoverySnapshot(
                Definition.Action.ToString(),
                CurrentStepName,
                Math.Min(StepIndex, Definition.Steps.Count - 1),
                Definition.Steps.Count,
                Math.Clamp(done / Definition.TotalDurationSec, 0, 1),
                Attempt);
        }
    }
}
