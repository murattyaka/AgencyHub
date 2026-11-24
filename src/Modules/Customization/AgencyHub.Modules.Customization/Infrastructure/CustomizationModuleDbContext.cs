using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Infrastructure.Tenancy;
using AgencyHub.Modules.Customization.Domain;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Customization.Infrastructure;

internal sealed class CustomizationModuleDbContext : TenantAwareDbContext
{
    public const string Schema = "custom";

    public CustomizationModuleDbContext(DbContextOptions<CustomizationModuleDbContext> options, ITenantContext tenantContext)
        : base(options, tenantContext)
    {
    }

    public DbSet<CustomFieldDefinition> Fields => Set<CustomFieldDefinition>();

    public DbSet<CustomFieldValueSet> Values => Set<CustomFieldValueSet>();

    public DbSet<Form> Forms => Set<Form>();

    public DbSet<FormSubmission> Submissions => Set<FormSubmission>();

    public DbSet<SavedView> Views => Set<SavedView>();

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<CustomFieldDefinition>(b =>
        {
            b.ToTable("FieldDefinitions");
            b.HasKey(x => x.Id);
            b.Property(x => x.EntityType).HasMaxLength(CustomFieldDefinition.EntityTypeMaxLength).IsRequired();
            b.Property(x => x.Key).HasMaxLength(CustomFieldDefinition.KeyMaxLength).IsRequired();
            b.Property(x => x.Label).HasMaxLength(CustomFieldDefinition.LabelMaxLength).IsRequired();
            b.Property(x => x.Type).HasMaxLength(CustomFieldDefinition.TypeMaxLength).IsRequired();
            b.Property(x => x.OptionsJson).HasMaxLength(CustomFieldDefinition.OptionsMaxLength).IsRequired();
            b.HasIndex(x => new { x.AgencyId, x.EntityType, x.Key }).IsUnique();
        });

        modelBuilder.Entity<CustomFieldValueSet>(b =>
        {
            b.ToTable("FieldValues");
            b.HasKey(x => x.Id);
            b.Property(x => x.EntityType).HasMaxLength(CustomFieldDefinition.EntityTypeMaxLength).IsRequired();
            b.Property(x => x.ValuesJson).IsRequired();
            b.HasIndex(x => new { x.AgencyId, x.EntityType, x.EntityId }).IsUnique();
        });

        modelBuilder.Entity<Form>(b =>
        {
            b.ToTable("Forms");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(Form.NameMaxLength).IsRequired();
            b.Property(x => x.Description).HasMaxLength(Form.DescriptionMaxLength);
            b.Property(x => x.PublicToken).HasMaxLength(Form.TokenLength).IsRequired();
            b.Property(x => x.FieldsJson).IsRequired();
            b.Property(x => x.SuccessMessage).HasMaxLength(Form.SuccessMessageMaxLength);
            b.Property(x => x.LeadMappingJson).HasMaxLength(1000).IsRequired();
            b.HasIndex(x => x.PublicToken).IsUnique(); // global: the public endpoint looks forms up by token across tenants
            b.HasIndex(x => new { x.AgencyId, x.Name });
        });

        modelBuilder.Entity<FormSubmission>(b =>
        {
            b.ToTable("FormSubmissions");
            b.HasKey(x => x.Id);
            b.Property(x => x.DataJson).HasMaxLength(FormSubmission.DataMaxLength).IsRequired();
            b.Property(x => x.IpHash).HasMaxLength(FormSubmission.HashLength);
            b.HasIndex(x => new { x.AgencyId, x.FormId, x.SubmittedAtUtc });
            b.HasOne<Form>().WithMany().HasForeignKey(x => x.FormId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SavedView>(b =>
        {
            b.ToTable("SavedViews");
            b.HasKey(x => x.Id);
            b.Property(x => x.Page).HasMaxLength(SavedView.PageMaxLength).IsRequired();
            b.Property(x => x.Name).HasMaxLength(SavedView.NameMaxLength).IsRequired();
            b.Property(x => x.StateJson).HasMaxLength(SavedView.StateMaxLength).IsRequired();
            b.HasIndex(x => new { x.AgencyId, x.Page, x.OwnerUserId });
        });
    }
}

internal sealed class CustomizationDesignTimeDbContextFactory : ModuleDesignTimeDbContextFactory<CustomizationModuleDbContext>
{
    protected override string Schema => CustomizationModuleDbContext.Schema;

    protected override CustomizationModuleDbContext Create(DbContextOptions<CustomizationModuleDbContext> options, TenantContext tenantContext) =>
        new(options, tenantContext);
}
