using System.Text.Json;
using System.Text.Json.Serialization;
using HandlerGuard.Core.Application;
using HandlerGuard.Core.Common;
using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HandlerGuard.Infrastructure.Services;

public sealed record AgentStep(int Index, string Kind, string Title, string Detail, string Status, DateTimeOffset At, double? DurationMs);

public sealed record StoredReport(
    int Id,
    int SessionId,
    int? FaultEventId,
    DateTimeOffset CreatedAt,
    string Mode,
    string NarrativeSource,
    string? NarrativeNote,
    string? LlmModel,
    DiagnosticReport Report,
    IReadOnlyList<AgentStep> Steps);

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        WriteIndented = false,
    };
}

/// <summary>Persists diagnostic reports together with the agent's tool activity.</summary>
public sealed class ReportStore
{
    private readonly IDbContextFactory<HandlerGuardDbContext> _factory;
    private readonly IMachineContext _context;
    private readonly IAuditLog _audit;
    private readonly IEventPipeline? _events;

    public ReportStore(IDbContextFactory<HandlerGuardDbContext> factory, IMachineContext context, IAuditLog audit, IEventPipeline? events = null)
    {
        _events = events;
        _factory = factory;
        _context = context;
        _audit = audit;
    }

    public async Task<StoredReport> SaveAsync(DiagnosticReport report, IReadOnlyList<AgentStep> steps, string mode, string narrativeSource, string? narrativeNote, string? model, CancellationToken ct = default)
    {
        if (_events is not null)
        {
            // The report links to the open fault and its audit row must come after "MachineFaulted": let the recorder catch up.
            if (!await _events.WaitUntilHandledAsync(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false))
            {
                throw new ConflictException("The machine's event recorder is not keeping up, so the report cannot be linked to the fault yet. Try again.", "events_not_recorded");
            }
        }

        var sessionId = _context.SessionId ?? throw new ConflictException("No active machine session to attach the report to.", "no_session");
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var record = new DiagnosticReportRecord
        {
            SessionId = sessionId,
            FaultEventId = _context.OpenFaultEventId,
            CreatedAt = report.GeneratedAt,
            Mode = mode,
            NarrativeSource = narrativeSource,
            NarrativeNote = narrativeNote,
            LlmModel = model,
            Verdict = report.Verdict.ToString(),
            RootCauseKey = report.RootCauseKey,
            Confidence = report.Confidence,
            DetectedIssue = report.DetectedIssue,
            ReportJson = JsonSerializer.Serialize(report, Json.Options),
            StepsJson = JsonSerializer.Serialize(steps, Json.Options),
        };
        db.Reports.Add(record);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await _audit.WriteAsync("diagnostic-agent", "ReportCreated", "DiagnosticReport", record.Id.ToString(), sessionId, $"{record.Verdict}: {record.RootCauseKey} ({record.Confidence:0.00})", ct).ConfigureAwait(false);
        return ToStored(record);
    }

    public async Task UpdateStepsAsync(int id, IReadOnlyList<AgentStep> steps, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var r = await db.Reports.FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (r is not null)
        {
            r.StepsJson = JsonSerializer.Serialize(steps, Json.Options);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }

    public async Task<StoredReport> GetAsync(int id, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var r = await db.Reports.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false)
            ?? throw new NotFoundException($"Diagnostic report {id} not found.", "report_not_found");
        return ToStored(r);
    }

    public async Task<IReadOnlyList<StoredReport>> ListAsync(int? sessionId, int limit, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var q = db.Reports.AsNoTracking().AsQueryable();
        if (sessionId is not null)
        {
            q = q.Where(r => r.SessionId == sessionId);
        }

        var list = await q.OrderByDescending(r => r.Id).Take(Math.Clamp(limit, 1, 200)).ToListAsync(ct).ConfigureAwait(false);
        return [.. list.Select(ToStored)];
    }

    private static StoredReport ToStored(DiagnosticReportRecord r) =>
        new(
            r.Id,
            r.SessionId,
            r.FaultEventId,
            r.CreatedAt,
            r.Mode,
            r.NarrativeSource,
            r.NarrativeNote,
            r.LlmModel,
            JsonSerializer.Deserialize<DiagnosticReport>(r.ReportJson, Json.Options)!,
            JsonSerializer.Deserialize<List<AgentStep>>(r.StepsJson, Json.Options) ?? []);
}
