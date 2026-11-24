using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Infrastructure.Tenancy;
using AgencyHub.Modules.Finance.Domain;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Finance.Infrastructure;

internal sealed class FinanceModuleDbContext : TenantAwareDbContext
{
    public const string Schema = "finance";

    public FinanceModuleDbContext(DbContextOptions<FinanceModuleDbContext> options, ITenantContext tenantContext)
        : base(options, tenantContext)
    {
    }

    public DbSet<FinanceSettings> Settings => Set<FinanceSettings>();

    public DbSet<DocumentCounter> Counters => Set<DocumentCounter>();

    public DbSet<ClientBilling> ClientBillings => Set<ClientBilling>();

    public DbSet<Invoice> Invoices => Set<Invoice>();

    public DbSet<InvoiceLine> InvoiceLines => Set<InvoiceLine>();

    public DbSet<FinanceAccount> Accounts => Set<FinanceAccount>();

    public DbSet<Supplier> Suppliers => Set<Supplier>();

    public DbSet<ExpenseCategory> Categories => Set<ExpenseCategory>();

    public DbSet<Expense> Expenses => Set<Expense>();

    public DbSet<Payment> Payments => Set<Payment>();

    public DbSet<PaymentAllocation> Allocations => Set<PaymentAllocation>();

    public DbSet<EInvoiceSettings> EInvoiceSetup => Set<EInvoiceSettings>();

    public DbSet<EDocument> EDocuments => Set<EDocument>();

    public DbSet<Subscription> Subscriptions => Set<Subscription>();

    public DbSet<SubscriptionLine> SubscriptionLines => Set<SubscriptionLine>();

    public DbSet<InvoiceReminder> InvoiceReminders => Set<InvoiceReminder>();

    public DbSet<AutomationState> AutomationStates => Set<AutomationState>();

