using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgencyHub.Modules.Crm.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddActivitySourceKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SourceKey",
                schema: "crm",
                table: "Activities",
                type: "varchar(100)",
                unicode: false,
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Activities_AgencyId_SourceKey",
                schema: "crm",
                table: "Activities",
                columns: new[] { "AgencyId", "SourceKey" },
                unique: true,
                filter: "[SourceKey] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Activities_AgencyId_SourceKey",
                schema: "crm",
                table: "Activities");

            migrationBuilder.DropColumn(
                name: "SourceKey",
                schema: "crm",
                table: "Activities");
        }
    }
}
