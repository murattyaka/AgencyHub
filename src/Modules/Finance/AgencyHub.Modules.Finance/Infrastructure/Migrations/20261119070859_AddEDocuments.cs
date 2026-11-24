using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgencyHub.Modules.Finance.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddEDocuments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "EDocuments",
                schema: "finance",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InvoiceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Ettn = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Type = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    ProfileId = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: true),
                    ReceiverAlias = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    OfficialNumber = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: true),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ProviderReference = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    NextAttemptAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastError = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Xml = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    SubmittedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CompletedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CancelRequestedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EDocuments", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EInvoiceSettings",
                schema: "finance",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Provider = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    IsEnabled = table.Column<bool>(type: "bit", nullable: false),
                    Username = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ProtectedSecret = table.Column<string>(type: "varchar(4000)", unicode: false, maxLength: 4000, nullable: true),
                    SenderAlias = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    SellerLegalName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    SellerTaxNumber = table.Column<string>(type: "varchar(11)", unicode: false, maxLength: 11, nullable: true),
                    SellerTaxOffice = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    SellerAddress = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    SellerDistrict = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    SellerCity = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    SellerEmail = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    SellerPhone = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    EInvoicePrefix = table.Column<string>(type: "varchar(3)", unicode: false, maxLength: 3, nullable: false),
                    EArchivePrefix = table.Column<string>(type: "varchar(3)", unicode: false, maxLength: 3, nullable: false),
                    DefaultProfile = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    AutoSendOnIssue = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EInvoiceSettings", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EDocuments_AgencyId_Ettn",
                schema: "finance",
                table: "EDocuments",
                columns: new[] { "AgencyId", "Ettn" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EDocuments_AgencyId_InvoiceId",
                schema: "finance",
                table: "EDocuments",
                columns: new[] { "AgencyId", "InvoiceId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EDocuments_AgencyId_OfficialNumber",
                schema: "finance",
                table: "EDocuments",
                columns: new[] { "AgencyId", "OfficialNumber" },
                unique: true,
                filter: "[OfficialNumber] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_EDocuments_NextAttemptAtUtc",
                schema: "finance",
                table: "EDocuments",
                column: "NextAttemptAtUtc",
                filter: "[NextAttemptAtUtc] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_EInvoiceSettings_AgencyId",
                schema: "finance",
                table: "EInvoiceSettings",
                column: "AgencyId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EDocuments",
                schema: "finance");

            migrationBuilder.DropTable(
                name: "EInvoiceSettings",
                schema: "finance");
        }
    }
}
