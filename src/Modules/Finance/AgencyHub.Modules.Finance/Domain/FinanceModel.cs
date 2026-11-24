using AgencyHub.SharedKernel.Domain;
using AgencyHub.SharedKernel.Tenancy;

namespace AgencyHub.Modules.Finance.Domain;

internal enum InvoiceKind
{
    Sales = 1,
    Return = 2,
}

internal enum InvoiceStatus
{
    Draft = 1,
    Issued = 2,
    Cancelled = 3,
}

/// <summary>Same names as the catalog units, so quote lines map 1:1.</summary>
internal enum InvoiceUnit
{
    Piece = 1,
    Hour = 2,
    Day = 3,
    Month = 4,
    Year = 5,
    Package = 6,
    Project = 7,
}

internal enum AccountType
{
    Cash = 1,
    Bank = 2,
    CreditCard = 3,
    Other = 4,
}

/// <summary>
/// ClientCollection: money in from a client (receipt number, may settle sales invoices).
/// ClientRefund: money back to a client. SupplierPayment: money out (may settle expenses).
/// Transfer: between two accounts of the same currency.
/// </summary>
internal enum PaymentKind
{
    ClientCollection = 1,
    ClientRefund = 2,
    SupplierPayment = 3,
    Transfer = 4,
}

internal enum PaymentStatus
{
    Active = 1,
    Cancelled = 2,
}

internal enum DocumentSeries
{
    Invoice = 1,
    Return = 2,
    Receipt = 3,
    EInvoice = 4,
    EArchive = 5,
}

internal enum RateKind
{
    ForexBuying = 1,
    ForexSelling = 2,
}

internal static class Money
{
    public const string BaseCurrency = "TRY";

    /// <summary>Turkish invoicing practice: half away from zero, 2 decimals.</summary>
    public static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    public static readonly int[] VatRates = [0, 1, 10, 20];

    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static string Currency(string? value) => string.IsNullOrWhiteSpace(value) ? BaseCurrency : value.Trim().ToUpperInvariant();

    /// <summary>TRY documents always use rate 1; foreign ones need a positive rate.</summary>
    public static decimal Rate(string currency, decimal? rate)
    {
        if (currency == BaseCurrency)
        {
            return 1m;
        }

        if (rate is not > 0)
        {
            throw new InvalidOperationException($"An exchange rate is required for {currency}.");
        }

        return Math.Round(rate.Value, 4, MidpointRounding.AwayFromZero);
    }

    public static decimal ToBase(decimal amount, decimal rate) => Round(amount * rate);
}

/// <summary>Invoicing defaults of an agency (one row per agency).</summary>
internal sealed class FinanceSettings : Entity, ITenantOwned, IAuditableEntity
{
    public const string DefaultInvoicePrefix = "FTR";
    public const string DefaultReturnPrefix = "IAD";
    public const string DefaultReceiptPrefix = "TAH";
    public const int DefaultPaymentTermDays = 15;
    public const int NotesMaxLength = 2000;

    private FinanceSettings()
    {
    }

    public FinanceSettings(FinanceSettingsValues values)
    {
        Update(values);
    }

    public Guid AgencyId { get; private set; }

    public string InvoicePrefix { get; private set; } = DefaultInvoicePrefix;

    public string ReturnPrefix { get; private set; } = DefaultReturnPrefix;

    public string ReceiptPrefix { get; private set; } = DefaultReceiptPrefix;

    public int PaymentTermDays { get; private set; } = DefaultPaymentTermDays;

    public RateKind RateKind { get; private set; } = RateKind.ForexSelling;

    /// <summary>Printed on invoices, e.g. bank account details.</summary>
    public string? InvoiceNotes { get; private set; }

    /// <summary>E-mail payment reminders to clients (off by default: clients should not get mail the agency did not enable).</summary>
    public bool ClientRemindersEnabled { get; private set; }

