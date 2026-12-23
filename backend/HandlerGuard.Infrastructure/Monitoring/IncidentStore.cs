using System.Globalization;
using System.Text.Json;
using HandlerGuard.Core.Application;
using HandlerGuard.Core.Common;
using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Core.Monitoring;
using HandlerGuard.Infrastructure.Persistence;
using HandlerGuard.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HandlerGuard.Infrastructure.Monitoring;

public sealed record RuleDiagnosisDto(int ReportId, string Verdict, string Cause, string CauseText, double Confidence, string Issue, IReadOnlyList<string> Evidence, string? SuggestedAction, IReadOnlyList<string> RecommendedActions);

public sealed record EmailDto(string Status, DateTimeOffset? At, string? Error);

public sealed record IncidentDto(
    int Id,
    int? SessionId,
    string Kind,
    string Status,
    string Severity,
    IReadOnlyList<SignalSummary> Signals,
    DateTimeOffset OpenedAt,
    DateTimeOffset? EscalatedAt,
    DateTimeOffset? ClosedAt,
    string? CloseReason,
    int? ProposalId,
    RuleDiagnosisDto? Rules,
    string? RuleError,
    ModelDiagnosis? Model,
    string Comparison,
    bool NeedsReview,
    EmailDto Email,
    EmailDto FollowUp,
    EmailDto Disagreement);

/// <summary>Persists incidents, records them in the audit log and tells connected clients.</summary>
public sealed class IncidentStore
{
    private readonly IDbContextFactory<HandlerGuardDbContext> _factory;
    private readonly IAuditLog _audit;
    private readonly IRealtimeNotifier _notifier;
    private readonly ILogger<IncidentStore> _logger;

    // Several steps of one incident can finish at the same time; one writer at a time keeps read-modify-write safe.
    private readonly SemaphoreSlim _writer = new(1, 1);

    public IncidentStore(IDbContextFactory<HandlerGuardDbContext> factory, IAuditLog audit, IRealtimeNotifier notifier, ILogger<IncidentStore> logger)
    {
        _factory = factory;
        _audit = audit;
        _notifier = notifier;
        _logger = logger;
    }

    public async Task<int> CreateAsync(IncidentRecord record, CancellationToken ct)
    {
        await using (var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            db.Incidents.Add(record);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        await AuditAsync(record.Id, "IncidentOpened", $"{record.Kind} {record.Severity}", ct).ConfigureAwait(false);
        await NotifyAsync(record.Id, ct).ConfigureAwait(false);
        return record.Id;
    }

    public async Task<IncidentDto> UpdateAsync(int id, Action<IncidentRecord> change, CancellationToken ct)
    {
        await _writer.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var record = await db.Incidents.FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false) ?? throw NotFound(id);
            change(record);
            await CompareAsync(db, record, ct).ConfigureAwait(false);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writer.Release();
        }

