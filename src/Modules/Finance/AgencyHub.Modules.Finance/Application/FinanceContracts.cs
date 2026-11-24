using AgencyHub.Modules.Finance.Domain;
using FluentValidation;

namespace AgencyHub.Modules.Finance.Application;

// ---- Requests --------------------------------------------------------------------------------------

/// <summary>The automation switches are optional: null keeps the stored value.</summary>
internal sealed record FinanceSettingsRequest(
    string InvoicePrefix,
    string ReturnPrefix,
    string ReceiptPrefix,
    int PaymentTermDays,
    RateKind RateKind,
    string? InvoiceNotes,
    bool? ClientRemindersEnabled = null,
    bool? TeamDigestEnabled = null);

/// <summary>RemindersDisabled = the client asked not to receive payment reminders (null keeps the stored value).</summary>
internal sealed record BillingRequest(string LegalName, string? TaxNumber, string? TaxOffice, string? Address, string? City, string? Email, bool? RemindersDisabled = null);

internal sealed record InvoiceLineRequest(Guid? ProductId, string Description, decimal Quantity, InvoiceUnit Unit, decimal UnitPrice, decimal? DiscountPercent, int VatRate);

/// <summary>
/// Billing defaults to the client's saved billing details (and the client name), IssueDate to today, DueDate to
/// IssueDate + the payment term, ExchangeRate to the TCMB rate for the issue date (foreign currencies).
/// </summary>
internal sealed record InvoiceRequest(
    Guid ClientId,
    BillingRequest? Billing,
    string? Currency,
    decimal? ExchangeRate,
    DateOnly? IssueDate,
    DateOnly? DueDate,
    decimal? DiscountPercent,
    string? Notes,
    IReadOnlyList<InvoiceLineRequest> Lines);

internal sealed record InvoiceListQuery(
    int? Page,
    int? PageSize,
    InvoiceKind? Kind,
    InvoiceStatus? Status,
    Guid? ClientId,
    Guid? QuoteId,
    bool? OpenOnly,
    bool? OverdueOnly,
    DateOnly? From,
    DateOnly? To,
    string? Search);

internal sealed record ReasonRequest(string Reason);

internal sealed record AccountRequest(string Name, AccountType Type, string? Currency, string? Iban, decimal OpeningBalance, bool IsActive);

internal sealed record SupplierRequest(string Name, string? TaxNumber, string? TaxOffice, string? Email, string? Phone, string? Address, string? Notes, bool IsActive);

internal sealed record CategoryRequest(string Name, bool IsActive);

/// <summary>PayFromAccountId pays the full amount at once (a supplier payment dated PaidOn, default the expense date).</summary>
internal sealed record ExpenseRequest(
    Guid CategoryId,
    Guid? SupplierId,
    string Description,
    string? DocumentNumber,
    DateOnly ExpenseDate,
    DateOnly? DueDate,
    string? Currency,
    decimal? ExchangeRate,
    decimal NetAmount,
    int VatRate,
    Guid? PayFromAccountId,
    DateOnly? PaidOn);

internal sealed record ExpenseListQuery(int? Page, int? PageSize, Guid? CategoryId, Guid? SupplierId, bool? OpenOnly, DateOnly? From, DateOnly? To, string? Search);

internal sealed record AllocationRequest(Guid DocumentId, decimal Amount);

/// <summary>Currency always follows the account. Allocations go to invoices (collections) or expenses (supplier payments).</summary>
internal sealed record PaymentRequest(
    PaymentKind Kind,
    Guid AccountId,
    Guid? TargetAccountId,
    Guid? ClientId,
    Guid? SupplierId,
    DateOnly? Date,
    decimal Amount,
    decimal? ExchangeRate,
    string? Description,
    IReadOnlyList<AllocationRequest>? Allocations);

internal sealed record PaymentListQuery(int? Page, int? PageSize, PaymentKind? Kind, Guid? AccountId, Guid? ClientId, Guid? SupplierId, bool? IncludeCancelled, DateOnly? From, DateOnly? To);

internal sealed record PeriodQuery(DateOnly? From, DateOnly? To);

// ---- Responses -------------------------------------------------------------------------------------

internal sealed record CurrencyAmount(string Currency, decimal Amount);