    /// <summary>Daily overdue summary to owners and admins.</summary>
    public bool TeamDigestEnabled { get; private set; } = true;

    public void SetAutomation(bool clientReminders, bool teamDigest)
    {
        ClientRemindersEnabled = clientReminders;
        TeamDigestEnabled = teamDigest;
    }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public void Update(FinanceSettingsValues values)
    {
        InvoicePrefix = values.InvoicePrefix.Trim().ToUpperInvariant();
        ReturnPrefix = values.ReturnPrefix.Trim().ToUpperInvariant();
        ReceiptPrefix = values.ReceiptPrefix.Trim().ToUpperInvariant();
        PaymentTermDays = values.PaymentTermDays;
        RateKind = values.RateKind;
        InvoiceNotes = Money.Clean(values.InvoiceNotes);
    }
}

internal sealed record FinanceSettingsValues(string InvoicePrefix, string ReturnPrefix, string ReceiptPrefix, int PaymentTermDays, RateKind RateKind, string? InvoiceNotes);

/// <summary>
/// Per-agency, per-series, per-year number sequence. The number is taken in the same SaveChanges as the document
/// (optimistic concurrency via row version), so a failed save never leaves a gap in the invoice series.
/// </summary>
internal sealed class DocumentCounter : Entity, ITenantOwned
{
    private DocumentCounter()
    {
    }

    public DocumentCounter(DocumentSeries series, int year)
    {
        Series = series;
        Year = year;
    }

    public Guid AgencyId { get; private set; }

    public DocumentSeries Series { get; private set; }

    public int Year { get; private set; }

    public int LastNumber { get; private set; }

    public byte[] Version { get; private set; } = [];

    public int Next() => ++LastNumber;

    public static string Format(string prefix, int year, int number) => $"{prefix}-{year}-{number:D6}";
}

/// <summary>Billing details of a client (personal data – KVKK). Copied onto every invoice as a snapshot.</summary>
internal sealed class ClientBilling : Entity, ITenantOwned, IAuditableEntity
{
    private ClientBilling()
    {
    }

    public ClientBilling(Guid clientId, BillingValues values)
    {
        ClientId = clientId;
        Update(values);
    }

    public Guid AgencyId { get; private set; }

    public Guid ClientId { get; private set; }

    public string LegalName { get; private set; } = string.Empty;

    /// <summary>VKN (10 digits) or TCKN (11 digits).</summary>
    public string? TaxNumber { get; private set; }

    public string? TaxOffice { get; private set; }

    public string? Address { get; private set; }

    public string? City { get; private set; }

    public string? Email { get; private set; }

    /// <summary>The client asked not to receive payment reminders.</summary>
    public bool RemindersDisabled { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public void SetRemindersDisabled(bool disabled) => RemindersDisabled = disabled;

    public void Update(BillingValues values)
    {
        LegalName = values.LegalName.Trim();
        TaxNumber = Money.Clean(values.TaxNumber);
        TaxOffice = Money.Clean(values.TaxOffice);
        Address = Money.Clean(values.Address);
        City = Money.Clean(values.City);
        Email = Money.Clean(values.Email);
    }
}

internal sealed record BillingValues(string LegalName, string? TaxNumber, string? TaxOffice, string? Address, string? City, string? Email);

internal sealed record InvoiceLineValues(Guid? ProductId, string Description, decimal Quantity, InvoiceUnit Unit, decimal UnitPrice, decimal DiscountPercent, int VatRate);

internal sealed record InvoiceHeader(
    BillingValues Billing,
    string Currency,
    decimal ExchangeRate,
    DateOnly IssueDate,
    DateOnly DueDate,
    decimal DiscountPercent,
    string? Notes);

/// <summary>
/// A sales invoice or a return (iade) invoice. Drafts have no number and can be edited or deleted. Issuing assigns the
/// next number of the series; an issued invoice is never deleted, only cancelled (when nothing is settled against it).
/// Amounts are in the invoice currency; <see cref="ExchangeRate"/> converts them to TRY.
/// </summary>
internal sealed class Invoice : Entity, ITenantOwned, IAuditableEntity
{
    public const int NumberMaxLength = 30;
    public const int NotesMaxLength = 2000;
    public const int ReasonMaxLength = 300;
    public const int MaxLines = 100;

