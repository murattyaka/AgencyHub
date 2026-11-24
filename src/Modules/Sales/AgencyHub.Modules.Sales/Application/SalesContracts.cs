using AgencyHub.Modules.Sales.Domain;
using FluentValidation;

namespace AgencyHub.Modules.Sales.Application;

// ---- Requests --------------------------------------------------------------------------------------

internal sealed record ProductRequest(
    string Name,
    string? Code,
    string? Description,
    ProductUnit Unit,
    decimal UnitPrice,
    string? Currency,
    int VatRate,
    Recurrence Recurrence,
    bool IsActive);

internal sealed record ProductListQuery(int? Page, int? PageSize, string? Search, bool? IncludeInactive);

internal sealed record QuoteLineRequest(
    Guid? ProductId,
    string Description,
    decimal Quantity,
    ProductUnit Unit,
    decimal UnitPrice,
    decimal? DiscountPercent,
    int VatRate,
    Recurrence Recurrence);

/// <summary>IssueDate defaults to today, ValidUntil to IssueDate + the agency's validity days, Terms to the agency default.</summary>
internal sealed record QuoteRequest(
    Guid ClientId,
    Guid? OpportunityId,
    string Title,
    string? RecipientName,
    string? RecipientEmail,
    string? Currency,
    DateOnly? IssueDate,
    DateOnly? ValidUntil,
    decimal? DiscountPercent,
    string? Notes,
    string? Terms,
    IReadOnlyList<QuoteLineRequest> Lines);

/// <summary>SendEmail = false only marks the quote as sent (e.g. handed over in person). To defaults to the recipient.</summary>
internal sealed record SendQuoteRequest(bool SendEmail, string? To, string? Message);

internal sealed record DecisionRequest(string? Note);

internal sealed record QuoteRejectRequest(string Reason);

internal sealed record QuoteListQuery(int? Page, int? PageSize, QuoteStatus? Status, Guid? ClientId, Guid? OpportunityId, bool? IncludeSuperseded, string? Search);

internal sealed record SalesSettingsRequest(string QuotePrefix, int ValidityDays, string? DefaultTerms);

// ---- Responses -------------------------------------------------------------------------------------

internal sealed record ProductResponse(
    Guid Id,
    string Name,
    string? Code,
    string? Description,
    ProductUnit Unit,
    decimal UnitPrice,
    string Currency,
    int VatRate,
    Recurrence Recurrence,
    bool IsActive);

internal sealed record QuoteListItem(
    Guid Id,
    string Number,
    int Revision,
    string DisplayNumber,
    string Title,
    Guid ClientId,
    string? ClientName,
    Guid? OpportunityId,
    QuoteStatus Status,
    bool IsExpired,
    DateOnly IssueDate,
    DateOnly ValidUntil,
    string Currency,
    decimal NetTotal,
    decimal GrandTotal,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? SentAtUtc,
    DateTimeOffset? DecidedAtUtc);

internal sealed record QuoteLineResponse(
    Guid Id,
    int SortOrder,
    Guid? ProductId,
    string Description,
    decimal Quantity,
    ProductUnit Unit,
    decimal UnitPrice,
    decimal DiscountPercent,
    int VatRate,
    Recurrence Recurrence,
    decimal NetAmount,
    decimal DiscountedAmount,
    decimal VatAmount);

internal sealed record VatBreakdown(int Rate, decimal Base, decimal Vat);

internal sealed record QuoteRevisionInfo(Guid Id, string DisplayNumber, QuoteStatus Status, DateTimeOffset CreatedAtUtc);

internal sealed record QuoteResponse(
    Guid Id,
    string Number,
    int Revision,
    string DisplayNumber,
    Guid ClientId,
    string? ClientName,
    Guid? OpportunityId,
    string? OpportunityTitle,
    string Title,
    string? RecipientName,
    string? RecipientEmail,
    string Currency,
    DateOnly IssueDate,
    DateOnly ValidUntil,
    decimal DiscountPercent,
    string? Notes,
    string? Terms,
    QuoteStatus Status,
    bool IsExpired,
    decimal Subtotal,
    decimal DiscountTotal,
    decimal NetTotal,
    decimal VatTotal,
    decimal GrandTotal,
    IReadOnlyList<VatBreakdown> Vat,
    decimal RecurringMonthlyNet,
    decimal RecurringYearlyNet,
    IReadOnlyList<QuoteLineResponse> Lines,
    IReadOnlyList<QuoteRevisionInfo> Revisions,
    string? AgencyName,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? SentAtUtc,
    DateTimeOffset? DecidedAtUtc,
    string? DecisionNote);

internal sealed record SendQuoteResponse(QuoteResponse Quote, bool EmailSent, string? EmailError);

internal sealed record CurrencyAmount(string Currency, decimal Amount);