internal sealed record FinanceSettingsResponse(
    string InvoicePrefix,
    string ReturnPrefix,
    string ReceiptPrefix,
    int PaymentTermDays,
    RateKind RateKind,
    string? InvoiceNotes,
    bool ClientRemindersEnabled = false,
    bool TeamDigestEnabled = true);

internal sealed record BillingResponse(Guid ClientId, string? ClientName, string LegalName, string? TaxNumber, string? TaxOffice, string? Address, string? City, string? Email, bool IsSaved, bool RemindersDisabled = false);

internal sealed record ReminderInfo(ReminderStage Stage, DateTimeOffset SentAtUtc, string Recipient);

internal sealed record InvoiceListItem(
    Guid Id,
    InvoiceKind Kind,
    InvoiceStatus Status,
    string? Number,
    Guid ClientId,
    string? ClientName,
    string BillingName,
    DateOnly IssueDate,
    DateOnly DueDate,
    string Currency,
    decimal NetTotal,
    decimal GrandTotal,
    decimal OpenAmount,
    bool IsOverdue,
    int DaysOverdue,
    Guid? QuoteId,
    Guid? OriginalInvoiceId,
    EDocumentStatus? EDocumentStatus = null,
    string? OfficialNumber = null);

internal sealed record InvoiceLineResponse(Guid Id, int SortOrder, Guid? ProductId, string Description, decimal Quantity, InvoiceUnit Unit, decimal UnitPrice, decimal DiscountPercent, int VatRate, decimal NetAmount, decimal DiscountedAmount, decimal VatAmount);

internal sealed record VatBreakdown(int Rate, decimal Base, decimal Vat);

internal sealed record LinkedDocument(Guid Id, string? Number, string Kind, DateOnly Date, decimal Amount, string Status);

internal sealed record InvoiceResponse(
    Guid Id,
    InvoiceKind Kind,
    InvoiceStatus Status,
    string? Number,
    Guid ClientId,
    string? ClientName,
    Guid? QuoteId,
    string? QuoteNumber,
    Guid? OriginalInvoiceId,
    string? OriginalInvoiceNumber,
    string BillingName,
    string? TaxNumber,
    string? TaxOffice,
    string? BillingAddress,
    string? BillingCity,
    string? BillingEmail,
    string Currency,
    decimal ExchangeRate,
    DateOnly IssueDate,
    DateOnly DueDate,
    decimal DiscountPercent,
    string? Notes,
    decimal Subtotal,
    decimal DiscountTotal,
    decimal NetTotal,
    decimal VatTotal,
    decimal GrandTotal,
    decimal GrandTotalBase,
    decimal PaidAmount,
    decimal ReturnedAmount,
    decimal OpenAmount,
    bool IsOverdue,
    IReadOnlyList<VatBreakdown> Vat,
    IReadOnlyList<InvoiceLineResponse> Lines,
    IReadOnlyList<LinkedDocument> Payments,
    IReadOnlyList<LinkedDocument> Returns,
    string? AgencyName,
    string? FooterNotes,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? IssuedAtUtc,
    DateTimeOffset? CancelledAtUtc,
    string? CancelReason,
    Guid? SubscriptionId = null,
    DateOnly? PeriodStart = null,
    DateOnly? PeriodEnd = null,
    IReadOnlyList<ReminderInfo>? Reminders = null);

internal sealed record AccountResponse(Guid Id, string Name, AccountType Type, string Currency, string? Iban, decimal OpeningBalance, decimal Balance, bool IsActive, bool HasTransactions);

internal sealed record AccountTransaction(Guid PaymentId, DateOnly Date, PaymentKind Kind, string? Number, string Counterparty, string? Description, decimal In, decimal Out, decimal Balance);

internal sealed record SupplierResponse(Guid Id, string Name, string? TaxNumber, string? TaxOffice, string? Email, string? Phone, string? Address, string? Notes, bool IsActive, IReadOnlyList<CurrencyAmount> Balance);

internal sealed record CategoryResponse(Guid Id, string Name, bool IsActive, int ExpenseCount);