    private readonly List<InvoiceLine> _lines = [];

    private Invoice()
    {
    }

    public Invoice(InvoiceKind kind, Guid clientId, InvoiceHeader header, Guid? quoteId = null, Guid? originalInvoiceId = null)
    {
        if (kind == InvoiceKind.Return && originalInvoiceId is null)
        {
            throw new InvalidOperationException("A return invoice must refer to the original invoice.");
        }

        Kind = kind;
        ClientId = clientId;
        QuoteId = quoteId;
        OriginalInvoiceId = originalInvoiceId;
        Status = InvoiceStatus.Draft;
        SetHeader(header);
    }

    public Guid AgencyId { get; private set; }

    public InvoiceKind Kind { get; private set; }

    public InvoiceStatus Status { get; private set; }

    /// <summary>Null while draft.</summary>
    public string? Number { get; private set; }

    public Guid ClientId { get; private set; }

    public Guid? QuoteId { get; private set; }

    /// <summary>For returns: the sales invoice being returned.</summary>
    public Guid? OriginalInvoiceId { get; private set; }

    public string BillingName { get; private set; } = string.Empty;

    public string? TaxNumber { get; private set; }

    public string? TaxOffice { get; private set; }

    public string? BillingAddress { get; private set; }

    public string? BillingCity { get; private set; }

    public string? BillingEmail { get; private set; }

    public string Currency { get; private set; } = Money.BaseCurrency;

    /// <summary>TRY per 1 unit of <see cref="Currency"/> (1 for TRY).</summary>
    public decimal ExchangeRate { get; private set; } = 1m;

    public DateOnly IssueDate { get; private set; }

    public DateOnly DueDate { get; private set; }

    public decimal DiscountPercent { get; private set; }

    public string? Notes { get; private set; }

    public decimal Subtotal { get; private set; }

    public decimal DiscountTotal { get; private set; }

    public decimal VatTotal { get; private set; }

    public decimal GrandTotal { get; private set; }

    /// <summary>Settled by client collections (sales invoices).</summary>
    public decimal PaidAmount { get; private set; }

    /// <summary>Covered by issued return invoices (sales invoices).</summary>
    public decimal ReturnedAmount { get; private set; }

    /// <summary>Set on invoices created by a subscription (one invoice per subscription period).</summary>
    public Guid? SubscriptionId { get; private set; }

    public DateOnly? PeriodStart { get; private set; }

    public DateOnly? PeriodEnd { get; private set; }

    public DateTimeOffset? IssuedAtUtc { get; private set; }

    public DateTimeOffset? CancelledAtUtc { get; private set; }

    public string? CancelReason { get; private set; }

    public byte[] Version { get; private set; } = [];

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public IReadOnlyList<InvoiceLine> Lines => _lines;

    public decimal NetTotal => Subtotal - DiscountTotal;

    public decimal GrandTotalBase => Money.ToBase(GrandTotal, ExchangeRate);

    /// <summary>What the client still owes on this invoice (never negative; an over-settlement is client credit).</summary>
    public decimal OpenAmount => Kind == InvoiceKind.Sales && Status == InvoiceStatus.Issued ? Math.Max(0, GrandTotal - PaidAmount - ReturnedAmount) : 0;

    public bool IsOverdue(DateOnly today) => OpenAmount > 0 && DueDate < today;