    /// <summary>Platform data (TCMB rates), not tenant-owned.</summary>
    public DbSet<ExchangeRate> ExchangeRates => Set<ExchangeRate>();

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<FinanceSettings>(b =>
        {
            b.ToTable("Settings");
            b.HasKey(x => x.Id);
            b.Property(x => x.InvoicePrefix).HasMaxLength(10).IsUnicode(false).IsRequired();
            b.Property(x => x.ReturnPrefix).HasMaxLength(10).IsUnicode(false).IsRequired();
            b.Property(x => x.ReceiptPrefix).HasMaxLength(10).IsUnicode(false).IsRequired();
            b.Property(x => x.RateKind).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.InvoiceNotes).HasMaxLength(FinanceSettings.NotesMaxLength);
            b.HasIndex(x => x.AgencyId).IsUnique();
        });

        modelBuilder.Entity<DocumentCounter>(b =>
        {
            b.ToTable("DocumentCounters");
            b.HasKey(x => x.Id);
            b.Property(x => x.Series).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Version).IsRowVersion();
            b.HasIndex(x => new { x.AgencyId, x.Series, x.Year }).IsUnique();
        });

        modelBuilder.Entity<ClientBilling>(b =>
        {
            b.ToTable("ClientBillings");
            b.HasKey(x => x.Id);
            b.Property(x => x.LegalName).HasMaxLength(200).IsRequired();
            b.Property(x => x.TaxNumber).HasMaxLength(11).IsUnicode(false);
            b.Property(x => x.TaxOffice).HasMaxLength(100);
            b.Property(x => x.Address).HasMaxLength(500);
            b.Property(x => x.City).HasMaxLength(100);
            b.Property(x => x.Email).HasMaxLength(256);
            b.HasIndex(x => new { x.AgencyId, x.ClientId }).IsUnique();
        });

        modelBuilder.Entity<Invoice>(b =>
        {
            b.ToTable("Invoices");
            b.HasKey(x => x.Id);
            b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Number).HasMaxLength(Invoice.NumberMaxLength).IsUnicode(false);
            b.Property(x => x.BillingName).HasMaxLength(200).IsRequired();
            b.Property(x => x.TaxNumber).HasMaxLength(11).IsUnicode(false);
            b.Property(x => x.TaxOffice).HasMaxLength(100);
            b.Property(x => x.BillingAddress).HasMaxLength(500);
            b.Property(x => x.BillingCity).HasMaxLength(100);
            b.Property(x => x.BillingEmail).HasMaxLength(256);
            b.Property(x => x.Currency).HasMaxLength(3).IsUnicode(false).IsRequired();
            b.Property(x => x.ExchangeRate).HasPrecision(18, 4);
            b.Property(x => x.DiscountPercent).HasPrecision(5, 2);
            b.Property(x => x.Notes).HasMaxLength(Invoice.NotesMaxLength);
            b.Property(x => x.CancelReason).HasMaxLength(Invoice.ReasonMaxLength);
            b.Property(x => x.Subtotal).HasPrecision(16, 2);
            b.Property(x => x.DiscountTotal).HasPrecision(16, 2);
            b.Property(x => x.VatTotal).HasPrecision(16, 2);
            b.Property(x => x.GrandTotal).HasPrecision(16, 2);
            b.Property(x => x.PaidAmount).HasPrecision(16, 2);
            b.Property(x => x.ReturnedAmount).HasPrecision(16, 2);
            b.Property(x => x.Version).IsRowVersion();
            b.Ignore(x => x.NetTotal);
            b.Ignore(x => x.GrandTotalBase);
            b.Ignore(x => x.OpenAmount);
            b.HasMany(x => x.Lines).WithOne().HasForeignKey(l => l.InvoiceId).IsRequired().OnDelete(DeleteBehavior.Cascade);
            b.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.HasIndex(x => new { x.AgencyId, x.Number }).IsUnique().HasFilter("[Number] IS NOT NULL");
            b.HasIndex(x => new { x.AgencyId, x.Status, x.DueDate });
            b.HasIndex(x => new { x.AgencyId, x.ClientId });
            b.HasIndex(x => new { x.AgencyId, x.QuoteId });
            b.HasIndex(x => new { x.AgencyId, x.OriginalInvoiceId });
            // One invoice per subscription period, even if two runs race.
            b.HasIndex(x => new { x.AgencyId, x.SubscriptionId, x.PeriodStart }).IsUnique().HasFilter("[SubscriptionId] IS NOT NULL");
        });

        modelBuilder.Entity<Subscription>(b =>
        {
            b.ToTable("Subscriptions");
            b.HasKey(x => x.Id);
            b.Property(x => x.Title).HasMaxLength(Subscription.TitleMaxLength).IsRequired();
            b.Property(x => x.Period).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Currency).HasMaxLength(3).IsUnicode(false).IsRequired();
            b.Property(x => x.DiscountPercent).HasPrecision(5, 2);
            b.Property(x => x.Notes).HasMaxLength(Invoice.NotesMaxLength);
            b.Property(x => x.LastError).HasMaxLength(Subscription.ErrorMaxLength);
            b.HasMany(x => x.Lines).WithOne().HasForeignKey(l => l.SubscriptionId).IsRequired().OnDelete(DeleteBehavior.Cascade);
            b.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.HasIndex(x => new { x.AgencyId, x.Status, x.NextInvoiceDate });
            b.HasIndex(x => new { x.AgencyId, x.ClientId });
        });

        modelBuilder.Entity<SubscriptionLine>(b =>
        {
            b.ToTable("SubscriptionLines");
            b.HasKey(x => x.Id);
            b.Property(x => x.Description).HasMaxLength(InvoiceLine.DescriptionMaxLength).IsRequired();
            b.Property(x => x.Quantity).HasPrecision(15, 3);
            b.Property(x => x.Unit).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.UnitPrice).HasPrecision(14, 2);
            b.Property(x => x.DiscountPercent).HasPrecision(5, 2);
            b.HasIndex(x => new { x.AgencyId, x.SubscriptionId, x.SortOrder });
        });

        modelBuilder.Entity<InvoiceReminder>(b =>
        {
            b.ToTable("InvoiceReminders");
            b.HasKey(x => x.Id);
            b.Property(x => x.Stage).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Recipient).HasMaxLength(256).IsRequired();
            b.HasIndex(x => new { x.AgencyId, x.InvoiceId, x.Stage }).IsUnique();
        });

        modelBuilder.Entity<AutomationState>(b =>
        {
            b.ToTable("AutomationStates");
            b.HasKey(x => x.Id);
            b.Property(x => x.LastSummary).HasMaxLength(500);
            b.HasIndex(x => x.AgencyId).IsUnique();
        });

        modelBuilder.Entity<InvoiceLine>(b =>
        {
            b.ToTable("InvoiceLines");
            b.HasKey(x => x.Id);
            b.Property(x => x.Description).HasMaxLength(InvoiceLine.DescriptionMaxLength).IsRequired();
            b.Property(x => x.Quantity).HasPrecision(15, 3);
            b.Property(x => x.Unit).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.UnitPrice).HasPrecision(14, 2);
            b.Property(x => x.DiscountPercent).HasPrecision(5, 2);
            b.Property(x => x.NetAmount).HasPrecision(16, 2);
            b.Property(x => x.DiscountedAmount).HasPrecision(16, 2);
            b.Property(x => x.VatAmount).HasPrecision(16, 2);
            b.HasIndex(x => new { x.AgencyId, x.InvoiceId, x.SortOrder });
        });

        modelBuilder.Entity<FinanceAccount>(b =>
        {
            b.ToTable("Accounts");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(FinanceAccount.NameMaxLength).IsRequired();
            b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Currency).HasMaxLength(3).IsUnicode(false).IsRequired();
            b.Property(x => x.Iban).HasMaxLength(34).IsUnicode(false);
            b.Property(x => x.OpeningBalance).HasPrecision(16, 2);
            b.HasIndex(x => new { x.AgencyId, x.IsActive, x.Name });
        });

        modelBuilder.Entity<Supplier>(b =>
        {
            b.ToTable("Suppliers");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(Supplier.NameMaxLength).IsRequired();
            b.Property(x => x.TaxNumber).HasMaxLength(11).IsUnicode(false);
            b.Property(x => x.TaxOffice).HasMaxLength(100);
            b.Property(x => x.Email).HasMaxLength(256);
            b.Property(x => x.Phone).HasMaxLength(30);
            b.Property(x => x.Address).HasMaxLength(500);
            b.Property(x => x.Notes).HasMaxLength(1000);
            b.HasIndex(x => new { x.AgencyId, x.IsActive, x.Name });
        });

        modelBuilder.Entity<ExpenseCategory>(b =>
        {
            b.ToTable("ExpenseCategories");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(ExpenseCategory.NameMaxLength).IsRequired();
            b.HasIndex(x => new { x.AgencyId, x.Name }).IsUnique();
        });

        modelBuilder.Entity<Expense>(b =>
        {
            b.ToTable("Expenses");
            b.HasKey(x => x.Id);
            b.Property(x => x.Description).HasMaxLength(Expense.DescriptionMaxLength).IsRequired();
            b.Property(x => x.DocumentNumber).HasMaxLength(50);
            b.Property(x => x.Currency).HasMaxLength(3).IsUnicode(false).IsRequired();
            b.Property(x => x.ExchangeRate).HasPrecision(18, 4);
            b.Property(x => x.NetAmount).HasPrecision(16, 2);
            b.Property(x => x.VatAmount).HasPrecision(16, 2);
            b.Property(x => x.TotalAmount).HasPrecision(16, 2);
            b.Property(x => x.PaidAmount).HasPrecision(16, 2);
            b.Property(x => x.Version).IsRowVersion();
            b.Ignore(x => x.OpenAmount);
            b.Ignore(x => x.EffectiveDueDate);
            b.HasIndex(x => new { x.AgencyId, x.ExpenseDate });
            b.HasIndex(x => new { x.AgencyId, x.SupplierId });
            b.HasIndex(x => new { x.AgencyId, x.CategoryId });
        });

        modelBuilder.Entity<Payment>(b =>
        {
            b.ToTable("Payments");
            b.HasKey(x => x.Id);
            b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(30);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Number).HasMaxLength(Invoice.NumberMaxLength).IsUnicode(false);
            b.Property(x => x.Amount).HasPrecision(16, 2);
            b.Property(x => x.Currency).HasMaxLength(3).IsUnicode(false).IsRequired();
            b.Property(x => x.ExchangeRate).HasPrecision(18, 4);
            b.Property(x => x.Description).HasMaxLength(Payment.DescriptionMaxLength);
            b.Property(x => x.CancelReason).HasMaxLength(Invoice.ReasonMaxLength);
            b.Ignore(x => x.AllocatedAmount);
            b.Ignore(x => x.UnallocatedAmount);
            b.HasMany(x => x.Allocations).WithOne().HasForeignKey(a => a.PaymentId).IsRequired().OnDelete(DeleteBehavior.Cascade);
            b.Navigation(x => x.Allocations).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.HasIndex(x => new { x.AgencyId, x.Number }).IsUnique().HasFilter("[Number] IS NOT NULL");
            b.HasIndex(x => new { x.AgencyId, x.Date });
            b.HasIndex(x => new { x.AgencyId, x.AccountId });
            b.HasIndex(x => new { x.AgencyId, x.TargetAccountId });
            b.HasIndex(x => new { x.AgencyId, x.ClientId });
            b.HasIndex(x => new { x.AgencyId, x.SupplierId });
        });

        modelBuilder.Entity<PaymentAllocation>(b =>
        {
            b.ToTable("PaymentAllocations");
            b.HasKey(x => x.Id);
            b.Property(x => x.Amount).HasPrecision(16, 2);
            b.HasIndex(x => new { x.AgencyId, x.InvoiceId });
            b.HasIndex(x => new { x.AgencyId, x.ExpenseId });
        });

        modelBuilder.Entity<EInvoiceSettings>(b =>
        {
            b.ToTable("EInvoiceSettings");
            b.HasKey(x => x.Id);
            b.Property(x => x.Provider).HasConversion<string>().HasMaxLength(30);
            b.Property(x => x.DefaultProfile).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Username).HasMaxLength(200);
            b.Property(x => x.ProtectedSecret).HasMaxLength(4000).IsUnicode(false);
            b.Property(x => x.SenderAlias).HasMaxLength(200);
            b.Property(x => x.SellerLegalName).HasMaxLength(200);
            b.Property(x => x.SellerTaxNumber).HasMaxLength(11).IsUnicode(false);
            b.Property(x => x.SellerTaxOffice).HasMaxLength(100);
            b.Property(x => x.SellerAddress).HasMaxLength(500);
            b.Property(x => x.SellerDistrict).HasMaxLength(100);
            b.Property(x => x.SellerCity).HasMaxLength(100);
            b.Property(x => x.SellerEmail).HasMaxLength(256);
            b.Property(x => x.SellerPhone).HasMaxLength(30);
            b.Property(x => x.EInvoicePrefix).HasMaxLength(EInvoiceSettings.PrefixLength).IsUnicode(false);
            b.Property(x => x.EArchivePrefix).HasMaxLength(EInvoiceSettings.PrefixLength).IsUnicode(false);
            b.Ignore(x => x.HasSecret);
            b.Ignore(x => x.Seller);
            b.HasIndex(x => x.AgencyId).IsUnique();
        });

        modelBuilder.Entity<EDocument>(b =>
        {
            b.ToTable("EDocuments");
            b.HasKey(x => x.Id);
            b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.ProfileId).HasMaxLength(30).IsUnicode(false);
            b.Property(x => x.ReceiverAlias).HasMaxLength(200);
            b.Property(x => x.OfficialNumber).HasMaxLength(16).IsUnicode(false);
            b.Property(x => x.ProviderReference).HasMaxLength(200);
            b.Property(x => x.LastError).HasMaxLength(EDocument.ErrorMaxLength);
            b.Property(x => x.Xml); // nvarchar(max): archive copy of the UBL as sent
            b.Property(x => x.Version).IsRowVersion();
            b.Ignore(x => x.IsFinal);
            b.Ignore(x => x.IsLive);
            b.Ignore(x => x.IsPrepared);
            b.HasIndex(x => new { x.AgencyId, x.InvoiceId }).IsUnique();
            b.HasIndex(x => new { x.AgencyId, x.OfficialNumber }).IsUnique().HasFilter("[OfficialNumber] IS NOT NULL");
            b.HasIndex(x => new { x.AgencyId, x.Ettn }).IsUnique();
            b.HasIndex(x => x.NextAttemptAtUtc).HasFilter("[NextAttemptAtUtc] IS NOT NULL"); // platform scheduler
        });

        modelBuilder.Entity<ExchangeRate>(b =>
        {
            b.ToTable("ExchangeRates");
            b.HasKey(x => x.Id);
            b.Property(x => x.Currency).HasMaxLength(3).IsUnicode(false).IsRequired();
            b.Property(x => x.ForexBuying).HasPrecision(18, 4);
            b.Property(x => x.ForexSelling).HasPrecision(18, 4);
            b.HasIndex(x => new { x.Currency, x.Date }).IsUnique();
        });
    }
}

internal sealed class FinanceDesignTimeDbContextFactory : ModuleDesignTimeDbContextFactory<FinanceModuleDbContext>
{
    protected override string Schema => FinanceModuleDbContext.Schema;

    protected override FinanceModuleDbContext Create(DbContextOptions<FinanceModuleDbContext> options, TenantContext tenantContext) =>
        new(options, tenantContext);
}
