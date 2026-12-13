using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HandlerGuard.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AuditLog",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Timestamp = table.Column<long>(type: "INTEGER", nullable: false),
                    Actor = table.Column<string>(type: "TEXT", nullable: false),
                    Action = table.Column<string>(type: "TEXT", nullable: false),
                    EntityType = table.Column<string>(type: "TEXT", nullable: false),
                    EntityId = table.Column<string>(type: "TEXT", nullable: true),
                    SessionId = table.Column<int>(type: "INTEGER", nullable: true),
                    Details = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditLog", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MachineSessions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    StartedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    EndedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    EndReason = table.Column<string>(type: "TEXT", nullable: true),
                    SimDurationSec = table.Column<double>(type: "REAL", nullable: false),
                    Processed = table.Column<int>(type: "INTEGER", nullable: false),
                    Passed = table.Column<int>(type: "INTEGER", nullable: false),
                    Failed = table.Column<int>(type: "INTEGER", nullable: false),
                    Dropped = table.Column<int>(type: "INTEGER", nullable: false),
                    PickFailures = table.Column<int>(type: "INTEGER", nullable: false),
                    FaultCount = table.Column<int>(type: "INTEGER", nullable: false),
                    AvailabilityPct = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MachineSessions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "FaultEvents",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SessionId = table.Column<int>(type: "INTEGER", nullable: false),
                    Scenario = table.Column<string>(type: "TEXT", nullable: false),
                    AffectedComponent = table.Column<string>(type: "TEXT", nullable: false),
                    InjectedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    FaultedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    ResolvedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    Resolution = table.Column<string>(type: "TEXT", nullable: true),
                    RecoveryFailsOnce = table.Column<bool>(type: "INTEGER", nullable: false),
                    FaultAlarmCodes = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FaultEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FaultEvents_MachineSessions_SessionId",
                        column: x => x.SessionId,
                        principalTable: "MachineSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TelemetrySummaries",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SessionId = table.Column<int>(type: "INTEGER", nullable: false),
                    At = table.Column<long>(type: "INTEGER", nullable: false),
                    FromSimTime = table.Column<double>(type: "REAL", nullable: false),
                    ToSimTime = table.Column<double>(type: "REAL", nullable: false),
                    State = table.Column<string>(type: "TEXT", nullable: false),
                    SampleCount = table.Column<int>(type: "INTEGER", nullable: false),
                    VacuumHoldMean = table.Column<double>(type: "REAL", nullable: true),
                    VacuumHoldMin = table.Column<double>(type: "REAL", nullable: true),
                    MotorCurrentMean = table.Column<double>(type: "REAL", nullable: false),
                    MotorCurrentMax = table.Column<double>(type: "REAL", nullable: false),
                    PositioningErrorMean = table.Column<double>(type: "REAL", nullable: false),
                    PositioningErrorMax = table.Column<double>(type: "REAL", nullable: false),
                    TemperatureMean = table.Column<double>(type: "REAL", nullable: false),
                    VisionResponseMean = table.Column<double>(type: "REAL", nullable: false),
                    VisionResponseMax = table.Column<double>(type: "REAL", nullable: false),
                    CycleTimeSec = table.Column<double>(type: "REAL", nullable: false),
                    PickSuccessPct = table.Column<double>(type: "REAL", nullable: false),
                    AvailabilityPct = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TelemetrySummaries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TelemetrySummaries_MachineSessions_SessionId",
                        column: x => x.SessionId,
                        principalTable: "MachineSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AlarmRecords",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SessionId = table.Column<int>(type: "INTEGER", nullable: false),
                    FaultEventId = table.Column<int>(type: "INTEGER", nullable: true),
                    EngineAlarmId = table.Column<int>(type: "INTEGER", nullable: false),
                    Code = table.Column<string>(type: "TEXT", nullable: false),
                    Severity = table.Column<string>(type: "TEXT", nullable: false),
                    Component = table.Column<string>(type: "TEXT", nullable: false),
                    Message = table.Column<string>(type: "TEXT", nullable: false),
                    RaisedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    ClearedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    ClearReason = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlarmRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AlarmRecords_FaultEvents_FaultEventId",
                        column: x => x.FaultEventId,
                        principalTable: "FaultEvents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_AlarmRecords_MachineSessions_SessionId",
                        column: x => x.SessionId,
                        principalTable: "MachineSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "DiagnosticReports",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SessionId = table.Column<int>(type: "INTEGER", nullable: false),
                    FaultEventId = table.Column<int>(type: "INTEGER", nullable: true),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    Mode = table.Column<string>(type: "TEXT", nullable: false),
                    NarrativeSource = table.Column<string>(type: "TEXT", nullable: false),
                    NarrativeNote = table.Column<string>(type: "TEXT", nullable: true),
                    LlmModel = table.Column<string>(type: "TEXT", nullable: true),
                    Verdict = table.Column<string>(type: "TEXT", nullable: false),
                    RootCauseKey = table.Column<string>(type: "TEXT", nullable: false),
                    Confidence = table.Column<double>(type: "REAL", nullable: false),
                    DetectedIssue = table.Column<string>(type: "TEXT", nullable: false),
                    ReportJson = table.Column<string>(type: "TEXT", nullable: false),
                    StepsJson = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiagnosticReports", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DiagnosticReports_FaultEvents_FaultEventId",
                        column: x => x.FaultEventId,
                        principalTable: "FaultEvents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_DiagnosticReports_MachineSessions_SessionId",
                        column: x => x.SessionId,
                        principalTable: "MachineSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "RecoveryProposals",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SessionId = table.Column<int>(type: "INTEGER", nullable: false),
                    FaultEventId = table.Column<int>(type: "INTEGER", nullable: true),
                    ReportId = table.Column<int>(type: "INTEGER", nullable: true),
                    Action = table.Column<string>(type: "TEXT", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", nullable: false),
                    ProposedBy = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    ProposedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    DecidedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    DecidedBy = table.Column<string>(type: "TEXT", nullable: true),
                    DecisionNote = table.Column<string>(type: "TEXT", nullable: true),
                    SupersededById = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecoveryProposals", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RecoveryProposals_DiagnosticReports_ReportId",
                        column: x => x.ReportId,
                        principalTable: "DiagnosticReports",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_RecoveryProposals_FaultEvents_FaultEventId",
                        column: x => x.FaultEventId,
                        principalTable: "FaultEvents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_RecoveryProposals_MachineSessions_SessionId",
                        column: x => x.SessionId,
                        principalTable: "MachineSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "RecoveryExecutions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ProposalId = table.Column<int>(type: "INTEGER", nullable: false),
                    Attempt = table.Column<int>(type: "INTEGER", nullable: false),
                    StartedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    CompletedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    Success = table.Column<bool>(type: "INTEGER", nullable: true),
                    Result = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecoveryExecutions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RecoveryExecutions_RecoveryProposals_ProposalId",
                        column: x => x.ProposalId,
                        principalTable: "RecoveryProposals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AlarmRecords_FaultEventId",
                table: "AlarmRecords",
                column: "FaultEventId");

            migrationBuilder.CreateIndex(
                name: "IX_AlarmRecords_SessionId_EngineAlarmId",
                table: "AlarmRecords",
                columns: new[] { "SessionId", "EngineAlarmId" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditLog_EntityType_EntityId",
                table: "AuditLog",
                columns: new[] { "EntityType", "EntityId" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditLog_Timestamp",
                table: "AuditLog",
                column: "Timestamp");

            migrationBuilder.CreateIndex(
                name: "IX_DiagnosticReports_FaultEventId",
                table: "DiagnosticReports",
                column: "FaultEventId");

            migrationBuilder.CreateIndex(
                name: "IX_DiagnosticReports_SessionId",
                table: "DiagnosticReports",
                column: "SessionId");

            migrationBuilder.CreateIndex(
                name: "IX_FaultEvents_SessionId",
                table: "FaultEvents",
                column: "SessionId");

            migrationBuilder.CreateIndex(
                name: "IX_RecoveryExecutions_ProposalId",
                table: "RecoveryExecutions",
                column: "ProposalId");

            migrationBuilder.CreateIndex(
                name: "IX_RecoveryProposals_FaultEventId",
                table: "RecoveryProposals",
                column: "FaultEventId");

            migrationBuilder.CreateIndex(
                name: "IX_RecoveryProposals_ReportId",
                table: "RecoveryProposals",
                column: "ReportId");

            migrationBuilder.CreateIndex(
                name: "IX_RecoveryProposals_SessionId",
                table: "RecoveryProposals",
                column: "SessionId");

            migrationBuilder.CreateIndex(
                name: "IX_TelemetrySummaries_SessionId",
                table: "TelemetrySummaries",
                column: "SessionId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AlarmRecords");

            migrationBuilder.DropTable(
                name: "AuditLog");

            migrationBuilder.DropTable(
                name: "RecoveryExecutions");

            migrationBuilder.DropTable(
                name: "TelemetrySummaries");

            migrationBuilder.DropTable(
                name: "RecoveryProposals");

            migrationBuilder.DropTable(
                name: "DiagnosticReports");

            migrationBuilder.DropTable(
                name: "FaultEvents");

            migrationBuilder.DropTable(
                name: "MachineSessions");
        }
    }
}