internal sealed record ExpenseResponse(
    Guid Id,
    Guid CategoryId,
    string? CategoryName,
    Guid? SupplierId,
    string? SupplierName,
    string Description,
    string? DocumentNumber,
    DateOnly ExpenseDate,
    DateOnly? DueDate,
    string Currency,
    decimal ExchangeRate,
    decimal NetAmount,
    int VatRate,
    decimal VatAmount,
    decimal TotalAmount,
    decimal PaidAmount,
    decimal OpenAmount,
    bool IsOverdue,
    IReadOnlyList<LinkedDocument> Payments,
    DateTimeOffset CreatedAtUtc);

internal sealed record AllocationResponse(Guid DocumentId, string DocumentType, string? Number, string? Description, decimal Amount);

internal sealed record PaymentResponse(
    Guid Id,
    PaymentKind Kind,
    PaymentStatus Status,
    string? Number,
    Guid AccountId,
    string? AccountName,
    Guid? TargetAccountId,
    string? TargetAccountName,
    Guid? ClientId,
    string? ClientName,
    Guid? SupplierId,
    string? SupplierName,
    DateOnly Date,
    decimal Amount,
    string Currency,
    decimal ExchangeRate,
    decimal AmountBase,
    decimal UnallocatedAmount,
    string? Description,
    IReadOnlyList<AllocationResponse> Allocations,
    string? AgencyName,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? CancelledAtUtc,
    string? CancelReason);

internal sealed record PartyBalance(Guid Id, string Name, string Currency, decimal Debit, decimal Credit, decimal Balance, decimal Overdue);

internal sealed record StatementLine(DateOnly Date, string Type, Guid DocumentId, string? Number, string? Description, decimal Debit, decimal Credit, decimal Balance);

internal sealed record StatementCurrency(string Currency, decimal Debit, decimal Credit, decimal Balance, IReadOnlyList<StatementLine> Lines);

internal sealed record StatementResponse(Guid PartyId, string PartyName, string PartyType, IReadOnlyList<StatementCurrency> Currencies);

internal sealed record AgingBucket(string Currency, decimal Current, decimal Days1To30, decimal Days31To60, decimal Days61To90, decimal Over90, decimal Total);

internal sealed record AgingRow(Guid PartyId, string PartyName, string Currency, decimal Current, decimal Days1To30, decimal Days31To60, decimal Days61To90, decimal Over90, decimal Total);

internal sealed record AgingResponse(string Type, DateOnly AsOf, IReadOnlyList<AgingBucket> Totals, IReadOnlyList<AgingRow> Rows);

internal sealed record AccountBalance(Guid Id, string Name, AccountType Type, string Currency, decimal Balance);

internal sealed record FinanceSummaryResponse(
    IReadOnlyList<CurrencyAmount> Receivable,
    IReadOnlyList<CurrencyAmount> Overdue,
    int OverdueInvoices,
    IReadOnlyList<CurrencyAmount> Payable,
    IReadOnlyList<CurrencyAmount> InvoicedThisMonth,
    IReadOnlyList<CurrencyAmount> CollectedThisMonth,
    IReadOnlyList<CurrencyAmount> ExpensesThisMonth,
    int DraftInvoices,
    IReadOnlyList<AccountBalance> Accounts);

internal sealed record RateResponse(string Currency, DateOnly BulletinDate, decimal ForexBuying, decimal ForexSelling, decimal Suggested);

// ---- Validators ------------------------------------------------------------------------------------

internal static class Rules
{
    public const string CurrencyPattern = "^[A-Za-z]{3}$";
    public const string CurrencyMessage = "Use a 3-letter currency code (TRY, USD, EUR).";
    public const string VatMessage = "VAT rate must be 0, 1, 10 or 20.";
    public const string PrefixPattern = "^[A-Za-z0-9]+$";

    /// <summary>VKN: 10 digits, TCKN: 11 digits.</summary>
    public const string TaxNumberPattern = "^([0-9]{10}|[0-9]{11})$";
}