internal sealed record SalesSummaryResponse(
    int Drafts,
    int Open,
    IReadOnlyList<CurrencyAmount> OpenNet,
    int ExpiringSoon,
    int Expired,
    int AcceptedThisMonth,
    IReadOnlyList<CurrencyAmount> AcceptedNetThisMonth,
    int RejectedThisMonth);

internal sealed record SalesSettingsResponse(string QuotePrefix, int ValidityDays, string? DefaultTerms);

// ---- Validators ------------------------------------------------------------------------------------

internal sealed class ProductRequestValidator : AbstractValidator<ProductRequest>
{
    public ProductRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(Product.NameMaxLength);
        RuleFor(x => x.Code).MaximumLength(Product.CodeMaxLength);
        RuleFor(x => x.Description).MaximumLength(Product.DescriptionMaxLength);
        RuleFor(x => x.Unit).IsInEnum();
        RuleFor(x => x.UnitPrice).InclusiveBetween(0, 1_000_000_000);
        RuleFor(x => x.Currency).Matches("^[A-Za-z]{3}$").When(x => !string.IsNullOrWhiteSpace(x.Currency)).WithMessage("Use a 3-letter currency code (TRY, USD, EUR).");
        RuleFor(x => x.VatRate).Must(r => Money.VatRates.Contains(r)).WithMessage("VAT rate must be 0, 1, 10 or 20.");
        RuleFor(x => x.Recurrence).IsInEnum();
    }
}

internal sealed class QuoteLineRequestValidator : AbstractValidator<QuoteLineRequest>
{
    public QuoteLineRequestValidator()
    {
        RuleFor(x => x.Description).NotEmpty().MaximumLength(QuoteLine.DescriptionMaxLength);
        RuleFor(x => x.Quantity).GreaterThan(0).LessThanOrEqualTo(1_000_000).PrecisionScale(15, 3, true);
        RuleFor(x => x.Unit).IsInEnum();
        RuleFor(x => x.UnitPrice).InclusiveBetween(0, 1_000_000_000);
        RuleFor(x => x.DiscountPercent).InclusiveBetween(0, 100).When(x => x.DiscountPercent.HasValue);
        RuleFor(x => x.VatRate).Must(r => Money.VatRates.Contains(r)).WithMessage("VAT rate must be 0, 1, 10 or 20.");
        RuleFor(x => x.Recurrence).IsInEnum();
    }
}

internal sealed class QuoteRequestValidator : AbstractValidator<QuoteRequest>
{
    public QuoteRequestValidator()
    {
        RuleFor(x => x.ClientId).NotEmpty();
        RuleFor(x => x.Title).NotEmpty().MaximumLength(Quote.TitleMaxLength);
        RuleFor(x => x.RecipientName).MaximumLength(100);
        RuleFor(x => x.RecipientEmail).EmailAddress().MaximumLength(256).When(x => !string.IsNullOrWhiteSpace(x.RecipientEmail));
        RuleFor(x => x.Currency).Matches("^[A-Za-z]{3}$").When(x => !string.IsNullOrWhiteSpace(x.Currency)).WithMessage("Use a 3-letter currency code (TRY, USD, EUR).");
        RuleFor(x => x.ValidUntil).GreaterThanOrEqualTo(x => x.IssueDate).When(x => x.IssueDate.HasValue && x.ValidUntil.HasValue)
            .WithMessage("The validity date cannot be before the issue date.");
        RuleFor(x => x.DiscountPercent).InclusiveBetween(0, 100).When(x => x.DiscountPercent.HasValue);
        RuleFor(x => x.Notes).MaximumLength(Quote.NotesMaxLength);
        RuleFor(x => x.Terms).MaximumLength(Quote.TermsMaxLength);
        RuleFor(x => x.Lines).NotNull().Must(l => l.Count <= Quote.MaxLines).WithMessage($"A quote can have at most {Quote.MaxLines} lines.");
        RuleForEach(x => x.Lines).SetValidator(new QuoteLineRequestValidator());
    }
}

internal sealed class SendQuoteRequestValidator : AbstractValidator<SendQuoteRequest>
{
    public SendQuoteRequestValidator()
    {
        RuleFor(x => x.To).EmailAddress().MaximumLength(256).When(x => !string.IsNullOrWhiteSpace(x.To));
        RuleFor(x => x.Message).MaximumLength(2000);
    }
}

internal sealed class QuoteRejectRequestValidator : AbstractValidator<QuoteRejectRequest>
{
    public QuoteRejectRequestValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(Quote.ReasonMaxLength);
    }
}

internal sealed class SalesSettingsRequestValidator : AbstractValidator<SalesSettingsRequest>
{
    public SalesSettingsRequestValidator()
    {
        RuleFor(x => x.QuotePrefix).NotEmpty().MaximumLength(10).Matches("^[A-Za-z0-9]+$").WithMessage("Use 1–10 letters or digits.");
        RuleFor(x => x.ValidityDays).InclusiveBetween(1, 365);
        RuleFor(x => x.DefaultTerms).MaximumLength(Quote.TermsMaxLength);
    }
}
