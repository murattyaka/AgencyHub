namespace AgencyHub.Modules.Sales.Contracts;

/// <summary>Read-only access to quotes for other modules (e.g. invoicing an accepted quote). Tenant-scoped.</summary>
public interface IQuoteDirectory
{
    /// <returns>Null for unknown ids and quotes of other agencies.</returns>
    Task<QuoteForInvoice?> FindForInvoiceAsync(Guid quoteId, CancellationToken cancellationToken);

    /// <summary>Sent quotes (current revisions) whose validity ends between <paramref name="from"/> and <paramref name="until"/>.</summary>
    Task<IReadOnlyList<ExpiringQuote>> ListExpiringAsync(DateOnly from, DateOnly until, CancellationToken cancellationToken);
}

/// <param name="Id">Quote id.</param>
/// <param name="ClientId">Client.</param>
/// <param name="OpportunityId">Linked CRM deal, if any.</param>
/// <param name="DisplayNumber">Number with revision.</param>
/// <param name="Title">Quote title.</param>
/// <param name="ValidUntil">Last valid day.</param>
/// <param name="CreatedBy">User who prepared it (task owner).</param>
public sealed record ExpiringQuote(Guid Id, Guid ClientId, Guid? OpportunityId, string DisplayNumber, string Title, DateOnly ValidUntil, Guid? CreatedBy);

/// <param name="Id">Quote id.</param>
/// <param name="ClientId">Client of the quote.</param>
/// <param name="DisplayNumber">Number with revision, e.g. "TKL-2026-0001-R1".</param>
/// <param name="Title">Quote title.</param>
/// <param name="IsAccepted">Only accepted quotes may be invoiced.</param>
/// <param name="Currency">ISO currency code.</param>
/// <param name="DiscountPercent">General discount after line discounts.</param>
/// <param name="RecipientEmail">Recipient snapshot.</param>
/// <param name="Lines">Lines in order.</param>
public sealed record QuoteForInvoice(
    Guid Id,
    Guid ClientId,
    string DisplayNumber,
    string Title,
    bool IsAccepted,
    string Currency,
    decimal DiscountPercent,
    string? RecipientEmail,
    IReadOnlyList<QuoteLineForInvoice> Lines);

/// <param name="ProductId">Catalog product, if any.</param>
/// <param name="Description">Line text.</param>
/// <param name="Quantity">Quantity.</param>
/// <param name="Unit">Unit name (Piece, Hour, Day, Month, Year, Package, Project).</param>
/// <param name="UnitPrice">Unit price excluding VAT.</param>
/// <param name="DiscountPercent">Line discount.</param>
/// <param name="VatRate">VAT rate in percent.</param>
/// <param name="Recurrence">"None", "Monthly" or "Yearly".</param>
public sealed record QuoteLineForInvoice(Guid? ProductId, string Description, decimal Quantity, string Unit, decimal UnitPrice, decimal DiscountPercent, int VatRate, string Recurrence = "None");