internal sealed class FinanceSettingsRequestValidator : AbstractValidator<FinanceSettingsRequest>
{
    public FinanceSettingsRequestValidator()
    {
        RuleFor(x => x.InvoicePrefix).NotEmpty().MaximumLength(10).Matches(Rules.PrefixPattern).WithMessage("Use 1–10 letters or digits.");
        RuleFor(x => x.ReturnPrefix).NotEmpty().MaximumLength(10).Matches(Rules.PrefixPattern).WithMessage("Use 1–10 letters or digits.");
        RuleFor(x => x.ReceiptPrefix).NotEmpty().MaximumLength(10).Matches(Rules.PrefixPattern).WithMessage("Use 1–10 letters or digits.");
        RuleFor(x => x).Must(x => !string.Equals(x.InvoicePrefix, x.ReturnPrefix, StringComparison.OrdinalIgnoreCase))
            .WithMessage("Invoice and return prefixes must differ.");
        RuleFor(x => x.PaymentTermDays).InclusiveBetween(0, 365);
        RuleFor(x => x.RateKind).IsInEnum();
        RuleFor(x => x.InvoiceNotes).MaximumLength(FinanceSettings.NotesMaxLength);
    }
}

internal sealed class BillingRequestValidator : AbstractValidator<BillingRequest>
{
    public BillingRequestValidator()
    {
        RuleFor(x => x.LegalName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.TaxNumber).Matches(Rules.TaxNumberPattern).When(x => !string.IsNullOrWhiteSpace(x.TaxNumber))
            .WithMessage("Tax number must be 10 (VKN) or 11 (TCKN) digits.");
        RuleFor(x => x.TaxOffice).MaximumLength(100);
        RuleFor(x => x.Address).MaximumLength(500);
        RuleFor(x => x.City).MaximumLength(100);
        RuleFor(x => x.Email).EmailAddress().MaximumLength(256).When(x => !string.IsNullOrWhiteSpace(x.Email));
    }
}

internal sealed class InvoiceLineRequestValidator : AbstractValidator<InvoiceLineRequest>
{
    public InvoiceLineRequestValidator()
    {
        RuleFor(x => x.Description).NotEmpty().MaximumLength(InvoiceLine.DescriptionMaxLength);
        RuleFor(x => x.Quantity).GreaterThan(0).LessThanOrEqualTo(1_000_000).PrecisionScale(15, 3, true);
        RuleFor(x => x.Unit).IsInEnum();
        RuleFor(x => x.UnitPrice).InclusiveBetween(0, 1_000_000_000);
        RuleFor(x => x.DiscountPercent).InclusiveBetween(0, 100).When(x => x.DiscountPercent.HasValue);
        RuleFor(x => x.VatRate).Must(r => Money.VatRates.Contains(r)).WithMessage(Rules.VatMessage);
    }
}

internal sealed class InvoiceRequestValidator : AbstractValidator<InvoiceRequest>
{
    public InvoiceRequestValidator()
    {
        RuleFor(x => x.ClientId).NotEmpty();
        RuleFor(x => x.Billing!).SetValidator(new BillingRequestValidator()).When(x => x.Billing is not null);
        RuleFor(x => x.Currency).Matches(Rules.CurrencyPattern).When(x => !string.IsNullOrWhiteSpace(x.Currency)).WithMessage(Rules.CurrencyMessage);
        RuleFor(x => x.ExchangeRate).GreaterThan(0).LessThan(100_000).When(x => x.ExchangeRate.HasValue);
        RuleFor(x => x.DueDate).GreaterThanOrEqualTo(x => x.IssueDate).When(x => x.IssueDate.HasValue && x.DueDate.HasValue)
            .WithMessage("The due date cannot be before the issue date.");
        RuleFor(x => x.DiscountPercent).InclusiveBetween(0, 100).When(x => x.DiscountPercent.HasValue);
        RuleFor(x => x.Notes).MaximumLength(Invoice.NotesMaxLength);
        RuleFor(x => x.Lines).NotNull().Must(l => l.Count <= Invoice.MaxLines).WithMessage($"An invoice can have at most {Invoice.MaxLines} lines.");
        RuleForEach(x => x.Lines).SetValidator(new InvoiceLineRequestValidator());
    }
}

internal sealed class ReasonRequestValidator : AbstractValidator<ReasonRequest>
{
    public ReasonRequestValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(Invoice.ReasonMaxLength);
    }
}

