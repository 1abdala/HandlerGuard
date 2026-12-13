using HandlerGuard.Core.Common;
using HandlerGuard.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HandlerGuard.Infrastructure.Services;

public sealed record SessionSummaryDto(
    int Id,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    string? EndReason,
    double SimDurationSec,
    int Processed,
    int Passed,
    int Failed,
    int Dropped,
    int PickFailures,
    int FaultCount,
    double AvailabilityPct,
    int ReportCount,
    int ProposalCount);

public sealed record FaultTraceDto(
    int Id,
    string Scenario,
    string AffectedComponent,
    DateTimeOffset InjectedAt,
    DateTimeOffset? FaultedAt,
    DateTimeOffset? ResolvedAt,
    string Status,
    string? Resolution,
    string? FaultAlarmCodes,
    IReadOnlyList<ReportSummaryDto> Reports,
    IReadOnlyList<RecoveryProposalDto> Proposals);

public sealed record ReportSummaryDto(int Id, DateTimeOffset CreatedAt, string Mode, string Verdict, string RootCauseKey, double Confidence, string DetectedIssue, string NarrativeSource);

public sealed record AlarmRecordDto(int Id, string Code, string Severity, string Component, string Message, DateTimeOffset RaisedAt, DateTimeOffset? ClearedAt, string? ClearReason, int? FaultEventId);

public sealed record TelemetrySummaryDto(DateTimeOffset At, double ToSimTime, string State, double? VacuumHoldMean, double MotorCurrentMean, double PositioningErrorMean, double TemperatureMean, double VisionResponseMean, double CycleTimeSec, double AvailabilityPct);

public sealed record SessionDetailDto(
    SessionSummaryDto Session,
    IReadOnlyList<FaultTraceDto> Faults,
    IReadOnlyList<ReportSummaryDto> UnlinkedReports,
    IReadOnlyList<AlarmRecordDto> Alarms,
    IReadOnlyList<TelemetrySummaryDto> Telemetry);

public sealed record AuditEntryDto(int Id, DateTimeOffset Timestamp, string Actor, string Action, string EntityType, string? EntityId, int? SessionId, string? Details);

/// <summary>Read side of the audit trail: sessions and the fault → report → proposal → execution chain.</summary>
public sealed class HistoryService
{
    private readonly IDbContextFactory<HandlerGuardDbContext> _factory;

    public HistoryService(IDbContextFactory<HandlerGuardDbContext> factory)
    {
        _factory = factory;
    }

    public async Task<IReadOnlyList<SessionSummaryDto>> ListSessionsAsync(int limit, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var sessions = await db.Sessions.AsNoTracking().OrderByDescending(s => s.Id).Take(Math.Clamp(limit, 1, 200)).ToListAsync(ct).ConfigureAwait(false);
        var ids = sessions.Select(s => s.Id).ToList();
        var reports = await db.Reports.Where(r => ids.Contains(r.SessionId)).GroupBy(r => r.SessionId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct).ConfigureAwait(false);
        var proposals = await db.Proposals.Where(r => ids.Contains(r.SessionId)).GroupBy(r => r.SessionId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct).ConfigureAwait(false);
        return [.. sessions.Select(s => ToSummary(s, reports.GetValueOrDefault(s.Id), proposals.GetValueOrDefault(s.Id)))];
    }

    public async Task<SessionDetailDto> GetSessionAsync(int id, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var s = await db.Sessions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false)
            ?? throw new NotFoundException($"Session {id} not found.", "session_not_found");
        var faults = await db.FaultEvents.AsNoTracking().Where(f => f.SessionId == id).OrderBy(f => f.Id).ToListAsync(ct).ConfigureAwait(false);
        var reports = await db.Reports.AsNoTracking().Where(r => r.SessionId == id).OrderBy(r => r.Id).ToListAsync(ct).ConfigureAwait(false);
        var proposals = await db.Proposals.Include(p => p.Executions).AsNoTracking().Where(p => p.SessionId == id).OrderBy(p => p.Id).ToListAsync(ct).ConfigureAwait(false);
        var alarms = await db.Alarms.AsNoTracking().Where(a => a.SessionId == id).OrderBy(a => a.RaisedAt).Take(1000).ToListAsync(ct).ConfigureAwait(false);

        // A long session stores one summary per 5 simulated seconds. Downsample in SQL (about 240 points) instead of
        // loading every row just to throw most of them away.
        var telemetryCount = await db.TelemetrySummaries.Where(t => t.SessionId == id).CountAsync(ct).ConfigureAwait(false);
        var step = Math.Max(1, telemetryCount / 240);
        var telemetry = await db.TelemetrySummaries.AsNoTracking().Where(t => t.SessionId == id && t.Id % step == 0).OrderBy(t => t.At).Take(300).ToListAsync(ct).ConfigureAwait(false);

        var traces = faults.Select(f => new FaultTraceDto(
            f.Id,
            f.Scenario,
            f.AffectedComponent,
            f.InjectedAt,
            f.FaultedAt,
            f.ResolvedAt,
            f.Status,
            f.Resolution,
            f.FaultAlarmCodes,
            [.. reports.Where(r => r.FaultEventId == f.Id).Select(ToReportSummary)],
            [.. proposals.Where(p => p.FaultEventId == f.Id).Select(RecoveryService.ToDto)])).ToList();
        var unlinked = reports.Where(r => r.FaultEventId is null).Select(ToReportSummary).ToList();
        return new SessionDetailDto(
            ToSummary(s, reports.Count, proposals.Count),
            traces,
            unlinked,
            [.. alarms.Select(a => new AlarmRecordDto(a.Id, a.Code, a.Severity, a.Component, a.Message, a.RaisedAt, a.ClearedAt, a.ClearReason, a.FaultEventId))],
            [.. telemetry.Select(t => new TelemetrySummaryDto(t.At, t.ToSimTime, t.State, t.VacuumHoldMean, t.MotorCurrentMean, t.PositioningErrorMean, t.TemperatureMean, t.VisionResponseMean, t.CycleTimeSec, t.AvailabilityPct))]);
    }

    public async Task<IReadOnlyList<AuditEntryDto>> AuditAsync(int? sessionId, string? entityType, string? entityId, int limit, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var q = db.AuditLog.AsNoTracking().AsQueryable();
        if (sessionId is not null)
        {
            q = q.Where(a => a.SessionId == sessionId);
        }

        if (!string.IsNullOrWhiteSpace(entityType))
        {
            q = q.Where(a => a.EntityType == entityType);
        }

        if (!string.IsNullOrWhiteSpace(entityId))
        {
            q = q.Where(a => a.EntityId == entityId);
        }

        var list = await q.OrderByDescending(a => a.Id).Take(Math.Clamp(limit, 1, 500)).ToListAsync(ct).ConfigureAwait(false);
        return [.. list.Select(a => new AuditEntryDto(a.Id, a.Timestamp, a.Actor, a.Action, a.EntityType, a.EntityId, a.SessionId, a.Details))];
    }

    private static SessionSummaryDto ToSummary(MachineSessionRecord s, int reports, int proposals) =>
        new(s.Id, s.StartedAt, s.EndedAt, s.EndReason, s.SimDurationSec, s.Processed, s.Passed, s.Failed, s.Dropped, s.PickFailures, s.FaultCount, s.AvailabilityPct, reports, proposals);

    private static ReportSummaryDto ToReportSummary(DiagnosticReportRecord r) =>
        new(r.Id, r.CreatedAt, r.Mode, r.Verdict, r.RootCauseKey, r.Confidence, r.DetectedIssue, r.NarrativeSource);
}
