using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgencyHub.Modules.Traffic.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InitialTraffic : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "traffic");

            migrationBuilder.CreateTable(
                name: "GoogleConnections",
                schema: "traffic",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RefreshTokenProtected = table.Column<string>(type: "varchar(4000)", unicode: false, maxLength: 4000, nullable: false),
                    Scopes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    ConnectedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ConnectedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastError = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GoogleConnections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Snapshots",
                schema: "traffic",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WebsiteId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CapturedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Ga4Json = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    SearchConsoleJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ClarityJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Errors = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Snapshots", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Sources",
                schema: "traffic",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WebsiteId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Ga4PropertyId = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    SearchConsoleSite = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    ClarityProjectId = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    ClarityTokenProtected = table.Column<string>(type: "varchar(4000)", unicode: false, maxLength: 4000, nullable: true),
                    LastCollectedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Sources", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_GoogleConnections_AgencyId",
                schema: "traffic",
                table: "GoogleConnections",
                column: "AgencyId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Snapshots_AgencyId_WebsiteId_CapturedAtUtc",
                schema: "traffic",
                table: "Snapshots",
                columns: new[] { "AgencyId", "WebsiteId", "CapturedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Sources_AgencyId_WebsiteId",
                schema: "traffic",
                table: "Sources",
                columns: new[] { "AgencyId", "WebsiteId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GoogleConnections",
                schema: "traffic");

            migrationBuilder.DropTable(
                name: "Snapshots",
                schema: "traffic");

            migrationBuilder.DropTable(
                name: "Sources",
                schema: "traffic");
        }
    }
}