internal sealed class AccountRequestValidator : AbstractValidator<AccountRequest>
{
    public AccountRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(FinanceAccount.NameMaxLength);
        RuleFor(x => x.Type).IsInEnum();
        RuleFor(x => x.Currency).Matches(Rules.CurrencyPattern).When(x => !string.IsNullOrWhiteSpace(x.Currency)).WithMessage(Rules.CurrencyMessage);
        RuleFor(x => x.Iban).Matches("^[A-Za-z]{2}[0-9]{2}[A-Za-z0-9 ]{10,36}$").When(x => !string.IsNullOrWhiteSpace(x.Iban)).WithMessage("Enter a valid IBAN.");
        RuleFor(x => x.OpeningBalance).InclusiveBetween(-1_000_000_000, 1_000_000_000);
    }
}

internal sealed class SupplierRequestValidator : AbstractValidator<SupplierRequest>
{
    public SupplierRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(Supplier.NameMaxLength);
        RuleFor(x => x.TaxNumber).Matches(Rules.TaxNumberPattern).When(x => !string.IsNullOrWhiteSpace(x.TaxNumber))
            .WithMessage("Tax number must be 10 (VKN) or 11 (TCKN) digits.");
        RuleFor(x => x.TaxOffice).MaximumLength(100);
        RuleFor(x => x.Email).EmailAddress().MaximumLength(256).When(x => !string.IsNullOrWhiteSpace(x.Email));
        RuleFor(x => x.Phone).MaximumLength(30);
        RuleFor(x => x.Address).MaximumLength(500);
        RuleFor(x => x.Notes).MaximumLength(1000);
    }
}

internal sealed class CategoryRequestValidator : AbstractValidator<CategoryRequest>
{
    public CategoryRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(ExpenseCategory.NameMaxLength);
    }
}

internal sealed class ExpenseRequestValidator : AbstractValidator<ExpenseRequest>
{
    public ExpenseRequestValidator()
    {
        RuleFor(x => x.CategoryId).NotEmpty();
        RuleFor(x => x.Description).NotEmpty().MaximumLength(Expense.DescriptionMaxLength);
        RuleFor(x => x.DocumentNumber).MaximumLength(50);
        RuleFor(x => x.DueDate).GreaterThanOrEqualTo(x => x.ExpenseDate).When(x => x.DueDate.HasValue)
            .WithMessage("The due date cannot be before the expense date.");
        RuleFor(x => x.Currency).Matches(Rules.CurrencyPattern).When(x => !string.IsNullOrWhiteSpace(x.Currency)).WithMessage(Rules.CurrencyMessage);
        RuleFor(x => x.ExchangeRate).GreaterThan(0).LessThan(100_000).When(x => x.ExchangeRate.HasValue);
        RuleFor(x => x.NetAmount).GreaterThan(0).LessThanOrEqualTo(1_000_000_000);
        RuleFor(x => x.VatRate).Must(r => Money.VatRates.Contains(r)).WithMessage(Rules.VatMessage);
    }
}

internal sealed class PaymentRequestValidator : AbstractValidator<PaymentRequest>
{
    public PaymentRequestValidator()
    {
        RuleFor(x => x.Kind).IsInEnum();
        RuleFor(x => x.AccountId).NotEmpty();
        RuleFor(x => x.Amount).GreaterThan(0).LessThanOrEqualTo(1_000_000_000);
        RuleFor(x => x.ExchangeRate).GreaterThan(0).LessThan(100_000).When(x => x.ExchangeRate.HasValue);
        RuleFor(x => x.Description).MaximumLength(Payment.DescriptionMaxLength);
        RuleFor(x => x.ClientId).NotEmpty().When(x => x.Kind is PaymentKind.ClientCollection or PaymentKind.ClientRefund).WithMessage("A client is required.");
        RuleFor(x => x.TargetAccountId).NotEmpty().When(x => x.Kind == PaymentKind.Transfer).WithMessage("A target account is required.");
        RuleFor(x => x.Allocations).Must(a => a is null || a.Count <= 100).WithMessage("At most 100 allocations.");
        RuleFor(x => x.Allocations).Must(a => a is null || a.Count == 0).When(x => x.Kind is PaymentKind.ClientRefund or PaymentKind.Transfer)
            .WithMessage("Refunds and transfers cannot be allocated.");
        RuleForEach(x => x.Allocations).ChildRules(a =>
        {
            a.RuleFor(x => x.DocumentId).NotEmpty();
            a.RuleFor(x => x.Amount).GreaterThan(0);
        });
    }
}
