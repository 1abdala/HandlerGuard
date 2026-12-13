using System.Globalization;
using HandlerGuard.Core.Application;
using HandlerGuard.Core.Common;
using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Core.Faults;
using HandlerGuard.Core.Recovery;
using HandlerGuard.Core.Simulation;
using HandlerGuard.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HandlerGuard.Infrastructure.Services;

public sealed record RecoveryExecutionDto(int Attempt, DateTimeOffset StartedAt, DateTimeOffset? CompletedAt, bool? Success, string? Result);

public sealed record RecoveryProposalDto(
    int Id,
    int SessionId,
    int? FaultEventId,
    int? ReportId,
    string Action,
    string ActionName,
    string Description,
    string Risk,
    IReadOnlyList<string> Steps,
    string Reason,
    string ProposedBy,
    string Status,
    DateTimeOffset ProposedAt,
    DateTimeOffset? DecidedAt,
    string? DecidedBy,
    string? DecisionNote,
    IReadOnlyList<RecoveryExecutionDto> Executions);

/// <summary>
/// The only path to executing a recovery: propose → explicit operator approval (proposal id + action) → backend
/// validation → authorisation token → simulator. Agent code can only reach <see cref="ProposeAsync"/>.
/// </summary>
public sealed class RecoveryService : IRecoveryProposer, IMachineEventHandler
{
    private readonly IDbContextFactory<HandlerGuardDbContext> _factory;
    private readonly IMachineController _machine;
    private readonly IMachineContext _context;
    private readonly IAuditLog _audit;
    private readonly IRealtimeNotifier _notifier;
    private readonly TimeProvider _time;
    private readonly ILogger<RecoveryService> _logger;

    // Operator decisions on proposals are serialised. Without this, concurrent approvals (double click, two operators,
    // an approve racing a reject) each read "Pending" and each wrote their own decision, execution record and audit
    // entry; a refused duplicate then overwrote the status of the one recovery that really ran.
    private readonly SemaphoreSlim _decisionGate = new(1, 1);

    public RecoveryService(
        IDbContextFactory<HandlerGuardDbContext> factory,
        IMachineController machine,
        IMachineContext context,
        IAuditLog audit,
        IRealtimeNotifier notifier,
        TimeProvider time,
        ILogger<RecoveryService> logger)
    {
        _factory = factory;
        _machine = machine;
        _context = context;
        _audit = audit;
        _notifier = notifier;
        _time = time;
        _logger = logger;
    }

    // ----- proposing (the only operation available to the diagnostic agent) -----

