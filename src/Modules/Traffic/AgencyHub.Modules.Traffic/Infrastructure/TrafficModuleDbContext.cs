using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Infrastructure.Tenancy;
using AgencyHub.Modules.Traffic.Domain;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Traffic.Infrastructure;

internal sealed class TrafficModuleDbContext : TenantAwareDbContext
{
    public const string Schema = "traffic";

    public TrafficModuleDbContext(DbContextOptions<TrafficModuleDbContext> options, ITenantContext tenantContext)
        : base(options, tenantContext)
    {
    }

    public DbSet<GoogleConnection> Connections => Set<GoogleConnection>();

    public DbSet<TrafficSource> Sources => Set<TrafficSource>();

    public DbSet<TrafficSnapshot> Snapshots => Set<TrafficSnapshot>();

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<GoogleConnection>(b =>
        {
            b.ToTable("GoogleConnections");
            b.HasKey(x => x.Id);
            b.Property(x => x.RefreshTokenProtected).HasMaxLength(GoogleConnection.ProtectedMaxLength).IsUnicode(false).IsRequired();
            b.Property(x => x.Scopes).HasMaxLength(1000).IsRequired();
            b.Property(x => x.LastError).HasMaxLength(300);
            b.HasIndex(x => x.AgencyId).IsUnique();
        });
        modelBuilder.Entity<TrafficSource>(b =>
        {
            b.ToTable("Sources");
            b.HasKey(x => x.Id);
            b.Property(x => x.Ga4PropertyId).HasMaxLength(50);
            b.Property(x => x.SearchConsoleSite).HasMaxLength(300);
            b.Property(x => x.ClarityProjectId).HasMaxLength(50);
            b.Property(x => x.ClarityTokenProtected).HasMaxLength(GoogleConnection.ProtectedMaxLength).IsUnicode(false);
            b.HasIndex(x => new { x.AgencyId, x.WebsiteId }).IsUnique();
        });
        modelBuilder.Entity<TrafficSnapshot>(b =>
        {
            b.ToTable("Snapshots");
            b.HasKey(x => x.Id);
            b.Property(x => x.Errors).HasMaxLength(1000);
            b.HasIndex(x => new { x.AgencyId, x.WebsiteId, x.CapturedAtUtc });
        });
    }
}

internal sealed class TrafficDesignTimeDbContextFactory : ModuleDesignTimeDbContextFactory<TrafficModuleDbContext>
{
    protected override string Schema => TrafficModuleDbContext.Schema;

    protected override TrafficModuleDbContext Create(DbContextOptions<TrafficModuleDbContext> options, TenantContext tenantContext) =>
        new(options, tenantContext);
}
