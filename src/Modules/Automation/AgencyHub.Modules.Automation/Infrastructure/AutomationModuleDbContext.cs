using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Infrastructure.Tenancy;
using AgencyHub.Modules.Automation.Domain;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Automation.Infrastructure;

internal sealed class AutomationModuleDbContext : TenantAwareDbContext
{
    public const string Schema = "automation";

    public AutomationModuleDbContext(DbContextOptions<AutomationModuleDbContext> options, ITenantContext tenantContext)
        : base(options, tenantContext)
    {
    }

    public DbSet<Workflow> Workflows => Set<Workflow>();

    public DbSet<WorkflowVersion> Versions => Set<WorkflowVersion>();

    public DbSet<InboxEvent> Events => Set<InboxEvent>();

    public DbSet<WorkflowRun> Runs => Set<WorkflowRun>();

    public DbSet<ApprovalRequest> Approvals => Set<ApprovalRequest>();

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<Workflow>(b =>
        {
            b.ToTable("Workflows");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(Workflow.NameMaxLength).IsRequired();
            b.Property(x => x.Description).HasMaxLength(Workflow.DescriptionMaxLength);
            b.Property(x => x.DraftJson).IsRequired();
            b.Property(x => x.TriggerKind).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.EventType).HasMaxLength(Workflow.EventTypeMaxLength);
            b.Property(x => x.LastRunStatus).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.ScheduleZoneId).HasMaxLength(50);
            b.Property(x => x.TriggerTokenProtected).HasMaxLength(1000);
            b.Property(x => x.SigningSecretProtected).HasMaxLength(1000);
            b.HasIndex(x => new { x.AgencyId, x.IsEnabled, x.EventType });
            b.HasIndex(x => new { x.IsEnabled, x.TriggerKind, x.NextRunAtUtc });
        });

        modelBuilder.Entity<WorkflowVersion>(b =>
        {
            b.ToTable("WorkflowVersions");
            b.HasKey(x => x.Id);
            b.Property(x => x.DefinitionJson).IsRequired();
            b.HasIndex(x => new { x.AgencyId, x.WorkflowId, x.Version }).IsUnique();
            b.HasOne<Workflow>().WithMany().HasForeignKey(x => x.WorkflowId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<InboxEvent>(b =>
        {
            b.ToTable("Events");
            b.HasKey(x => x.Id);
            b.Property(x => x.Type).HasMaxLength(Workflow.EventTypeMaxLength).IsRequired();
            b.Property(x => x.SourceKey).HasMaxLength(InboxEvent.SourceKeyMaxLength).IsRequired();
            b.Property(x => x.DataJson).HasMaxLength(InboxEvent.DataMaxLength).IsRequired();
            b.Property(x => x.LastError).HasMaxLength(InboxEvent.ErrorMaxLength);
            b.HasIndex(x => new { x.AgencyId, x.Type, x.SourceKey }).IsUnique();
            b.HasIndex(x => new { x.ProcessedAtUtc, x.OccurredAtUtc });
        });

        modelBuilder.Entity<WorkflowRun>(b =>
        {
            b.ToTable("Runs");
            b.HasKey(x => x.Id);
            b.Property(x => x.Trigger).HasMaxLength(WorkflowRun.TriggerMaxLength).IsRequired();
            b.Property(x => x.DataJson).HasMaxLength(InboxEvent.DataMaxLength).IsRequired();
            b.Property(x => x.StepsJson).IsRequired();
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Message).HasMaxLength(WorkflowRun.MessageMaxLength);
            b.HasIndex(x => new { x.AgencyId, x.WorkflowId, x.EventId }).IsUnique();
            b.HasIndex(x => new { x.AgencyId, x.WorkflowId, x.StartedAtUtc });
            b.HasIndex(x => new { x.Status, x.StartedAtUtc });
            b.HasIndex(x => new { x.Status, x.ResumeAtUtc });
            b.HasOne<Workflow>().WithMany().HasForeignKey(x => x.WorkflowId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ApprovalRequest>(b =>
        {
            b.ToTable("Approvals");
            b.HasKey(x => x.Id);
            b.Property(x => x.WorkflowName).HasMaxLength(ApprovalRequest.NameMaxLength).IsRequired();
            b.Property(x => x.Title).HasMaxLength(ApprovalRequest.TitleMaxLength).IsRequired();
            b.Property(x => x.Message).HasMaxLength(ApprovalRequest.MessageMaxLength);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.DecidedByName).HasMaxLength(ApprovalRequest.NameMaxLength);
            b.Property(x => x.Comment).HasMaxLength(ApprovalRequest.CommentMaxLength);
            b.Property(x => x.Version).IsRowVersion();
            b.HasIndex(x => new { x.AgencyId, x.RunId, x.Step }).IsUnique();
            b.HasIndex(x => new { x.AgencyId, x.Status, x.RequestedAtUtc });

            // Only the run cascades (the run already cascades from the workflow; a second path is not allowed).
            b.HasOne<WorkflowRun>().WithMany().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

internal sealed class AutomationDesignTimeDbContextFactory : ModuleDesignTimeDbContextFactory<AutomationModuleDbContext>
{
    protected override string Schema => AutomationModuleDbContext.Schema;

    protected override AutomationModuleDbContext Create(DbContextOptions<AutomationModuleDbContext> options, TenantContext tenantContext) =>
        new(options, tenantContext);
}
