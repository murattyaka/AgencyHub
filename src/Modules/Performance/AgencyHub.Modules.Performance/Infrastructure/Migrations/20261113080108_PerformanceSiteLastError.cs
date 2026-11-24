using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgencyHub.Modules.Performance.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PerformanceSiteLastError : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LastError",
                schema: "performance",
                table: "Sites",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastErrorAtUtc",
                schema: "performance",
                table: "Sites",
                type: "datetimeoffset",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LastError",
                schema: "performance",
                table: "Sites");

            migrationBuilder.DropColumn(
                name: "LastErrorAtUtc",
                schema: "performance",
                table: "Sites");
        }
    }
}