    public void SetHeader(InvoiceHeader header)
    {
        EnsureDraft();
        if (header.DueDate < header.IssueDate)
        {
            throw new InvalidOperationException("The due date cannot be before the issue date.");
        }

        BillingName = header.Billing.LegalName.Trim();
        TaxNumber = Money.Clean(header.Billing.TaxNumber);
        TaxOffice = Money.Clean(header.Billing.TaxOffice);
        BillingAddress = Money.Clean(header.Billing.Address);
        BillingCity = Money.Clean(header.Billing.City);
        BillingEmail = Money.Clean(header.Billing.Email);
        Currency = Money.Currency(header.Currency);
        ExchangeRate = Money.Rate(Currency, header.ExchangeRate);
        IssueDate = header.IssueDate;
        DueDate = header.DueDate;
        DiscountPercent = Math.Clamp(header.DiscountPercent, 0, 100);
        Notes = Money.Clean(header.Notes);
        Recalculate();
    }

    public void LinkToSubscription(Guid subscriptionId, DateOnly periodStart, DateOnly periodEnd)
    {
        EnsureDraft();
        SubscriptionId = subscriptionId;
        PeriodStart = periodStart;
        PeriodEnd = periodEnd;
    }

    public void ReplaceLines(IReadOnlyList<InvoiceLineValues> lines)
    {
        EnsureDraft();
        if (lines.Count > MaxLines)
        {
            throw new InvalidOperationException($"An invoice can have at most {MaxLines} lines.");
        }

        _lines.Clear();
        for (var i = 0; i < lines.Count; i++)
        {
            _lines.Add(new InvoiceLine(i + 1, lines[i])); // InvoiceId is set by EF relationship fix-up
        }

        Recalculate();
    }

    /// <summary>Same rules as quotes: line discount, then the general discount, then VAT per line.</summary>
    public void Recalculate()
    {
        decimal subtotal = 0, discount = 0, vat = 0;
        foreach (var line in _lines)
        {
            line.Calculate(DiscountPercent);
            subtotal += line.NetAmount;
            discount += line.NetAmount - line.DiscountedAmount;
            vat += line.VatAmount;
        }

        Subtotal = subtotal;
        DiscountTotal = discount;
        VatTotal = vat;
        GrandTotal = subtotal - discount + vat;
    }

    public void Issue(string number, DateTimeOffset now)
    {
        EnsureDraft();
        if (_lines.Count == 0 || GrandTotal <= 0)
        {
            throw new InvalidOperationException("An invoice needs at least one line and a positive total.");
        }

        if (string.IsNullOrWhiteSpace(BillingName))
        {
            throw new InvalidOperationException("The billing name is required.");
        }

        Number = number;
        Status = InvoiceStatus.Issued;
        IssuedAtUtc = now;
    }

    /// <summary>Cancels an issued invoice. Settlements (collections, returns) must be cancelled first.</summary>
    public void Cancel(string reason, DateTimeOffset now)
    {
        if (Status != InvoiceStatus.Issued)
        {
            throw new InvalidOperationException("Only issued invoices can be cancelled. Delete a draft instead.");
        }

        if (PaidAmount > 0 || ReturnedAmount > 0)
        {
            throw new InvalidOperationException("The invoice has collections or returns. Cancel them first.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new InvalidOperationException("A reason is required to cancel an invoice.");
        }

        Status = InvoiceStatus.Cancelled;
        CancelledAtUtc = now;
        CancelReason = reason.Trim().Length <= ReasonMaxLength ? reason.Trim() : reason.Trim()[..ReasonMaxLength];
    }

    /// <summary>Settles part of a sales invoice with a client collection.</summary>
    public void ApplyPayment(decimal amount)
    {
        if (Kind != InvoiceKind.Sales || Status != InvoiceStatus.Issued)
        {
            throw new InvalidOperationException("Collections can only be applied to issued sales invoices.");
        }

        if (amount <= 0 || amount > OpenAmount)
        {
            throw new InvalidOperationException($"The amount exceeds the open balance of invoice {Number}.");
        }

        PaidAmount += amount;
    }

    public void ReleasePayment(decimal amount) => PaidAmount = Math.Max(0, PaidAmount - amount);

    /// <summary>Records an issued return against this sales invoice.</summary>
    public void ApplyReturn(decimal amount)
    {
        if (Kind != InvoiceKind.Sales || Status != InvoiceStatus.Issued)
        {
            throw new InvalidOperationException("Only issued sales invoices can be returned.");
        }

        if (amount <= 0 || ReturnedAmount + amount > GrandTotal)
        {
            throw new InvalidOperationException("The return exceeds the remaining amount of the original invoice.");
        }

        ReturnedAmount += amount;
    }

    public void ReleaseReturn(decimal amount) => ReturnedAmount = Math.Max(0, ReturnedAmount - amount);

    private void EnsureDraft()
    {
        if (Status != InvoiceStatus.Draft)
        {
            throw new InvalidOperationException("Only draft invoices can be changed.");
        }
    }
}

/// <summary>One line of an invoice (product data copied as a snapshot).</summary>
internal sealed class InvoiceLine : Entity, ITenantOwned
{
    public const int DescriptionMaxLength = 500;

