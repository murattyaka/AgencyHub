using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgencyHub.Modules.Finance.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSubscriptionsAndReminders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ClientRemindersEnabled",
                schema: "finance",
                table: "Settings",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "TeamDigestEnabled",
                schema: "finance",
                table: "Settings",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "PeriodEnd",
                schema: "finance",
                table: "Invoices",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "PeriodStart",
                schema: "finance",
                table: "Invoices",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SubscriptionId",
                schema: "finance",
                table: "Invoices",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RemindersDisabled",
                schema: "finance",
                table: "ClientBillings",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "AutomationStates",
                schema: "finance",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LastRunDate = table.Column<DateOnly>(type: "date", nullable: true),
                    LastRunAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastSummary = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AutomationStates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceReminders",
                schema: "finance",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InvoiceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Stage = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Recipient = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    SentAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceReminders", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Subscriptions",
                schema: "finance",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ClientId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    QuoteId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Period = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Currency = table.Column<string>(type: "varchar(3)", unicode: false, maxLength: 3, nullable: false),
                    StartDate = table.Column<DateOnly>(type: "date", nullable: false),
                    EndDate = table.Column<DateOnly>(type: "date", nullable: true),
                    DiscountPercent = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: false),
                    AutoIssue = table.Column<bool>(type: "bit", nullable: false),
                    Notes = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    NextInvoiceDate = table.Column<DateOnly>(type: "date", nullable: true),
                    LastInvoicedPeriodStart = table.Column<DateOnly>(type: "date", nullable: true),
                    LastError = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RenewalTaskCreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Subscriptions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SubscriptionLines",
                schema: "finance",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SubscriptionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Description = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    Quantity = table.Column<decimal>(type: "decimal(15,3)", precision: 15, scale: 3, nullable: false),
                    Unit = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    UnitPrice = table.Column<decimal>(type: "decimal(14,2)", precision: 14, scale: 2, nullable: false),
                    DiscountPercent = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: false),
                    VatRate = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SubscriptionLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SubscriptionLines_Subscriptions_SubscriptionId",
                        column: x => x.SubscriptionId,
                        principalSchema: "finance",
                        principalTable: "Subscriptions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_AgencyId_SubscriptionId_PeriodStart",
                schema: "finance",
                table: "Invoices",
                columns: new[] { "AgencyId", "SubscriptionId", "PeriodStart" },
                unique: true,
                filter: "[SubscriptionId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AutomationStates_AgencyId",
                schema: "finance",
                table: "AutomationStates",
                column: "AgencyId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceReminders_AgencyId_InvoiceId_Stage",
                schema: "finance",
                table: "InvoiceReminders",
                columns: new[] { "AgencyId", "InvoiceId", "Stage" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SubscriptionLines_AgencyId_SubscriptionId_SortOrder",
                schema: "finance",
                table: "SubscriptionLines",
                columns: new[] { "AgencyId", "SubscriptionId", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_SubscriptionLines_SubscriptionId",
                schema: "finance",
                table: "SubscriptionLines",
                column: "SubscriptionId");

            migrationBuilder.CreateIndex(
                name: "IX_Subscriptions_AgencyId_ClientId",
                schema: "finance",
                table: "Subscriptions",
                columns: new[] { "AgencyId", "ClientId" });

            migrationBuilder.CreateIndex(
                name: "IX_Subscriptions_AgencyId_Status_NextInvoiceDate",
                schema: "finance",
                table: "Subscriptions",
                columns: new[] { "AgencyId", "Status", "NextInvoiceDate" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AutomationStates",
                schema: "finance");

            migrationBuilder.DropTable(
                name: "InvoiceReminders",
                schema: "finance");

            migrationBuilder.DropTable(
                name: "SubscriptionLines",
                schema: "finance");

            migrationBuilder.DropTable(
                name: "Subscriptions",
                schema: "finance");

            migrationBuilder.DropIndex(
                name: "IX_Invoices_AgencyId_SubscriptionId_PeriodStart",
                schema: "finance",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "ClientRemindersEnabled",
                schema: "finance",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "TeamDigestEnabled",
                schema: "finance",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "PeriodEnd",
                schema: "finance",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "PeriodStart",
                schema: "finance",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "SubscriptionId",
                schema: "finance",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "RemindersDisabled",
                schema: "finance",
                table: "ClientBillings");
        }
    }
}
