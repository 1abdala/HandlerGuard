using Microsoft.EntityFrameworkCore;

namespace HandlerGuard.Infrastructure.Persistence;

public class HandlerGuardDbContext : DbContext
{
    public HandlerGuardDbContext(DbContextOptions<HandlerGuardDbContext> options)
        : base(options)
    {
    }

    public DbSet<MachineSessionRecord> Sessions => Set<MachineSessionRecord>();

    public DbSet<FaultEventRecord> FaultEvents => Set<FaultEventRecord>();

    public DbSet<AlarmRecord> Alarms => Set<AlarmRecord>();

    public DbSet<TelemetrySummaryRecord> TelemetrySummaries => Set<TelemetrySummaryRecord>();

    public DbSet<DiagnosticReportRecord> Reports => Set<DiagnosticReportRecord>();

    public DbSet<RecoveryProposalRecord> Proposals => Set<RecoveryProposalRecord>();

    public DbSet<RecoveryExecutionRecord> Executions => Set<RecoveryExecutionRecord>();

    public DbSet<AuditLogRecord> AuditLog => Set<AuditLogRecord>();

    public DbSet<IncidentRecord> Incidents => Set<IncidentRecord>();

    /// <summary>
    /// SQLite has no native timestamp type and EF refuses to ORDER BY a DateTimeOffset stored as text, so all timestamps
    /// are stored as UTC ticks (integers): sortable, comparable and timezone-independent.
    /// </summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcTicksConverter>();
        configurationBuilder.Properties<DateTimeOffset?>().HaveConversion<NullableUtcTicksConverter>();
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<MachineSessionRecord>(e =>
        {
            e.ToTable("MachineSessions");
            e.HasMany(x => x.Faults).WithOne(x => x.Session).HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<FaultEventRecord>(e =>
        {
            e.ToTable("FaultEvents");
            e.HasIndex(x => x.SessionId);
        });

        b.Entity<AlarmRecord>(e =>
        {
            e.ToTable("AlarmRecords");
            e.HasIndex(x => new { x.SessionId, x.EngineAlarmId });
            e.HasOne<MachineSessionRecord>().WithMany().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<FaultEventRecord>().WithMany().HasForeignKey(x => x.FaultEventId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<TelemetrySummaryRecord>(e =>
        {
            e.ToTable("TelemetrySummaries");
            e.HasIndex(x => x.SessionId);
            e.HasOne<MachineSessionRecord>().WithMany().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<DiagnosticReportRecord>(e =>
        {
            e.ToTable("DiagnosticReports");
            e.HasIndex(x => x.SessionId);
            e.HasOne<MachineSessionRecord>().WithMany().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<FaultEventRecord>().WithMany().HasForeignKey(x => x.FaultEventId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<RecoveryProposalRecord>(e =>
        {
            e.ToTable("RecoveryProposals");
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => x.SessionId);
            e.HasOne<MachineSessionRecord>().WithMany().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<FaultEventRecord>().WithMany().HasForeignKey(x => x.FaultEventId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<DiagnosticReportRecord>().WithMany().HasForeignKey(x => x.ReportId).OnDelete(DeleteBehavior.SetNull);
            e.HasMany(x => x.Executions).WithOne(x => x.Proposal).HasForeignKey(x => x.ProposalId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<RecoveryExecutionRecord>(e => e.ToTable("RecoveryExecutions"));

        b.Entity<IncidentRecord>(e =>
        {
            e.ToTable("Incidents");
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Email).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.FollowUp).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => x.SessionId);
            e.HasOne<MachineSessionRecord>().WithMany().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<DiagnosticReportRecord>().WithMany().HasForeignKey(x => x.ReportId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<RecoveryProposalRecord>().WithMany().HasForeignKey(x => x.ProposalId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<AuditLogRecord>(e =>
        {
            e.ToTable("AuditLog");
            e.HasIndex(x => x.Timestamp);
            e.HasIndex(x => new { x.EntityType, x.EntityId });
        });
    }
}

internal sealed class UtcTicksConverter : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTimeOffset, long>
{
    public UtcTicksConverter()
        : base(v => v.UtcTicks, v => new DateTimeOffset(v, TimeSpan.Zero))
    {
    }
}

internal sealed class NullableUtcTicksConverter : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTimeOffset?, long?>
{
    public NullableUtcTicksConverter()
        : base(v => v.HasValue ? v.Value.UtcTicks : null, v => v.HasValue ? new DateTimeOffset(v.Value, TimeSpan.Zero) : null)
    {
    }
}
