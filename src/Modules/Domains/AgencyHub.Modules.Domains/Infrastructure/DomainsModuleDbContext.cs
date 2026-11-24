using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Infrastructure.Tenancy;
using AgencyHub.Modules.Domains.Domain;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Domains.Infrastructure;

internal sealed class DomainsModuleDbContext : TenantAwareDbContext
{
    public const string Schema = "domains";

    public DomainsModuleDbContext(DbContextOptions<DomainsModuleDbContext> options, ITenantContext tenantContext)
        : base(options, tenantContext)
    {
    }

    public DbSet<DomainProfile> Profiles => Set<DomainProfile>();

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<DomainProfile>(b =>
        {
            b.ToTable("Profiles");
            b.HasKey(x => x.Id);
            b.Property(x => x.Host).HasMaxLength(DomainProfile.DomainMaxLength).IsRequired();
            b.Property(x => x.Domain).HasMaxLength(DomainProfile.DomainMaxLength).IsRequired();
            b.Property(x => x.RdapStatus).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Registrar).HasMaxLength(200);
            b.Property(x => x.NameServers).HasMaxLength(DomainProfile.TextMaxLength);
            b.Property(x => x.PreviousNameServers).HasMaxLength(DomainProfile.TextMaxLength);
            b.Property(x => x.SpfRecord).HasMaxLength(DomainProfile.TextMaxLength);
            b.Property(x => x.DmarcRecord).HasMaxLength(DomainProfile.TextMaxLength);
            b.Property(x => x.MxHosts).HasMaxLength(DomainProfile.TextMaxLength);
            b.Property(x => x.LastError).HasMaxLength(500);
            b.HasIndex(x => new { x.AgencyId, x.WebsiteId }).IsUnique();
            b.HasIndex(x => new { x.IsEnabled, x.NextCheckAtUtc });
        });
    }
}

internal sealed class DomainsDesignTimeDbContextFactory : ModuleDesignTimeDbContextFactory<DomainsModuleDbContext>
{
    protected override string Schema => DomainsModuleDbContext.Schema;

    protected override DomainsModuleDbContext Create(DbContextOptions<DomainsModuleDbContext> options, TenantContext tenantContext) =>
        new(options, tenantContext);
}
