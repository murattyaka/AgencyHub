using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgencyHub.Modules.Automation.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class WorkflowScheduleZone : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ScheduleZoneId",
                schema: "automation",
                table: "Workflows",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ScheduleZoneId",
                schema: "automation",
                table: "Workflows");
        }
    }
}
