using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Infrastructure.Tenancy;
using AgencyHub.Modules.Insights.Domain;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Insights.Infrastructure;

internal sealed class InsightsModuleDbContext : TenantAwareDbContext
{
    public const string Schema = "insights";

    public InsightsModuleDbContext(DbContextOptions<InsightsModuleDbContext> options, ITenantContext tenantContext)
        : base(options, tenantContext)
    {
    }

    public DbSet<InsightSettings> Settings => Set<InsightSettings>();

    public DbSet<AdvisorRun> Runs => Set<AdvisorRun>();

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<InsightSettings>(b =>
        {
            b.ToTable("Settings");
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.AgencyId).IsUnique();
        });
        modelBuilder.Entity<AdvisorRun>(b =>
        {
            b.ToTable("AdvisorRuns");
            b.HasKey(x => x.Id);
            b.Property(x => x.Source).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Model).HasMaxLength(100);
            b.Property(x => x.Summary).HasMaxLength(AdvisorRun.SummaryMaxLength).IsRequired();
            b.Property(x => x.ItemsJson).IsRequired();
            b.Property(x => x.Note).HasMaxLength(500);
            b.HasIndex(x => new { x.AgencyId, x.CreatedAtUtc });
        });
    }
}

internal sealed class InsightsDesignTimeDbContextFactory : ModuleDesignTimeDbContextFactory<InsightsModuleDbContext>
{
    protected override string Schema => InsightsModuleDbContext.Schema;

    protected override InsightsModuleDbContext Create(DbContextOptions<InsightsModuleDbContext> options, TenantContext tenantContext) =>
        new(options, tenantContext);
}