    public async Task<RecoveryProposalResult> ProposeAsync(ProposeRecoveryRequest request, CancellationToken ct = default)
    {
        await _decisionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await ProposeCoreAsync(request, ct).ConfigureAwait(false);
        }
        finally
        {
            _decisionGate.Release();
        }
    }

    private async Task<RecoveryProposalResult> ProposeCoreAsync(ProposeRecoveryRequest request, CancellationToken ct)
    {
        var snapshot = _machine.GetSnapshot();
        var validation = RecoveryPolicy.Validate(request.Action, snapshot.State, snapshot.ActiveAlarms);
        if (!validation.IsValid)
        {
            await _audit.WriteAsync(request.ProposedBy, "ProposalRejectedByPolicy", "RecoveryProposal", null, _context.SessionId, $"{request.Action}: {validation.Code}", ct).ConfigureAwait(false);
            return new RecoveryProposalResult(false, null, request.Action.ToString(), "NotCreated", validation.Code, validation.Reason!, true);
        }

        if (_context.SessionId is not { } sessionId)
        {
            return new RecoveryProposalResult(false, null, request.Action.ToString(), "NotCreated", "no_session", "There is no active machine session.", true);
        }

        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var action = request.Action.ToString();
        var existing = await db.Proposals.Where(p => p.SessionId == sessionId && p.Status == ProposalStatus.Pending).ToListAsync(ct).ConfigureAwait(false);
        var same = existing.FirstOrDefault(p => p.Action == action && p.FaultEventId == _context.OpenFaultEventId);
        if (same is not null)
        {
            return new RecoveryProposalResult(true, same.Id.ToString(CultureInfo.InvariantCulture), action, same.Status.ToString(), null, "An identical proposal is already awaiting operator approval.", true);
        }

        int? reportId = int.TryParse(request.ReportId, out var parsed) ? parsed : null;
        var record = new RecoveryProposalRecord
        {
            SessionId = sessionId,
            FaultEventId = _context.OpenFaultEventId,
            ReportId = reportId,
            Action = action,
            Reason = Truncate(request.Reason, 1000),
            ProposedBy = request.ProposedBy,
            Status = ProposalStatus.Pending,
            ProposedAt = _time.GetUtcNow(),
        };
        db.Proposals.Add(record);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        foreach (var old in existing)
        {
            old.Status = ProposalStatus.Superseded;
            old.SupersededById = record.Id;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await _audit.WriteAsync(request.ProposedBy, "RecoveryProposed", "RecoveryProposal", record.Id.ToString(CultureInfo.InvariantCulture), sessionId, $"{action}: {record.Reason}", ct).ConfigureAwait(false);
        await NotifyAsync(record.Id, ct).ConfigureAwait(false);
        return new RecoveryProposalResult(true, record.Id.ToString(CultureInfo.InvariantCulture), action, ProposalStatus.Pending.ToString(), null, "Pending proposal created. It will not run until an operator approves it.", true);
    }

    // ----- operator decisions -----

    public async Task<RecoveryProposalDto> ApproveAsync(int proposalId, string? actionName, string? operatorName, CancellationToken ct = default)
    {
        var op = RequireOperator(operatorName);
        await _decisionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await ApproveCoreAsync(proposalId, actionName, op, ct).ConfigureAwait(false);
        }
        finally
        {
            _decisionGate.Release();
        }
    }

    private async Task<RecoveryProposalDto> ApproveCoreAsync(int proposalId, string? actionName, string op, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var proposal = await db.Proposals.Include(p => p.Executions).FirstOrDefaultAsync(p => p.Id == proposalId, ct).ConfigureAwait(false)
            ?? throw new NotFoundException($"Recovery proposal {proposalId} not found.", "proposal_not_found");
        if (proposal.Status != ProposalStatus.Pending)
        {
            throw new ConflictException($"Proposal {proposalId} is {proposal.Status}; only a Pending proposal can be approved.", "proposal_not_pending");
        }

        // Approval must name the action that was proposed: it cannot be re-used for a different action.
        if (!RecoveryPolicy.TryParseAction(actionName, out var action))
        {
            throw new ValidationException($"'{actionName}' is not an allowlisted recovery action.", "action_not_allowed");
        }

        if (!string.Equals(action.ToString(), proposal.Action, StringComparison.Ordinal))
        {
            await _audit.WriteAsync(op, "ApprovalBlocked", "RecoveryProposal", proposalId.ToString(CultureInfo.InvariantCulture), proposal.SessionId, $"action mismatch: approved {action}, proposed {proposal.Action}", ct).ConfigureAwait(false);
            throw new ValidationException($"Approval names '{action}' but proposal {proposalId} is for '{proposal.Action}'.", "action_mismatch");
        }

        if (_context.SessionId != proposal.SessionId)
        {
            throw new ConflictException("This proposal belongs to a previous machine session.", "proposal_expired");
        }

        var snapshot = _machine.GetSnapshot();
        var validation = RecoveryPolicy.Validate(action, snapshot.State, snapshot.ActiveAlarms);
        if (!validation.IsValid)
        {
            await _audit.WriteAsync(op, "ApprovalBlocked", "RecoveryProposal", proposalId.ToString(CultureInfo.InvariantCulture), proposal.SessionId, validation.Code, ct).ConfigureAwait(false);
            throw new ConflictException(validation.Reason!, validation.Code!);
        }

        var now = _time.GetUtcNow();
        var auth = RecoveryPolicy.Authorize(proposalId.ToString(CultureInfo.InvariantCulture), action, op, now);
        proposal.Status = ProposalStatus.Executing;
        proposal.DecidedAt = now;
        proposal.DecidedBy = op;
        var attempt = proposal.Executions.Count + 1;
        var execution = new RecoveryExecutionRecord { Proposal = proposal, Attempt = attempt, StartedAt = now };
        db.Executions.Add(execution);
        // The decision and its audit entry are one transaction: nobody can observe an Executing proposal without the
        // matching "RecoveryApproved" row, and a cancelled request leaves neither behind.
        StageAudit(db, op, "RecoveryApproved", proposalId, proposal.SessionId, action.ToString());
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        // From here on the decision is recorded and the engine is about to act: a client disconnecting (ct) must not
        // be able to leave a proposal "Executing" with no recovery running.
        var commit = CancellationToken.None;

        try
        {
            _machine.BeginRecovery(auth);
        }
        catch (DomainException ex)
        {
            proposal.Status = ProposalStatus.Failed;
            execution.CompletedAt = _time.GetUtcNow();
            execution.Success = false;
            execution.Result = ex.Message;
            StageAudit(db, "system", "RecoveryStartFailed", proposalId, proposal.SessionId, ex.Message);
            await db.SaveChangesAsync(commit).ConfigureAwait(false);
            await NotifyAsync(proposalId, commit).ConfigureAwait(false);
            throw;
        }

        await NotifyAsync(proposalId, commit).ConfigureAwait(false);
        return await GetAsync(proposalId, commit).ConfigureAwait(false);
    }

    public async Task<RecoveryProposalDto> RejectAsync(int proposalId, string? note, string? operatorName, CancellationToken ct = default)
    {
        var op = RequireOperator(operatorName);
        if (string.IsNullOrWhiteSpace(note))
        {
            // A rejection overrides the agent's recommendation, so the audit trail must say why.
            throw new ValidationException("A rejection needs a note explaining why the proposal was declined.", "note_required");
        }

        await _decisionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await RejectCoreAsync(proposalId, note, op, ct).ConfigureAwait(false);
        }
        finally
        {
            _decisionGate.Release();
        }
    }

    private async Task<RecoveryProposalDto> RejectCoreAsync(int proposalId, string? note, string op, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var proposal = await db.Proposals.FirstOrDefaultAsync(p => p.Id == proposalId, ct).ConfigureAwait(false)
            ?? throw new NotFoundException($"Recovery proposal {proposalId} not found.", "proposal_not_found");
        if (proposal.Status != ProposalStatus.Pending)
        {
            throw new ConflictException($"Proposal {proposalId} is {proposal.Status}; only a Pending proposal can be rejected.", "proposal_not_pending");
        }

        proposal.Status = ProposalStatus.Rejected;
        proposal.DecidedAt = _time.GetUtcNow();
        proposal.DecidedBy = op;
        proposal.DecisionNote = string.IsNullOrWhiteSpace(note) ? null : Truncate(note.Trim(), 500);
        StageAudit(db, op, "RecoveryRejected", proposalId, proposal.SessionId, proposal.DecisionNote);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await NotifyAsync(proposalId, ct).ConfigureAwait(false);
        return await GetAsync(proposalId, ct).ConfigureAwait(false);
    }

    // ----- queries -----

    public async Task<RecoveryProposalDto> GetAsync(int id, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var p = await db.Proposals.Include(x => x.Executions).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false)
            ?? throw new NotFoundException($"Recovery proposal {id} not found.", "proposal_not_found");
        return ToDto(p);
    }

    public async Task<IReadOnlyList<RecoveryProposalDto>> ListAsync(int? sessionId, string? status, int limit, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var q = db.Proposals.Include(x => x.Executions).AsNoTracking().AsQueryable();
        if (sessionId is not null)
        {
            q = q.Where(p => p.SessionId == sessionId);
        }

        if (Enum.TryParse<ProposalStatus>(status, true, out var parsed))
        {
            q = q.Where(p => p.Status == parsed);
        }

        var list = await q.OrderByDescending(p => p.Id).Take(Math.Clamp(limit, 1, 200)).ToListAsync(ct).ConfigureAwait(false);
        return [.. list.Select(ToDto)];
    }

    // ----- machine events: track execution outcome -----

    public async Task HandleAsync(MachineEvent e, MachineSnapshot snapshot, CancellationToken ct)
    {
        switch (e.Type)
        {
            case EventType.RecoveryCompleted:
            case EventType.RecoveryFailed:
                await CompleteExecutionAsync(e, ct).ConfigureAwait(false);
                break;
            case EventType.SimulationReset:
                await ExpireOpenAsync(ct).ConfigureAwait(false);
                break;
        }

        _ = snapshot;
    }

    /// <summary>Adds an audit row to the caller's unit of work so it commits atomically with the state change it describes.</summary>
    private void StageAudit(HandlerGuardDbContext db, string actor, string action, int proposalId, int? sessionId, string? details)
    {
        db.AuditLog.Add(new AuditLogRecord
        {
            Timestamp = _time.GetUtcNow(),
            Actor = actor,
            Action = action,
            EntityType = "RecoveryProposal",
            EntityId = proposalId.ToString(CultureInfo.InvariantCulture),
            SessionId = sessionId,
            Details = details,
        });
        _logger.LogInformation("AUDIT {Actor} {Action} RecoveryProposal {EntityId}", actor, action, proposalId);
    }

    private async Task CompleteExecutionAsync(MachineEvent e, CancellationToken ct)
    {
        if (!int.TryParse(e.Code, out var proposalId))
        {
            return;
        }

        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var proposal = await db.Proposals.Include(p => p.Executions).FirstOrDefaultAsync(p => p.Id == proposalId, ct).ConfigureAwait(false);
        if (proposal is null)
        {
            return;
        }

        if (proposal.Status != ProposalStatus.Executing)
        {
            // Only an execution that is really in flight can complete (guards against duplicate/late events).
            _logger.LogWarning("Ignoring recovery completion for proposal {Id} in status {Status}", proposalId, proposal.Status);
            return;
        }

        var success = e.Type == EventType.RecoveryCompleted;
        proposal.Status = success ? ProposalStatus.Succeeded : ProposalStatus.Failed;
        var execution = proposal.Executions.OrderByDescending(x => x.Attempt).FirstOrDefault(x => x.CompletedAt == null);
        if (execution is not null)
        {
            execution.CompletedAt = e.Timestamp;
            execution.Success = success;
            execution.Result = e.Message;
        }

        if (success)
        {
            // The fault these were about is gone; nothing else may be approved against it.
            var stale = await db.Proposals.Where(p => p.SessionId == proposal.SessionId && p.Status == ProposalStatus.Pending).ToListAsync(ct).ConfigureAwait(false);
            foreach (var other in stale)
            {
                other.Status = ProposalStatus.Expired;
                other.DecisionNote ??= $"Fault resolved by proposal {proposalId}.";
            }
        }

        // Status change and audit row are saved together: a client that sees "Succeeded" can always find "RecoverySucceeded".
        StageAudit(db, "system", success ? "RecoverySucceeded" : "RecoveryFailed", proposalId, proposal.SessionId, e.Message);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await NotifyAsync(proposalId, ct).ConfigureAwait(false);
        _logger.LogInformation("Recovery proposal {Id} finished: {Outcome}", proposalId, proposal.Status);
    }

    private async Task ExpireOpenAsync(CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var open = await db.Proposals.Include(p => p.Executions).Where(p => p.Status == ProposalStatus.Pending || p.Status == ProposalStatus.Executing).ToListAsync(ct).ConfigureAwait(false);
        foreach (var p in open)
        {
            if (p.Status == ProposalStatus.Executing)
            {
                p.Status = ProposalStatus.Failed;
                foreach (var x in p.Executions.Where(x => x.CompletedAt == null))
                {
                    x.CompletedAt = _time.GetUtcNow();
                    x.Success = false;
                    x.Result = "Interrupted by a simulation reset.";
                }
            }
            else
            {
                p.Status = ProposalStatus.Expired;
                p.DecisionNote ??= "Simulation was reset before a decision was made.";
            }
        }

        if (open.Count > 0)
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            foreach (var p in open)
            {
                await NotifyAsync(p.Id, ct).ConfigureAwait(false);
            }
        }
    }

    // ----- helpers -----

    private async Task NotifyAsync(int proposalId, CancellationToken ct)
    {
        try
        {
            await _notifier.SendAsync("recoveryUpdated", await GetAsync(proposalId, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Could not push recovery update for proposal {Id}", proposalId);
        }
    }

    private static string RequireOperator(string? name) => OperatorName.Normalize(name);

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    public static RecoveryProposalDto ToDto(RecoveryProposalRecord p)
    {
        var def = FaultCatalog.RecoveryActions.FirstOrDefault(a => a.Action.ToString() == p.Action);
        return new RecoveryProposalDto(
            p.Id,
            p.SessionId,
            p.FaultEventId,
            p.ReportId,
            p.Action,
            def?.DisplayName ?? p.Action,
            def?.Description ?? string.Empty,
            def?.Risk ?? string.Empty,
            def?.Steps.Select(s => s.Name).ToList() ?? [],
            p.Reason,
            p.ProposedBy,
            p.Status.ToString(),
            p.ProposedAt,
            p.DecidedAt,
            p.DecidedBy,
            p.DecisionNote,
            [.. p.Executions.OrderBy(x => x.Attempt).Select(x => new RecoveryExecutionDto(x.Attempt, x.StartedAt, x.CompletedAt, x.Success, x.Result))]);
    }
}
