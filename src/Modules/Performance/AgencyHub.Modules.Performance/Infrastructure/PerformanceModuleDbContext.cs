using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Infrastructure.Tenancy;
using AgencyHub.Modules.Performance.Domain;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Performance.Infrastructure;

internal sealed class PerformanceModuleDbContext : TenantAwareDbContext
{
    public const string Schema = "performance";

    public PerformanceModuleDbContext(DbContextOptions<PerformanceModuleDbContext> options, ITenantContext tenantContext)
        : base(options, tenantContext)
    {
    }

    public DbSet<PerformanceSite> Sites => Set<PerformanceSite>();

    public DbSet<PerformanceRun> Runs => Set<PerformanceRun>();

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<PerformanceSite>(b =>
        {
            b.ToTable("Sites");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(200).IsRequired();
            b.Property(x => x.Url).HasMaxLength(500).IsRequired();
            b.Property(x => x.LastError).HasMaxLength(PerformanceRun.ReasonMaxLength);
            b.HasIndex(x => new { x.AgencyId, x.WebsiteId }).IsUnique();
            b.HasIndex(x => new { x.IsEnabled, x.NextRunAtUtc }); // scheduler "due" query (platform-wide)
        });

        modelBuilder.Entity<PerformanceRun>(b =>
        {
            b.ToTable("Runs");
            b.HasKey(x => x.Id);
            b.Property(x => x.Strategy).HasConversion<string>().HasMaxLength(10);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
            b.Property(x => x.FieldCategory).HasMaxLength(20);
            b.Property(x => x.OpportunitiesJson).HasMaxLength(4000);
            b.Property(x => x.FailureReason).HasMaxLength(PerformanceRun.ReasonMaxLength);
            b.HasIndex(x => new { x.AgencyId, x.WebsiteId, x.Strategy, x.RunAtUtc });
        });
    }
}

internal sealed class PerformanceDesignTimeDbContextFactory : ModuleDesignTimeDbContextFactory<PerformanceModuleDbContext>
{
    protected override string Schema => PerformanceModuleDbContext.Schema;

    protected override PerformanceModuleDbContext Create(DbContextOptions<PerformanceModuleDbContext> options, TenantContext tenantContext) =>
        new(options, tenantContext);
}
