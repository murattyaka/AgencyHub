using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Infrastructure.Tenancy;
using AgencyHub.Modules.Integrations.Domain;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Integrations.Infrastructure;

internal sealed class IntegrationsModuleDbContext : TenantAwareDbContext
{
    public const string Schema = "integrations";

    public IntegrationsModuleDbContext(DbContextOptions<IntegrationsModuleDbContext> options, ITenantContext tenantContext)
        : base(options, tenantContext)
    {
    }

    public DbSet<NotificationChannel> Channels => Set<NotificationChannel>();

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<NotificationChannel>(b =>
        {
            b.ToTable("NotificationChannels");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(NotificationChannel.NameMaxLength).IsRequired();
            b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.SettingsProtected).HasMaxLength(NotificationChannel.ProtectedMaxLength).IsUnicode(false).IsRequired();
            b.Property(x => x.Target).HasMaxLength(NotificationChannel.TargetMaxLength).IsRequired();
            b.Property(x => x.LastError).HasMaxLength(NotificationChannel.ErrorMaxLength);
            b.HasIndex(x => x.AgencyId);
        });
    }
}

internal sealed class IntegrationsDesignTimeDbContextFactory : ModuleDesignTimeDbContextFactory<IntegrationsModuleDbContext>
{
    protected override string Schema => IntegrationsModuleDbContext.Schema;

    protected override IntegrationsModuleDbContext Create(DbContextOptions<IntegrationsModuleDbContext> options, TenantContext tenantContext) =>
        new(options, tenantContext);
}
