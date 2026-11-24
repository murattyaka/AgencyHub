using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Infrastructure.Tenancy;
using AgencyHub.Modules.Monitoring.Domain;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Monitoring.Infrastructure;

internal sealed class MonitoringModuleDbContext : TenantAwareDbContext
{
    public const string Schema = "monitoring";

    public MonitoringModuleDbContext(DbContextOptions<MonitoringModuleDbContext> options, ITenantContext tenantContext)
        : base(options, tenantContext)
    {
    }

    public DbSet<MonitoredSite> Sites => Set<MonitoredSite>();

    public DbSet<CheckResult> Checks => Set<CheckResult>();

    public DbSet<Incident> Incidents => Set<Incident>();

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<MonitoredSite>(b =>
        {
            b.ToTable("MonitoredSites");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(200).IsRequired();
            b.Property(x => x.Url).HasMaxLength(500).IsRequired();
            b.Property(x => x.Host).HasMaxLength(253).IsRequired();
            b.Property(x => x.State).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.LastFailure).HasConversion<string>().HasMaxLength(30);
            b.Property(x => x.SslIssuer).HasMaxLength(200);
            b.Property(x => x.SslProtocol).HasMaxLength(20);
            b.Property(x => x.SslError).HasMaxLength(300);
            b.HasIndex(x => new { x.AgencyId, x.WebsiteId }).IsUnique();
            b.HasIndex(x => new { x.IsEnabled, x.NextCheckAtUtc }); // scheduler "due" query (platform-wide)
        });

        modelBuilder.Entity<CheckResult>(b =>
        {
            b.ToTable("CheckResults");
            b.HasKey(x => x.Id);
            b.Property(x => x.Failure).HasConversion<string>().HasMaxLength(30);
            b.HasIndex(x => new { x.AgencyId, x.MonitoredSiteId, x.CheckedAtUtc });
            b.HasIndex(x => x.CheckedAtUtc); // retention cleanup
        });

        modelBuilder.Entity<Incident>(b =>
        {
            b.ToTable("Incidents");
            b.HasKey(x => x.Id);
            b.Property(x => x.Failure).HasConversion<string>().HasMaxLength(30);
            b.Property(x => x.Cause).HasMaxLength(Incident.TextMaxLength).IsRequired();
            b.Property(x => x.Recommendation).HasMaxLength(Incident.TextMaxLength).IsRequired();
            b.HasIndex(x => new { x.AgencyId, x.WebsiteId, x.StartedAtUtc });
        });
    }
}

internal sealed class MonitoringDesignTimeDbContextFactory : ModuleDesignTimeDbContextFactory<MonitoringModuleDbContext>
{
    protected override string Schema => MonitoringModuleDbContext.Schema;

    protected override MonitoringModuleDbContext Create(DbContextOptions<MonitoringModuleDbContext> options, TenantContext tenantContext) =>
        new(options, tenantContext);
}
