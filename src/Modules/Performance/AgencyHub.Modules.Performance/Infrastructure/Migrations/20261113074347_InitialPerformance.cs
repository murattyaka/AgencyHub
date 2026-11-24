using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgencyHub.Modules.Performance.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InitialPerformance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "performance");

            migrationBuilder.CreateTable(
                name: "Runs",
                schema: "performance",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WebsiteId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Strategy = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    RunAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Score = table.Column<int>(type: "int", nullable: true),
                    LcpMs = table.Column<double>(type: "float", nullable: true),
                    Cls = table.Column<double>(type: "float", nullable: true),
                    TbtMs = table.Column<double>(type: "float", nullable: true),
                    FcpMs = table.Column<double>(type: "float", nullable: true),
                    SpeedIndexMs = table.Column<double>(type: "float", nullable: true),
                    TtfbMs = table.Column<double>(type: "float", nullable: true),
                    FieldLcpMs = table.Column<double>(type: "float", nullable: true),
                    FieldInpMs = table.Column<double>(type: "float", nullable: true),
                    FieldCls = table.Column<double>(type: "float", nullable: true),
                    FieldCategory = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    OpportunitiesJson = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    FailureReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Runs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Sites",
                schema: "performance",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WebsiteId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Url = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    IsEnabled = table.Column<bool>(type: "bit", nullable: false),
                    NextRunAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastRunAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Sites", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Runs_AgencyId_WebsiteId_Strategy_RunAtUtc",
                schema: "performance",
                table: "Runs",
                columns: new[] { "AgencyId", "WebsiteId", "Strategy", "RunAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Sites_AgencyId_WebsiteId",
                schema: "performance",
                table: "Sites",
                columns: new[] { "AgencyId", "WebsiteId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Sites_IsEnabled_NextRunAtUtc",
                schema: "performance",
                table: "Sites",
                columns: new[] { "IsEnabled", "NextRunAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Runs",
                schema: "performance");

            migrationBuilder.DropTable(
                name: "Sites",
                schema: "performance");
        }
    }
}
