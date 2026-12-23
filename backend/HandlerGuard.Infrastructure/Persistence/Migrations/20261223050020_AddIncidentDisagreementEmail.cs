using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HandlerGuard.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddIncidentDisagreementEmail : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Disagreement",
                table: "Incidents",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "DisagreementAt",
                table: "Incidents",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DisagreementError",
                table: "Incidents",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Disagreement",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "DisagreementAt",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "DisagreementError",
                table: "Incidents");
        }
    }
}