    private InvoiceLine()
    {
    }

    public InvoiceLine(int sortOrder, InvoiceLineValues values)
    {
        SortOrder = sortOrder;
        ProductId = values.ProductId;
        Description = values.Description.Trim();
        Quantity = values.Quantity;
        Unit = values.Unit;
        UnitPrice = Money.Round(values.UnitPrice);
        DiscountPercent = Math.Clamp(values.DiscountPercent, 0, 100);
        VatRate = values.VatRate;
    }

    public Guid AgencyId { get; private set; }

    public Guid InvoiceId { get; private set; }

    public int SortOrder { get; private set; }

    public Guid? ProductId { get; private set; }

    public string Description { get; private set; } = string.Empty;

    public decimal Quantity { get; private set; }

    public InvoiceUnit Unit { get; private set; }

    public decimal UnitPrice { get; private set; }

    public decimal DiscountPercent { get; private set; }

    public int VatRate { get; private set; }

    public decimal NetAmount { get; private set; }

    public decimal DiscountedAmount { get; private set; }

    public decimal VatAmount { get; private set; }

    public void Calculate(decimal generalDiscountPercent)
    {
        NetAmount = Money.Round(Quantity * UnitPrice * (1 - (DiscountPercent / 100m)));
        DiscountedAmount = Money.Round(NetAmount * (1 - (generalDiscountPercent / 100m)));
        VatAmount = Money.Round(DiscountedAmount * VatRate / 100m);
    }

    public InvoiceLineValues ToValues() => new(ProductId, Description, Quantity, Unit, UnitPrice, DiscountPercent, VatRate);
}

/// <summary>A cash box, bank account or card. Balance = opening balance + money in − money out.</summary>
internal sealed class FinanceAccount : Entity, ITenantOwned, IAuditableEntity
{
    public const int NameMaxLength = 100;

    private FinanceAccount()
    {
    }

    public FinanceAccount(string name, AccountType type, string currency, string? iban, decimal openingBalance)
    {
        Currency = Money.Currency(currency);
        IsActive = true;
        Update(name, type, iban, openingBalance, true);
    }

    public Guid AgencyId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public AccountType Type { get; private set; }

    /// <summary>Fixed after creation: every payment of the account is in this currency.</summary>
    public string Currency { get; private set; } = Money.BaseCurrency;

    public string? Iban { get; private set; }

    public decimal OpeningBalance { get; private set; }

    public bool IsActive { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public void Update(string name, AccountType type, string? iban, decimal openingBalance, bool isActive)
    {
        Name = name.Trim();
        Type = type;
        Iban = Money.Clean(iban)?.Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        OpeningBalance = Money.Round(openingBalance);
        IsActive = isActive;
    }
}

/// <summary>A supplier (tedarikçi) the agency buys from. Personal data – KVKK.</summary>
internal sealed class Supplier : Entity, ITenantOwned, IAuditableEntity
{
    public const int NameMaxLength = 200;

