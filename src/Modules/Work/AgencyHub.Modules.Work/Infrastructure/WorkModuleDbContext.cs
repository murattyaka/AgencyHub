using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Infrastructure.Tenancy;
using AgencyHub.Modules.Work.Domain;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Work.Infrastructure;

internal sealed class WorkModuleDbContext : TenantAwareDbContext
{
    public const string Schema = "work";

    public WorkModuleDbContext(DbContextOptions<WorkModuleDbContext> options, ITenantContext tenantContext)
        : base(options, tenantContext)
    {
    }

    public DbSet<WorkItem> Items => Set<WorkItem>();

    public DbSet<WorkItemEvent> Events => Set<WorkItemEvent>();

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<WorkItem>(b =>
        {
            b.ToTable("WorkItems");
            b.HasKey(x => x.Id);
            b.Property(x => x.Title).HasMaxLength(WorkItem.TitleMaxLength).IsRequired();
            b.Property(x => x.Description).HasMaxLength(WorkItem.DescriptionMaxLength);
            b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Priority).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.EstimatedHours).HasPrecision(7, 2);
            b.Property(x => x.SpentHours).HasPrecision(9, 2);
            b.Property(x => x.Cost).HasPrecision(14, 2);
            b.HasIndex(x => new { x.AgencyId, x.Status });
            b.HasIndex(x => new { x.AgencyId, x.AssigneeUserId });
            b.HasIndex(x => new { x.AgencyId, x.WebsiteId });
            b.HasIndex(x => new { x.AgencyId, x.ProjectId });
            b.HasIndex(x => new { x.AgencyId, x.SourceActionId });
        });

        modelBuilder.Entity<WorkItemEvent>(b =>
        {
            b.ToTable("WorkItemEvents");
            b.HasKey(x => x.Id);
            b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.OldValue).HasMaxLength(WorkItemEvent.ValueMaxLength);
            b.Property(x => x.NewValue).HasMaxLength(WorkItemEvent.ValueMaxLength);
            b.Property(x => x.Comment).HasMaxLength(WorkItemEvent.CommentMaxLength);
            b.Property(x => x.Hours).HasPrecision(7, 2);
            b.HasIndex(x => new { x.AgencyId, x.WorkItemId, x.AtUtc });
            b.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

internal sealed class WorkDesignTimeDbContextFactory : ModuleDesignTimeDbContextFactory<WorkModuleDbContext>
{
    protected override string Schema => WorkModuleDbContext.Schema;

    protected override WorkModuleDbContext Create(DbContextOptions<WorkModuleDbContext> options, TenantContext tenantContext) =>
        new(options, tenantContext);
}
