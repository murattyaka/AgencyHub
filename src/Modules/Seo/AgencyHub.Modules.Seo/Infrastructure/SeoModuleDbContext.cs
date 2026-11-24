using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Infrastructure.Tenancy;
using AgencyHub.Modules.Seo.Domain;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Seo.Infrastructure;

internal sealed class SeoModuleDbContext : TenantAwareDbContext
{
    public const string Schema = "seo";

    public SeoModuleDbContext(DbContextOptions<SeoModuleDbContext> options, ITenantContext tenantContext)
        : base(options, tenantContext)
    {
    }

    public DbSet<SeoSite> Sites => Set<SeoSite>();

    public DbSet<SeoCrawl> Crawls => Set<SeoCrawl>();

    public DbSet<SeoPage> Pages => Set<SeoPage>();

    public DbSet<SeoIssue> Issues => Set<SeoIssue>();

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<SeoSite>(b =>
        {
            b.ToTable("Sites");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(200).IsRequired();
            b.Property(x => x.Url).HasMaxLength(500).IsRequired();
            b.HasIndex(x => new { x.AgencyId, x.WebsiteId }).IsUnique();
            b.HasIndex(x => new { x.IsEnabled, x.NextCrawlAtUtc }); // scheduler "due" query (platform-wide)
        });

        modelBuilder.Entity<SeoCrawl>(b =>
        {
            b.ToTable("Crawls");
            b.HasKey(x => x.Id);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.FailureReason).HasMaxLength(SeoCrawl.ReasonMaxLength);
            b.HasIndex(x => new { x.AgencyId, x.WebsiteId, x.StartedAtUtc });
            b.HasIndex(x => x.Status); // stale "Running" recovery at startup
        });

        modelBuilder.Entity<SeoPage>(b =>
        {
            b.ToTable("Pages");
            b.HasKey(x => x.Id);
            b.Property(x => x.Url).HasMaxLength(SeoPage.UrlMaxLength).IsRequired();
            b.Property(x => x.Title).HasMaxLength(SeoPage.TextMaxLength);
            b.Property(x => x.MetaDescription).HasMaxLength(SeoPage.TextMaxLength);
            b.Property(x => x.H1).HasMaxLength(SeoPage.TextMaxLength);
            b.Property(x => x.CanonicalUrl).HasMaxLength(SeoPage.UrlMaxLength);
            b.HasIndex(x => new { x.AgencyId, x.CrawlId });
        });

        modelBuilder.Entity<SeoIssue>(b =>
        {
            b.ToTable("Issues");
            b.HasKey(x => x.Id);
            b.Property(x => x.RuleKey).HasMaxLength(100).IsRequired();
            b.Property(x => x.Category).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Severity).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Title).HasMaxLength(300).IsRequired();
            b.Property(x => x.Recommendation).HasMaxLength(1000).IsRequired();
            b.Property(x => x.SampleUrls).HasMaxLength(SeoIssue.SampleMaxLength).IsRequired();
            b.HasIndex(x => new { x.AgencyId, x.CrawlId });
        });
    }
}

internal sealed class SeoDesignTimeDbContextFactory : ModuleDesignTimeDbContextFactory<SeoModuleDbContext>
{
    protected override string Schema => SeoModuleDbContext.Schema;

    protected override SeoModuleDbContext Create(DbContextOptions<SeoModuleDbContext> options, TenantContext tenantContext) =>
        new(options, tenantContext);
}