    private Supplier()
    {
    }

    public Supplier(SupplierValues values)
    {
        Update(values);
    }

    public Guid AgencyId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string? TaxNumber { get; private set; }

    public string? TaxOffice { get; private set; }

    public string? Email { get; private set; }

    public string? Phone { get; private set; }

    public string? Address { get; private set; }

    public string? Notes { get; private set; }

    public bool IsActive { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public void Update(SupplierValues values)
    {
        Name = values.Name.Trim();
        TaxNumber = Money.Clean(values.TaxNumber);
        TaxOffice = Money.Clean(values.TaxOffice);
        Email = Money.Clean(values.Email);
        Phone = Money.Clean(values.Phone);
        Address = Money.Clean(values.Address);
        Notes = Money.Clean(values.Notes);
        IsActive = values.IsActive;
    }
}

internal sealed record SupplierValues(string Name, string? TaxNumber, string? TaxOffice, string? Email, string? Phone, string? Address, string? Notes, bool IsActive);

internal sealed class ExpenseCategory : Entity, ITenantOwned
{
    public const int NameMaxLength = 80;

    public static readonly string[] Defaults = ["Kira", "Personel", "Sunucu ve hosting", "Yazılım ve abonelik", "Reklam", "Ofis giderleri", "Vergi ve SGK", "Diğer"];

    private ExpenseCategory()
    {
    }

    public ExpenseCategory(string name)
    {
        Rename(name, true);
    }

    public Guid AgencyId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public bool IsActive { get; private set; }

    public void Rename(string name, bool isActive)
    {
        Name = name.Trim();
        IsActive = isActive;
    }
}

internal sealed record ExpenseValues(
    Guid CategoryId,
    Guid? SupplierId,
    string Description,
    string? DocumentNumber,
    DateOnly ExpenseDate,
    DateOnly? DueDate,
    string Currency,
    decimal ExchangeRate,
    decimal NetAmount,
    int VatRate);

/// <summary>An incoming bill or cost (gider). Settled by supplier payments.</summary>
internal sealed class Expense : Entity, ITenantOwned, IAuditableEntity
{
    public const int DescriptionMaxLength = 300;

    private Expense()
    {
    }

    public Expense(ExpenseValues values)
    {
        Update(values);
    }

    public Guid AgencyId { get; private set; }

    public Guid CategoryId { get; private set; }

    public Guid? SupplierId { get; private set; }

    public string Description { get; private set; } = string.Empty;

    /// <summary>The supplier's invoice/receipt number.</summary>
    public string? DocumentNumber { get; private set; }

    public DateOnly ExpenseDate { get; private set; }

    public DateOnly? DueDate { get; private set; }

    public string Currency { get; private set; } = Money.BaseCurrency;

    public decimal ExchangeRate { get; private set; } = 1m;

    public decimal NetAmount { get; private set; }

    public int VatRate { get; private set; }

    public decimal VatAmount { get; private set; }

    public decimal TotalAmount { get; private set; }

    public decimal PaidAmount { get; private set; }

    public byte[] Version { get; private set; } = [];

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public decimal OpenAmount => Math.Max(0, TotalAmount - PaidAmount);

    /// <summary>Due date, or the expense date when none is given.</summary>
    public DateOnly EffectiveDueDate => DueDate ?? ExpenseDate;

    public void Update(ExpenseValues values)
    {
        if (values.DueDate is { } due && due < values.ExpenseDate)
        {
            throw new InvalidOperationException("The due date cannot be before the expense date.");
        }

        var currency = Money.Currency(values.Currency);
        if (PaidAmount > 0 && currency != Currency)
        {
            throw new InvalidOperationException("The currency of a paid expense cannot be changed.");
        }

        var net = Money.Round(values.NetAmount);
        var vat = Money.Round(net * values.VatRate / 100m);
        if (PaidAmount > net + vat)
        {
            throw new InvalidOperationException("The total cannot be lower than the amount already paid.");
        }

        CategoryId = values.CategoryId;
        SupplierId = values.SupplierId;
        Description = values.Description.Trim();
        DocumentNumber = Money.Clean(values.DocumentNumber);
        ExpenseDate = values.ExpenseDate;
        DueDate = values.DueDate;
        Currency = currency;
        ExchangeRate = Money.Rate(currency, values.ExchangeRate);
        NetAmount = net;
        VatRate = values.VatRate;
        VatAmount = vat;
        TotalAmount = net + vat;
    }

