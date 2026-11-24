using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Infrastructure.Tenancy;
using AgencyHub.Modules.Actions.Domain;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Actions.Infrastructure;

internal sealed class ActionsModuleDbContext : TenantAwareDbContext
{
    public const string Schema = "actions";

    public ActionsModuleDbContext(DbContextOptions<ActionsModuleDbContext> options, ITenantContext tenantContext)
        : base(options, tenantContext)
    {
    }

    public DbSet<ActionItem> Actions => Set<ActionItem>();

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<ActionItem>(b =>
        {
            b.ToTable("ActionItems");
            b.HasKey(x => x.Id);
            b.Property(x => x.Source).HasMaxLength(ActionItem.SourceMaxLength).IsRequired();
            b.Property(x => x.RuleKey).HasMaxLength(ActionItem.RuleKeyMaxLength).IsRequired();
            b.Property(x => x.Title).HasMaxLength(ActionItem.TitleMaxLength).IsRequired();
            b.Property(x => x.Evidence).HasMaxLength(ActionItem.TextMaxLength).IsRequired();
            b.Property(x => x.Recommendation).HasMaxLength(ActionItem.TextMaxLength).IsRequired();
            b.Property(x => x.EstimatedEffort).HasMaxLength(ActionItem.EffortMaxLength);
            b.Property(x => x.Severity).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.HasIndex(x => new { x.AgencyId, x.Status, x.Severity });
            b.HasIndex(x => new { x.AgencyId, x.WebsiteId, x.Source });
        });
    }
}

internal sealed class ActionsDesignTimeDbContextFactory : ModuleDesignTimeDbContextFactory<ActionsModuleDbContext>
{
    protected override string Schema => ActionsModuleDbContext.Schema;

    protected override ActionsModuleDbContext Create(DbContextOptions<ActionsModuleDbContext> options, TenantContext tenantContext) =>
        new(options, tenantContext);
}
