using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgencyHub.Modules.Seo.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InitialSeo : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "seo");

            migrationBuilder.CreateTable(
                name: "Crawls",
                schema: "seo",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WebsiteId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    StartedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CompletedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    PagesCrawled = table.Column<int>(type: "int", nullable: false),
                    SeoScore = table.Column<int>(type: "int", nullable: true),
                    ContentScore = table.Column<int>(type: "int", nullable: true),
                    CriticalIssues = table.Column<int>(type: "int", nullable: false),
                    HighIssues = table.Column<int>(type: "int", nullable: false),
                    MediumIssues = table.Column<int>(type: "int", nullable: false),
                    LowIssues = table.Column<int>(type: "int", nullable: false),
                    RobotsTxtFound = table.Column<bool>(type: "bit", nullable: false),
                    SitemapFound = table.Column<bool>(type: "bit", nullable: false),
                    SitemapUrlCount = table.Column<int>(type: "int", nullable: false),
                    FailureReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Crawls", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Issues",
                schema: "seo",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CrawlId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WebsiteId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RuleKey = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Category = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Severity = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Title = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    Recommendation = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    AffectedPages = table.Column<int>(type: "int", nullable: false),
                    SampleUrls = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Issues", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Pages",
                schema: "seo",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CrawlId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Url = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    StatusCode = table.Column<int>(type: "int", nullable: true),
                    LoadTimeMs = table.Column<int>(type: "int", nullable: false),
                    Depth = table.Column<int>(type: "int", nullable: false),
                    Title = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    MetaDescription = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    H1 = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    H1Count = table.Column<int>(type: "int", nullable: false),
                    WordCount = table.Column<int>(type: "int", nullable: false),
                    CanonicalUrl = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    IsNoIndex = table.Column<bool>(type: "bit", nullable: false),
                    ImageCount = table.Column<int>(type: "int", nullable: false),
                    ImagesWithoutAlt = table.Column<int>(type: "int", nullable: false),
                    InternalLinkCount = table.Column<int>(type: "int", nullable: false),
                    IssueCount = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Pages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Sites",
                schema: "seo",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WebsiteId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Url = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    IsEnabled = table.Column<bool>(type: "bit", nullable: false),
                    NextCrawlAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastCrawledAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastCrawlId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Sites", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Crawls_AgencyId_WebsiteId_StartedAtUtc",
                schema: "seo",
                table: "Crawls",
                columns: new[] { "AgencyId", "WebsiteId", "StartedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Crawls_Status",
                schema: "seo",
                table: "Crawls",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_Issues_AgencyId_CrawlId",
                schema: "seo",
                table: "Issues",
                columns: new[] { "AgencyId", "CrawlId" });

            migrationBuilder.CreateIndex(
                name: "IX_Pages_AgencyId_CrawlId",
                schema: "seo",
                table: "Pages",
                columns: new[] { "AgencyId", "CrawlId" });

            migrationBuilder.CreateIndex(
                name: "IX_Sites_AgencyId_WebsiteId",
                schema: "seo",
                table: "Sites",
                columns: new[] { "AgencyId", "WebsiteId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Sites_IsEnabled_NextCrawlAtUtc",
                schema: "seo",
                table: "Sites",
                columns: new[] { "IsEnabled", "NextCrawlAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Crawls",
                schema: "seo");

            migrationBuilder.DropTable(
                name: "Issues",
                schema: "seo");

            migrationBuilder.DropTable(
                name: "Pages",
                schema: "seo");

            migrationBuilder.DropTable(
                name: "Sites",
                schema: "seo");
        }
    }
}