    public void ApplyPayment(decimal amount)
    {
        if (amount <= 0 || amount > OpenAmount)
        {
            throw new InvalidOperationException($"The amount exceeds the open balance of expense \"{Description}\".");
        }

        PaidAmount += amount;
    }

    public void ReleasePayment(decimal amount) => PaidAmount = Math.Max(0, PaidAmount - amount);
}

internal sealed record PaymentValues(
    PaymentKind Kind,
    Guid AccountId,
    Guid? TargetAccountId,
    Guid? ClientId,
    Guid? SupplierId,
    DateOnly Date,
    decimal Amount,
    string Currency,
    decimal ExchangeRate,
    string? Description);

/// <summary>
/// Money moving in or out of an account. Client collections get a receipt number (gapless). Never deleted:
/// cancelling releases its allocations and removes its effect on balances.
/// </summary>
internal sealed class Payment : Entity, ITenantOwned, IAuditableEntity
{
    public const int DescriptionMaxLength = 300;

    private readonly List<PaymentAllocation> _allocations = [];

    private Payment()
    {
    }

    public Payment(PaymentValues values, string? number)
    {
        var amount = Money.Round(values.Amount);
        if (amount <= 0)
        {
            throw new InvalidOperationException("The amount must be positive.");
        }

        switch (values.Kind)
        {
            case PaymentKind.ClientCollection or PaymentKind.ClientRefund when values.ClientId is null:
                throw new InvalidOperationException("A client is required.");
            case PaymentKind.Transfer when values.TargetAccountId is null || values.TargetAccountId == values.AccountId:
                throw new InvalidOperationException("A transfer needs a different target account.");
        }

        Kind = values.Kind;
        Status = PaymentStatus.Active;
        Number = number;
        AccountId = values.AccountId;
        TargetAccountId = values.Kind == PaymentKind.Transfer ? values.TargetAccountId : null;
        ClientId = values.Kind is PaymentKind.ClientCollection or PaymentKind.ClientRefund ? values.ClientId : null;
        SupplierId = values.Kind == PaymentKind.SupplierPayment ? values.SupplierId : null;
        Date = values.Date;
        Amount = amount;
        Currency = Money.Currency(values.Currency);
        ExchangeRate = Money.Rate(Currency, values.ExchangeRate);
        Description = Money.Clean(values.Description);
    }

    public Guid AgencyId { get; private set; }

    public PaymentKind Kind { get; private set; }

    public PaymentStatus Status { get; private set; }

    /// <summary>Receipt number (collections only).</summary>
    public string? Number { get; private set; }

    public Guid AccountId { get; private set; }

    public Guid? TargetAccountId { get; private set; }

    public Guid? ClientId { get; private set; }

    public Guid? SupplierId { get; private set; }

    public DateOnly Date { get; private set; }

    public decimal Amount { get; private set; }

    public string Currency { get; private set; } = Money.BaseCurrency;

    public decimal ExchangeRate { get; private set; } = 1m;

    public string? Description { get; private set; }

    public DateTimeOffset? CancelledAtUtc { get; private set; }