        return await NotifyAsync(id, ct).ConfigureAwait(false);
    }

    public Task AuditAsync(int id, string action, string? details, CancellationToken ct) =>
        _audit.WriteAsync("monitor", action, "Incident", id.ToString(CultureInfo.InvariantCulture), null, details, ct);

    public async Task<IncidentDto> GetAsync(int id, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var record = await db.Incidents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false) ?? throw NotFound(id);
        return ToDto(record, await RulesAsync(db, record.ReportId, ct).ConfigureAwait(false));
    }

    public async Task<IReadOnlyList<IncidentDto>> ListAsync(int limit, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var records = await db.Incidents.AsNoTracking().OrderByDescending(x => x.Id).Take(Math.Clamp(limit, 1, 200)).ToListAsync(ct).ConfigureAwait(false);
        var result = new List<IncidentDto>();
        foreach (var r in records)
        {
            result.Add(ToDto(r, await RulesAsync(db, r.ReportId, ct).ConfigureAwait(false)));
        }

        return result;
    }

    /// <summary>After a crash or shutdown nothing will finish these any more.</summary>
    public async Task CloseInterruptedAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        foreach (var r in await db.Incidents.Where(x => x.Status == IncidentStatus.Open || x.ModelJson == null || x.Email == EmailStatus.Pending || x.FollowUp == EmailStatus.Pending || x.Disagreement == EmailStatus.Pending).ToListAsync(ct).ConfigureAwait(false))
        {
            if (r.Status == IncidentStatus.Open)
            {
                r.Status = IncidentStatus.Closed;
                r.ClosedAt = now;
                r.CloseReason = "Interrupted: the application stopped";
            }

            r.ModelJson ??= Serialize(new ModelDiagnosis(ModelDiagnosisStatus.Unavailable, Note: "The application stopped before the model finished."));
            await CompareAsync(db, r, ct).ConfigureAwait(false);
            if (r.Email == EmailStatus.Pending)
            {
                (r.Email, r.EmailError) = (EmailStatus.Failed, "The application stopped before the email was sent.");
            }

            if (r.FollowUp == EmailStatus.Pending)
            {
                (r.FollowUp, r.FollowUpError) = (EmailStatus.Failed, "The application stopped before the email was sent.");
            }

            if (r.Disagreement == EmailStatus.Pending)
            {
                (r.Disagreement, r.DisagreementError) = (EmailStatus.Failed, "The application stopped before the email was sent.");
            }
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json.Options);

    private static async Task CompareAsync(HandlerGuardDbContext db, IncidentRecord r, CancellationToken ct)
    {
        var rules = await RulesAsync(db, r.ReportId, ct).ConfigureAwait(false);
        var model = Model(r);
        var comparison = DiagnosisComparer.Compare(rules?.Cause, rules?.SuggestedAction, model);
        r.Comparison = comparison.ToString();
        r.NeedsReview = (rules is not null || r.RuleError is not null) && DiagnosisComparer.NeedsReview(comparison, rules?.Cause);
    }

    private static async Task<RuleDiagnosisDto?> RulesAsync(HandlerGuardDbContext db, int? reportId, CancellationToken ct)
    {
        if (reportId is null || await db.Reports.AsNoTracking().FirstOrDefaultAsync(x => x.Id == reportId, ct).ConfigureAwait(false) is not { } stored)
        {
            return null;
        }

        var r = JsonSerializer.Deserialize<DiagnosticReport>(stored.ReportJson, Json.Options)!;
        return new RuleDiagnosisDto(
            stored.Id,
            r.Verdict.ToString(),
            r.RootCauseKey,
            r.SuspectedRootCause,
            r.Confidence,
            r.DetectedIssue,
            [.. r.Evidence.Where(e => e.Supports == "supports").Select(e => e.Observation)],
            r.RecommendedRecovery?.ToString(),
            r.RecommendedActions);
    }

    private static ModelDiagnosis? Model(IncidentRecord r) => r.ModelJson is null ? null : JsonSerializer.Deserialize<ModelDiagnosis>(r.ModelJson, Json.Options);

    private static IncidentDto ToDto(IncidentRecord r, RuleDiagnosisDto? rules) =>
        new(
            r.Id,
            r.SessionId,
            r.Kind,
            r.Status.ToString(),
            r.Severity,
            JsonSerializer.Deserialize<List<SignalSummary>>(r.SignalsJson, Json.Options) ?? [],
            r.OpenedAt,
            r.EscalatedAt,
            r.ClosedAt,
            r.CloseReason,
            r.ProposalId,
            rules,
            r.RuleError,
            Model(r),
            r.Comparison,
            r.NeedsReview,
            new EmailDto(r.Email.ToString(), r.EmailAt, r.EmailError),
            new EmailDto(r.FollowUp.ToString(), r.FollowUpAt, r.FollowUpError),
            new EmailDto(r.Disagreement.ToString(), r.DisagreementAt, r.DisagreementError));

    private async Task<IncidentDto> NotifyAsync(int id, CancellationToken ct)
    {
        var dto = await GetAsync(id, ct).ConfigureAwait(false);
        try
        {
            await _notifier.SendAsync("incidentUpdated", dto, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not push incident {Id}", id);
        }

        return dto;
    }

    private static NotFoundException NotFound(int id) => new($"Incident {id} not found.", "incident_not_found");
}
