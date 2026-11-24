using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgencyHub.Modules.Automation.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class WorkflowPauseApprovalsWebhooks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SigningSecretProtected",
                schema: "automation",
                table: "Workflows",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TriggerTokenProtected",
                schema: "automation",
                table: "Workflows",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "HeartbeatAtUtc",
                schema: "automation",
                table: "Runs",
                type: "datetimeoffset",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            // Existing runs: last progress = start (keeps the stale-run check meaningful).
            migrationBuilder.Sql("UPDATE [automation].[Runs] SET [HeartbeatAtUtc] = [StartedAtUtc];");

            migrationBuilder.AddColumn<int>(
                name: "NextStep",
                schema: "automation",
                table: "Runs",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ResumeAtUtc",
                schema: "automation",
                table: "Runs",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Approvals",
                schema: "automation",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkflowId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RunId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Step = table.Column<int>(type: "int", nullable: false),
                    WorkflowName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Message = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    ApproverUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    RequestedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ExpiresAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    DecidedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DecidedByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    DecidedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Comment = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Approvals", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Approvals_Runs_RunId",
                        column: x => x.RunId,
                        principalSchema: "automation",
                        principalTable: "Runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Runs_Status_ResumeAtUtc",
                schema: "automation",
                table: "Runs",
                columns: new[] { "Status", "ResumeAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Approvals_AgencyId_RunId_Step",
                schema: "automation",
                table: "Approvals",
                columns: new[] { "AgencyId", "RunId", "Step" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Approvals_AgencyId_Status_RequestedAtUtc",
                schema: "automation",
                table: "Approvals",
                columns: new[] { "AgencyId", "Status", "RequestedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Approvals_RunId",
                schema: "automation",
                table: "Approvals",
                column: "RunId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Approvals",
                schema: "automation");

            migrationBuilder.DropIndex(
                name: "IX_Runs_Status_ResumeAtUtc",
                schema: "automation",
                table: "Runs");

            migrationBuilder.DropColumn(
                name: "SigningSecretProtected",
                schema: "automation",
                table: "Workflows");

            migrationBuilder.DropColumn(
                name: "TriggerTokenProtected",
                schema: "automation",
                table: "Workflows");

            migrationBuilder.DropColumn(
                name: "HeartbeatAtUtc",
                schema: "automation",
                table: "Runs");

            migrationBuilder.DropColumn(
                name: "NextStep",
                schema: "automation",
                table: "Runs");

            migrationBuilder.DropColumn(
                name: "ResumeAtUtc",
                schema: "automation",
                table: "Runs");
        }
    }
}
