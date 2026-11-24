using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Infrastructure.Tenancy;
using AgencyHub.Modules.Crm.Domain;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Crm.Infrastructure;

internal sealed class CrmModuleDbContext : TenantAwareDbContext
{
    public const string Schema = "crm";

    public CrmModuleDbContext(DbContextOptions<CrmModuleDbContext> options, ITenantContext tenantContext)
        : base(options, tenantContext)
    {
    }

    public DbSet<Lead> Leads => Set<Lead>();

    public DbSet<Opportunity> Opportunities => Set<Opportunity>();

    public DbSet<Activity> Activities => Set<Activity>();

    public DbSet<Contact> Contacts => Set<Contact>();

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<Lead>(b =>
        {
            b.ToTable("Leads");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(Lead.NameMaxLength).IsRequired();
            b.Property(x => x.Company).HasMaxLength(Lead.CompanyMaxLength);
            b.Property(x => x.Email).HasMaxLength(Lead.EmailMaxLength);
            b.Property(x => x.Phone).HasMaxLength(Lead.PhoneMaxLength);
            b.Property(x => x.Notes).HasMaxLength(Lead.NotesMaxLength);
            b.Property(x => x.LostReason).HasMaxLength(Lead.ReasonMaxLength);
            b.Property(x => x.Source).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.EstimatedValue).HasPrecision(14, 2);
            b.Ignore(x => x.IsClosed);
            b.Ignore(x => x.ClientName);
            b.HasIndex(x => new { x.AgencyId, x.Status });
            b.HasIndex(x => new { x.AgencyId, x.OwnerUserId });
        });

        modelBuilder.Entity<Opportunity>(b =>
        {
            b.ToTable("Opportunities");
            b.HasKey(x => x.Id);
            b.Property(x => x.Title).HasMaxLength(Opportunity.TitleMaxLength).IsRequired();
            b.Property(x => x.Notes).HasMaxLength(Opportunity.NotesMaxLength);
            b.Property(x => x.LostReason).HasMaxLength(Lead.ReasonMaxLength);
            b.Property(x => x.Stage).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Currency).HasMaxLength(3).IsUnicode(false).IsRequired();
            b.Property(x => x.Amount).HasPrecision(14, 2);
            b.Ignore(x => x.IsClosed);
            b.Ignore(x => x.WeightedAmount);
            b.HasIndex(x => new { x.AgencyId, x.Stage });
            b.HasIndex(x => new { x.AgencyId, x.ClientId });
            b.HasIndex(x => new { x.AgencyId, x.OwnerUserId });
        });

        modelBuilder.Entity<Activity>(b =>
        {
            b.ToTable("Activities");
            b.HasKey(x => x.Id);
            b.Property(x => x.Subject).HasMaxLength(Activity.SubjectMaxLength).IsRequired();
            b.Property(x => x.Body).HasMaxLength(Activity.BodyMaxLength);
            b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            b.Ignore(x => x.IsOpen);
            b.HasIndex(x => new { x.AgencyId, x.CompletedAtUtc, x.DueAtUtc });
            b.Property(x => x.SourceKey).HasMaxLength(Activity.SourceKeyMaxLength).IsUnicode(false);
            b.HasIndex(x => new { x.AgencyId, x.SourceKey }).IsUnique().HasFilter("[SourceKey] IS NOT NULL");
            b.HasIndex(x => new { x.AgencyId, x.LeadId });
            b.HasIndex(x => new { x.AgencyId, x.OpportunityId });
            b.HasIndex(x => new { x.AgencyId, x.ClientId });
        });

        modelBuilder.Entity<Contact>(b =>
        {
            b.ToTable("Contacts");
            b.HasKey(x => x.Id);
            b.Property(x => x.FullName).HasMaxLength(Contact.NameMaxLength).IsRequired();
            b.Property(x => x.Title).HasMaxLength(Contact.TitleMaxLength);
            b.Property(x => x.Email).HasMaxLength(Lead.EmailMaxLength);
            b.Property(x => x.Phone).HasMaxLength(Lead.PhoneMaxLength);
            b.Property(x => x.Notes).HasMaxLength(Contact.NotesMaxLength);
            b.HasIndex(x => new { x.AgencyId, x.ClientId });
        });
    }
}

internal sealed class CrmDesignTimeDbContextFactory : ModuleDesignTimeDbContextFactory<CrmModuleDbContext>
{
    protected override string Schema => CrmModuleDbContext.Schema;

    protected override CrmModuleDbContext Create(DbContextOptions<CrmModuleDbContext> options, TenantContext tenantContext) =>
        new(options, tenantContext);
}
