using HandlerGuard.Core.Common;
using HandlerGuard.Core.Faults;
using HandlerGuard.Core.Simulation;

namespace HandlerGuard.Core.Recovery;

/// <summary>
/// Proof that an operator explicitly approved a specific allowlisted recovery action. The only way to
/// obtain one is <see cref="RecoveryPolicy.Authorize"/>; the engine refuses to start recovery without it.
/// </summary>
public sealed class RecoveryAuthorization
{
    internal RecoveryAuthorization(string proposalId, RecoveryAction action, string approvedBy, DateTimeOffset approvedAt)
    {
        ProposalId = proposalId;
        Action = action;
        ApprovedBy = approvedBy;
        ApprovedAt = approvedAt;
    }

    public string ProposalId { get; }

    public RecoveryAction Action { get; }

    public string ApprovedBy { get; }

    public DateTimeOffset ApprovedAt { get; }
}

public sealed record RecoveryValidation(bool IsValid, string? Code, string? Reason)
{
    public static RecoveryValidation Ok { get; } = new(true, null, null);

    public static RecoveryValidation Fail(string code, string reason) => new(false, code, reason);
}

/// <summary>Allowlist and compatibility rules for simulated recovery actions.</summary>
public static class RecoveryPolicy
{
    public static IReadOnlyList<RecoveryActionDefinition> Allowlist => FaultCatalog.RecoveryActions;

    /// <summary>Parses an action name strictly against the allowlist (case-insensitive, no numeric values).</summary>
    public static bool TryParseAction(string? name, out RecoveryAction action)
    {
        action = default;
        if (string.IsNullOrWhiteSpace(name) || int.TryParse(name, out _))
        {
            return false;
        }

        foreach (var def in FaultCatalog.RecoveryActions)
        {
            if (string.Equals(def.Action.ToString(), name.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                action = def.Action;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Checks that <paramref name="action"/> may run now. Compatibility is decided from the machine state and
    /// the *observable* active fault alarms, never from hidden ground truth.
    /// </summary>
    public static RecoveryValidation Validate(RecoveryAction action, MachineState state, IEnumerable<AlarmInfo> activeAlarms)
    {
        if (state != MachineState.Faulted)
        {
            return RecoveryValidation.Fail("machine_not_faulted", $"Recovery is only allowed while the machine is Faulted (current state: {state}).");
        }

        var definition = FaultCatalog.GetAction(action);
        var faultCodes = activeAlarms.Where(a => a.Active && a.Severity == AlarmSeverity.Fault).Select(a => a.Code).ToList();
        if (faultCodes.Count == 0)
        {
            return RecoveryValidation.Fail("no_active_fault", "No active fault alarm to recover from.");
        }

        if (!faultCodes.Any(c => definition.ApplicableAlarmCodes.Contains(c)))
        {
            return RecoveryValidation.Fail(
                "action_incompatible",
                $"{definition.DisplayName} does not address the active fault alarm(s) [{string.Join(", ", faultCodes)}].");
        }

        return RecoveryValidation.Ok;
    }

    /// <summary>Creates an authorization token. Callers must only do this after an explicit operator approval.</summary>
    public static RecoveryAuthorization Authorize(string proposalId, RecoveryAction action, string approvedBy, DateTimeOffset approvedAt)
    {
        if (string.IsNullOrWhiteSpace(proposalId))
        {
            throw new ValidationException("A proposal id is required to authorise a recovery.", "proposal_required");
        }

        if (string.IsNullOrWhiteSpace(approvedBy))
        {
            throw new ValidationException("An approving operator is required.", "operator_required");
        }

        return new RecoveryAuthorization(proposalId, action, approvedBy.Trim(), approvedAt);
    }
}
