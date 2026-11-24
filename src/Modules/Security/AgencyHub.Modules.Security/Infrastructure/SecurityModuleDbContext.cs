using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Infrastructure.Tenancy;
using AgencyHub.Modules.Security.Domain;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Security.Infrastructure;

internal sealed class SecurityModuleDbContext : TenantAwareDbContext
{
    public const string Schema = "security";

    public SecurityModuleDbContext(DbContextOptions<SecurityModuleDbContext> options, ITenantContext tenantContext)
        : base(options, tenantContext)
    {
    }

    public DbSet<SecuritySite> Sites => Set<SecuritySite>();

    public DbSet<SecurityScan> Scans => Set<SecurityScan>();

    public DbSet<SiteSnapshot> Snapshots => Set<SiteSnapshot>();

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<SecuritySite>(b =>
        {
            b.ToTable("Sites");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(200).IsRequired();
            b.Property(x => x.Url).HasMaxLength(2048).IsRequired();
            b.Property(x => x.Host).HasMaxLength(SecuritySite.HostMaxLength).IsRequired();
            b.Property(x => x.VerificationToken).HasMaxLength(SecuritySite.TokenLength).IsFixedLength().IsUnicode(false);
            b.Property(x => x.VerificationStatus).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.VerificationMethod).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.VerificationError).HasMaxLength(SecuritySite.ErrorMaxLength);
            b.Property(x => x.ApprovedScriptHosts).HasMaxLength(SecuritySite.HostsMaxLength);
            b.HasIndex(x => new { x.AgencyId, x.WebsiteId }).IsUnique();
        });

        modelBuilder.Entity<SecurityScan>(b =>
        {
            b.ToTable("Scans");
            b.HasKey(x => x.Id);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Cms).HasMaxLength(SecurityScan.TextMaxLength);
            b.Property(x => x.CmsVersion).HasMaxLength(SecurityScan.TextMaxLength);
            b.Property(x => x.ServerHeader).HasMaxLength(SecurityScan.TextMaxLength);
            b.Property(x => x.PoweredBy).HasMaxLength(SecurityScan.TextMaxLength);
            b.Property(x => x.FailureReason).HasMaxLength(SecurityScan.TextMaxLength);
            b.HasIndex(x => new { x.AgencyId, x.WebsiteId, x.StartedAtUtc });
        });

        modelBuilder.Entity<SiteSnapshot>(b =>
        {
            b.ToTable("Snapshots");
            b.HasKey(x => x.Id);
            b.Property(x => x.Title).HasMaxLength(SiteSnapshot.TitleMaxLength);
            b.Property(x => x.ContentHash).HasMaxLength(64).IsFixedLength().IsUnicode(false);
            b.Property(x => x.ScriptHosts).HasMaxLength(SecuritySite.HostsMaxLength).IsRequired();
            b.Property(x => x.ChangeSummary).HasMaxLength(SiteSnapshot.SummaryMaxLength);
            b.HasIndex(x => new { x.AgencyId, x.WebsiteId, x.CapturedAtUtc });
        });
    }
}

internal sealed class SecurityDesignTimeDbContextFactory : ModuleDesignTimeDbContextFactory<SecurityModuleDbContext>
{
    protected override string Schema => SecurityModuleDbContext.Schema;

    protected override SecurityModuleDbContext Create(DbContextOptions<SecurityModuleDbContext> options, TenantContext tenantContext) =>
        new(options, tenantContext);
}
