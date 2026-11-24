using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgencyHub.Modules.Monitoring.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InitialMonitoring : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "monitoring");

            migrationBuilder.CreateTable(
                name: "CheckResults",
                schema: "monitoring",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MonitoredSiteId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CheckedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    IsUp = table.Column<bool>(type: "bit", nullable: false),
                    HttpStatus = table.Column<int>(type: "int", nullable: true),
                    ResponseTimeMs = table.Column<int>(type: "int", nullable: false),
                    Failure = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CheckResults", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Incidents",
                schema: "monitoring",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MonitoredSiteId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WebsiteId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StartedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ResolvedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Failure = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    HttpStatus = table.Column<int>(type: "int", nullable: true),
                    Cause = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    Recommendation = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    DownNotifiedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RecoveryNotifiedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Incidents", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MonitoredSites",
                schema: "monitoring",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WebsiteId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Url = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    Host = table.Column<string>(type: "nvarchar(253)", maxLength: 253, nullable: false),
                    IsEnabled = table.Column<bool>(type: "bit", nullable: false),
                    IntervalSeconds = table.Column<int>(type: "int", nullable: false),
                    NextCheckAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastCheckedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    State = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ConsecutiveFailures = table.Column<int>(type: "int", nullable: false),
                    LastHttpStatus = table.Column<int>(type: "int", nullable: true),
                    LastResponseTimeMs = table.Column<int>(type: "int", nullable: true),
                    LastFailure = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    OpenIncidentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SslCheckedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    SslNotAfterUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    SslValid = table.Column<bool>(type: "bit", nullable: true),
                    SslIssuer = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    SslProtocol = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    SslError = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MonitoredSites", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CheckResults_AgencyId_MonitoredSiteId_CheckedAtUtc",
                schema: "monitoring",
                table: "CheckResults",
                columns: new[] { "AgencyId", "MonitoredSiteId", "CheckedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CheckResults_CheckedAtUtc",
                schema: "monitoring",
                table: "CheckResults",
                column: "CheckedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_Incidents_AgencyId_WebsiteId_StartedAtUtc",
                schema: "monitoring",
                table: "Incidents",
                columns: new[] { "AgencyId", "WebsiteId", "StartedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_MonitoredSites_AgencyId_WebsiteId",
                schema: "monitoring",
                table: "MonitoredSites",
                columns: new[] { "AgencyId", "WebsiteId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MonitoredSites_IsEnabled_NextCheckAtUtc",
                schema: "monitoring",
                table: "MonitoredSites",
                columns: new[] { "IsEnabled", "NextCheckAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CheckResults",
                schema: "monitoring");

            migrationBuilder.DropTable(
                name: "Incidents",
                schema: "monitoring");

            migrationBuilder.DropTable(
                name: "MonitoredSites",
                schema: "monitoring");
        }
    }
}
