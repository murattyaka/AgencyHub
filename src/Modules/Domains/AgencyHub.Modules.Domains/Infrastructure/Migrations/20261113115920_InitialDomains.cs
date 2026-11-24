using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgencyHub.Modules.Domains.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InitialDomains : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "domains");

            migrationBuilder.CreateTable(
                name: "Profiles",
                schema: "domains",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WebsiteId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Host = table.Column<string>(type: "nvarchar(253)", maxLength: 253, nullable: false),
                    Domain = table.Column<string>(type: "nvarchar(253)", maxLength: 253, nullable: false),
                    IsEnabled = table.Column<bool>(type: "bit", nullable: false),
                    RdapStatus = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ExpiresAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RegisteredAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Registrar = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    NameServers = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    PreviousNameServers = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    NameServersChangedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    SpfRecord = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    DmarcRecord = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    MxHosts = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    LastCheckedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    NextCheckAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastError = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Profiles", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Profiles_AgencyId_WebsiteId",
                schema: "domains",
                table: "Profiles",
                columns: new[] { "AgencyId", "WebsiteId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Profiles_IsEnabled_NextCheckAtUtc",
                schema: "domains",
                table: "Profiles",
                columns: new[] { "IsEnabled", "NextCheckAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Profiles",
                schema: "domains");
        }
    }
}
