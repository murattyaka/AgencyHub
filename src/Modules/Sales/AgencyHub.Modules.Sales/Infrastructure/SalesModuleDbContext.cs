using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Infrastructure.Tenancy;
using AgencyHub.Modules.Sales.Domain;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Sales.Infrastructure;

internal sealed class SalesModuleDbContext : TenantAwareDbContext
{
    public const string Schema = "sales";

    public SalesModuleDbContext(DbContextOptions<SalesModuleDbContext> options, ITenantContext tenantContext)
        : base(options, tenantContext)
    {
    }

    public DbSet<Product> Products => Set<Product>();

    public DbSet<Quote> Quotes => Set<Quote>();

    public DbSet<QuoteLine> QuoteLines => Set<QuoteLine>();

    public DbSet<QuoteCounter> Counters => Set<QuoteCounter>();

    public DbSet<SalesSettings> Settings => Set<SalesSettings>();

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<Product>(b =>
        {
            b.ToTable("Products");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(Product.NameMaxLength).IsRequired();
            b.Property(x => x.Code).HasMaxLength(Product.CodeMaxLength);
            b.Property(x => x.Description).HasMaxLength(Product.DescriptionMaxLength);
            b.Property(x => x.Unit).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Recurrence).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.UnitPrice).HasPrecision(14, 2);
            b.Property(x => x.Currency).HasMaxLength(3).IsUnicode(false).IsRequired();
            b.HasIndex(x => new { x.AgencyId, x.Code }).IsUnique().HasFilter("[Code] IS NOT NULL");
            b.HasIndex(x => new { x.AgencyId, x.IsActive, x.Name });
        });

        modelBuilder.Entity<Quote>(b =>
        {
            b.ToTable("Quotes");
            b.HasKey(x => x.Id);
            b.Property(x => x.Number).HasMaxLength(Quote.NumberMaxLength).IsUnicode(false).IsRequired();
            b.Property(x => x.Title).HasMaxLength(Quote.TitleMaxLength).IsRequired();
            b.Property(x => x.RecipientName).HasMaxLength(100);
            b.Property(x => x.RecipientEmail).HasMaxLength(256);
            b.Property(x => x.Currency).HasMaxLength(3).IsUnicode(false).IsRequired();
            b.Property(x => x.DiscountPercent).HasPrecision(5, 2);
            b.Property(x => x.Notes).HasMaxLength(Quote.NotesMaxLength);
            b.Property(x => x.Terms).HasMaxLength(Quote.TermsMaxLength);
            b.Property(x => x.DecisionNote).HasMaxLength(Quote.ReasonMaxLength);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.SupersededFromStatus).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Subtotal).HasPrecision(16, 2);
            b.Property(x => x.DiscountTotal).HasPrecision(16, 2);
            b.Property(x => x.VatTotal).HasPrecision(16, 2);
            b.Property(x => x.GrandTotal).HasPrecision(16, 2);
            b.Ignore(x => x.NetTotal);
            b.Ignore(x => x.DisplayNumber);
            b.HasMany(x => x.Lines).WithOne().HasForeignKey(l => l.QuoteId).IsRequired().OnDelete(DeleteBehavior.Cascade);
            b.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.HasIndex(x => new { x.AgencyId, x.Number, x.Revision }).IsUnique();
            b.HasIndex(x => new { x.AgencyId, x.Status });
            b.HasIndex(x => new { x.AgencyId, x.ClientId });
            b.HasIndex(x => new { x.AgencyId, x.OpportunityId });
        });

        modelBuilder.Entity<QuoteLine>(b =>
        {
            b.ToTable("QuoteLines");
            b.HasKey(x => x.Id);
            b.Property(x => x.Description).HasMaxLength(QuoteLine.DescriptionMaxLength).IsRequired();
            b.Property(x => x.Quantity).HasPrecision(15, 3);
            b.Property(x => x.Unit).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Recurrence).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.UnitPrice).HasPrecision(14, 2);
            b.Property(x => x.DiscountPercent).HasPrecision(5, 2);
            b.Property(x => x.NetAmount).HasPrecision(16, 2);
            b.Property(x => x.DiscountedAmount).HasPrecision(16, 2);
            b.Property(x => x.VatAmount).HasPrecision(16, 2);
            b.HasIndex(x => new { x.AgencyId, x.QuoteId, x.SortOrder });
            b.HasIndex(x => new { x.AgencyId, x.ProductId });
        });

        modelBuilder.Entity<QuoteCounter>(b =>
        {
            b.ToTable("QuoteCounters");
            b.HasKey(x => x.Id);
            b.Property(x => x.Version).IsRowVersion();
            b.HasIndex(x => new { x.AgencyId, x.Year }).IsUnique();
        });

        modelBuilder.Entity<SalesSettings>(b =>
        {
            b.ToTable("Settings");
            b.HasKey(x => x.Id);
            b.Property(x => x.QuotePrefix).HasMaxLength(10).IsUnicode(false).IsRequired();
            b.Property(x => x.DefaultTerms).HasMaxLength(Quote.TermsMaxLength);
            b.HasIndex(x => x.AgencyId).IsUnique();
        });
    }
}

internal sealed class SalesDesignTimeDbContextFactory : ModuleDesignTimeDbContextFactory<SalesModuleDbContext>
{
    protected override string Schema => SalesModuleDbContext.Schema;

    protected override SalesModuleDbContext Create(DbContextOptions<SalesModuleDbContext> options, TenantContext tenantContext) =>
        new(options, tenantContext);
}
