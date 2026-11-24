using AgencyHub.Modules.Sales.Contracts;
using AgencyHub.Modules.Sales.Domain;
using AgencyHub.Modules.Sales.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Sales.Application;

internal sealed class QuoteDirectory : IQuoteDirectory
{
    private readonly SalesModuleDbContext _db;

    public QuoteDirectory(SalesModuleDbContext db)
    {
        _db = db;
    }

    public async Task<QuoteForInvoice?> FindForInvoiceAsync(Guid quoteId, CancellationToken cancellationToken)
    {
        var q = await _db.Quotes.AsNoTracking().Include(x => x.Lines).SingleOrDefaultAsync(x => x.Id == quoteId, cancellationToken);
        return q is null
            ? null
            : new QuoteForInvoice(
                q.Id,
                q.ClientId,
                q.DisplayNumber,
                q.Title,
                q.Status == QuoteStatus.Accepted,
                q.Currency,
                q.DiscountPercent,
                q.RecipientEmail,
                q.Lines.OrderBy(l => l.SortOrder)
                    .Select(l => new QuoteLineForInvoice(l.ProductId, l.Description, l.Quantity, l.Unit.ToString(), l.UnitPrice, l.DiscountPercent, l.VatRate, l.Recurrence.ToString()))
                    .ToList());
    }

    public async Task<IReadOnlyList<ExpiringQuote>> ListExpiringAsync(DateOnly from, DateOnly until, CancellationToken cancellationToken) =>
        (await _db.Quotes.AsNoTracking()
            .Where(q => q.Status == QuoteStatus.Sent && q.ValidUntil >= from && q.ValidUntil <= until)
            .OrderBy(q => q.ValidUntil).Take(500)
            .Select(q => new { q.Id, q.ClientId, q.OpportunityId, q.Number, q.Revision, q.Title, q.ValidUntil, q.CreatedBy })
            .ToListAsync(cancellationToken))
        .Select(q => new ExpiringQuote(q.Id, q.ClientId, q.OpportunityId, q.Revision == 0 ? q.Number : $"{q.Number}-R{q.Revision}", q.Title, q.ValidUntil, q.CreatedBy))
        .ToList();
}