    public string? CancelReason { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public IReadOnlyList<PaymentAllocation> Allocations => _allocations;

    public decimal AllocatedAmount => _allocations.Sum(a => a.Amount);

    /// <summary>Part of a collection not applied to invoices (client credit / advance).</summary>
    public decimal UnallocatedAmount => Amount - AllocatedAmount;

    public void AllocateToInvoice(Invoice invoice, decimal amount)
    {
        if (Kind != PaymentKind.ClientCollection)
        {
            throw new InvalidOperationException("Only client collections can settle invoices.");
        }

        if (invoice.ClientId != ClientId || invoice.Currency != Currency)
        {
            throw new InvalidOperationException($"Invoice {invoice.Number} belongs to another client or currency.");
        }

        Allocate(Money.Round(amount));
        invoice.ApplyPayment(Money.Round(amount));
        _allocations.Add(new PaymentAllocation(invoice.Id, null, Money.Round(amount)));
    }

    public void AllocateToExpense(Expense expense, decimal amount)
    {
        if (Kind != PaymentKind.SupplierPayment)
        {
            throw new InvalidOperationException("Only supplier payments can settle expenses.");
        }

        // Same supplier (or both without one), so supplier statements always balance.
        if (expense.Currency != Currency || expense.SupplierId != SupplierId)
        {
            throw new InvalidOperationException($"Expense \"{expense.Description}\" belongs to another supplier or currency.");
        }

        Allocate(Money.Round(amount));
        expense.ApplyPayment(Money.Round(amount));
        _allocations.Add(new PaymentAllocation(null, expense.Id, Money.Round(amount)));
    }

    public void Cancel(string reason, DateTimeOffset now)
    {
        if (Status != PaymentStatus.Active)
        {
            throw new InvalidOperationException("The payment is already cancelled.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new InvalidOperationException("A reason is required to cancel a payment.");
        }

        Status = PaymentStatus.Cancelled;
        CancelledAtUtc = now;
        CancelReason = reason.Trim().Length <= Invoice.ReasonMaxLength ? reason.Trim() : reason.Trim()[..Invoice.ReasonMaxLength];
    }

    private void Allocate(decimal amount)
    {
        if (amount <= 0 || AllocatedAmount + amount > Amount)
        {
            throw new InvalidOperationException("The allocations exceed the payment amount.");
        }
    }
}

/// <summary>Part of a payment applied to one invoice or expense.</summary>
internal sealed class PaymentAllocation : Entity, ITenantOwned
{
    private PaymentAllocation()
    {
    }

    public PaymentAllocation(Guid? invoiceId, Guid? expenseId, decimal amount)
    {
        InvoiceId = invoiceId;
        ExpenseId = expenseId;
        Amount = amount;
    }

    public Guid AgencyId { get; private set; }

    public Guid PaymentId { get; private set; }

    public Guid? InvoiceId { get; private set; }

    public Guid? ExpenseId { get; private set; }

    public decimal Amount { get; private set; }
}

/// <summary>
/// Central bank (TCMB) rate of a bulletin date. Platform data shared by all agencies (not tenant-owned); written only
/// by the Worker. The bulletin of day D (published ~15:30) is the rate used for documents dated D+1.
/// </summary>
internal sealed class ExchangeRate : Entity
{
    private ExchangeRate()
    {
    }

    public ExchangeRate(DateOnly date, string currency, decimal forexBuying, decimal forexSelling, DateTimeOffset fetchedAtUtc)
    {
        Date = date;
        Currency = currency;
        Update(forexBuying, forexSelling, fetchedAtUtc);
    }

    public DateOnly Date { get; private set; }

    public string Currency { get; private set; } = string.Empty;

    public decimal ForexBuying { get; private set; }

    public decimal ForexSelling { get; private set; }

    public DateTimeOffset FetchedAtUtc { get; private set; }

    public decimal Value(RateKind kind) => kind == RateKind.ForexBuying ? ForexBuying : ForexSelling;

    public void Update(decimal forexBuying, decimal forexSelling, DateTimeOffset fetchedAtUtc)
    {
        ForexBuying = forexBuying;
        ForexSelling = forexSelling;
        FetchedAtUtc = fetchedAtUtc;
    }
}
