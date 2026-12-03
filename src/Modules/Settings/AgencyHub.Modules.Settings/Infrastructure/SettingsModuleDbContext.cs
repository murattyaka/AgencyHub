using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Infrastructure.Tenancy;
using AgencyHub.Modules.Settings.Domain;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Settings.Infrastructure;

internal sealed class SettingsModuleDbContext : TenantAwareDbContext
{
    public const string Schema = "settings";

    public SettingsModuleDbContext(DbContextOptions<SettingsModuleDbContext> options, ITenantContext tenantContext)
        : base(options, tenantContext)
    {
    }

    public DbSet<AgencySettingValue> Values => Set<AgencySettingValue>();

    public DbSet<PlatformSettingOverride> PlatformOverrides => Set<PlatformSettingOverride>();

    public DbSet<SettingAuditEntry> Audit => Set<SettingAuditEntry>();

    public DbSet<PlatformSettingAuditEntry> PlatformAudit => Set<PlatformSettingAuditEntry>();

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<AgencySettingValue>(b =>
        {
            b.ToTable("AgencySettings");
            b.HasKey(x => x.Id);
            b.Property(x => x.Key).HasMaxLength(AgencySettingValue.KeyMaxLength).IsRequired();
            b.Property(x => x.Value).HasMaxLength(AgencySettingValue.ValueMaxLength).IsRequired();
            b.HasIndex(x => new { x.AgencyId, x.Key }).IsUnique();
        });

        modelBuilder.Entity<SettingAuditEntry>(b =>
        {
            b.ToTable("SettingAudit");
            b.HasKey(x => x.Id);
            b.Property(x => x.Key).HasMaxLength(AgencySettingValue.KeyMaxLength).IsRequired();
            b.Property(x => x.OldValue).HasMaxLength(AgencySettingValue.ValueMaxLength);
            b.Property(x => x.NewValue).HasMaxLength(AgencySettingValue.ValueMaxLength);
            b.HasIndex(x => new { x.AgencyId, x.ChangedAtUtc });
        });

        // Global table (no AgencyId): platform changes are not any agency's data.
        modelBuilder.Entity<PlatformSettingAuditEntry>(b =>
        {
            b.ToTable("PlatformSettingAudit");
            b.HasKey(x => x.Id);
            b.Property(x => x.Key).HasMaxLength(AgencySettingValue.KeyMaxLength).IsRequired();
            b.Property(x => x.OldValue).HasMaxLength(AgencySettingValue.ValueMaxLength);
            b.Property(x => x.NewValue).HasMaxLength(AgencySettingValue.ValueMaxLength);
            b.HasIndex(x => x.ChangedAtUtc);
        });

        // Global table (no AgencyId): the platform administrator's defaults and bounds.
        modelBuilder.Entity<PlatformSettingOverride>(b =>
        {
            b.ToTable("PlatformSettings");
            b.HasKey(x => x.Id);
            b.Property(x => x.Key).HasMaxLength(AgencySettingValue.KeyMaxLength).IsRequired();
            b.Property(x => x.DefaultValue).HasMaxLength(AgencySettingValue.ValueMaxLength);
            b.HasIndex(x => x.Key).IsUnique();
        });
    }
}

internal sealed class SettingsDesignTimeDbContextFactory : ModuleDesignTimeDbContextFactory<SettingsModuleDbContext>
{
    protected override string Schema => SettingsModuleDbContext.Schema;

    protected override SettingsModuleDbContext Create(DbContextOptions<SettingsModuleDbContext> options, TenantContext tenantContext) =>
        new(options, tenantContext);
}
