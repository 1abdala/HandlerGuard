using HandlerGuard.Core.Faults;
using HandlerGuard.Core.Recovery;
using HandlerGuard.Core.Simulation;

namespace HandlerGuard.Core.Application;

/// <summary>
/// Write-capable view of the simulated machine, used by operator-facing services (REST endpoints, recovery workflow).
/// Diagnostic tools and the LLM agent must never receive this interface.
/// </summary>
public interface IMachineController
{
    /// <summary>Monotonic counter that changes whenever observable state changes (command or simulation tick).</summary>
    long Version { get; }

    MachineSnapshot GetSnapshot();

    void Start();

    void Pause();

    void Resume();

    void Reset();

    void RequestIdle();

    void SetSpeed(double multiplier);

    void InjectFault(FaultType type, bool recoveryFailsOnce);

    void ClearInjectedFault();

    /// <summary>Executes an approved recovery. Requires proof of operator approval.</summary>
    void BeginRecovery(RecoveryAuthorization authorization);

    IReadOnlyList<TelemetrySample> GetRecentTelemetry(double seconds, int stride);

    IReadOnlyList<AlarmInfo> GetAlarms(bool activeOnly);

    IReadOnlyList<MachineEvent> GetEvents(int limit);
}
