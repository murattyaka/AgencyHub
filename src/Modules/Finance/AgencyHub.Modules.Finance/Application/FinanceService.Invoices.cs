using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Finance.Domain;
using AgencyHub.SharedKernel.Errors;
using AgencyHub.SharedKernel.Pagination;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Finance.Application;

internal sealed partial class FinanceService
{
    // ---- Queries -----------------------------------------------------------------------------------

    public async Task<PagedResult<InvoiceListItem>> InvoicesAsync(InvoiceListQuery query, CancellationToken ct)
    {
        var today = Today;
        var invoices = _db.Invoices.AsNoTracking();
        if (query.Kind is { } kind)
        {
            invoices = invoices.Where(i => i.Kind == kind);
        }

        if (query.Status is { } status)
        {
            invoices = invoices.Where(i => i.Status == status);
        }

        if (query.ClientId is { } client)
        {
            invoices = invoices.Where(i => i.ClientId == client);
        }

        if (query.QuoteId is { } quote)
        {
            invoices = invoices.Where(i => i.QuoteId == quote);
        }

        if (query.OpenOnly == true || query.OverdueOnly == true)
        {
            invoices = invoices.Where(i => i.Kind == InvoiceKind.Sales && i.Status == InvoiceStatus.Issued && i.GrandTotal - i.PaidAmount - i.ReturnedAmount > 0);
        }

        if (query.OverdueOnly == true)
        {
            invoices = invoices.Where(i => i.DueDate < today);
        }

        if (query.From is { } from)
        {
            invoices = invoices.Where(i => i.IssueDate >= from);
        }

        if (query.To is { } to)
        {
            invoices = invoices.Where(i => i.IssueDate <= to);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            invoices = invoices.Where(i => (i.Number != null && i.Number.Contains(term)) || i.BillingName.Contains(term));
        }

        var page = await invoices.OrderByDescending(i => i.IssueDate).ThenByDescending(i => i.CreatedAtUtc).ThenBy(i => i.Id)
            .ToPagedResultAsync(Paging(query.Page, query.PageSize), ct);
        var names = await ClientNamesAsync(page.Items.Select(i => i.ClientId), ct);
        var ids = page.Items.Select(i => i.Id).ToList();
        var docs = await _db.EDocuments.AsNoTracking().Where(d => ids.Contains(d.InvoiceId))
            .Select(d => new { d.InvoiceId, d.Status, d.OfficialNumber }).ToDictionaryAsync(d => d.InvoiceId, ct);
        return new PagedResult<InvoiceListItem>(
            page.Items.Select(i => ToListItem(i, names, today) with
            {
                EDocumentStatus = docs.TryGetValue(i.Id, out var d) ? d.Status : null,
                OfficialNumber = docs.TryGetValue(i.Id, out var n) ? n.OfficialNumber : null,
            }).ToList(),
            page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<InvoiceResponse> GetInvoiceAsync(Guid id, CancellationToken ct) =>
        await ToResponseAsync(await FindInvoiceAsync(id, tracking: false, ct), ct);

    // ---- Commands ----------------------------------------------------------------------------------

    public async Task<InvoiceResponse> CreateInvoiceAsync(InvoiceRequest request, CancellationToken ct)
    {
        await ValidateAsync(request, ct);
        if (!await _clients.ExistsAsync(request.ClientId, ct))
        {
            throw new NotFoundException("Client", request.ClientId);
        }

        var header = await ToHeaderAsync(request, ct);
        Invoice invoice = null!;
        Guard(() =>
        {
            invoice = new Invoice(InvoiceKind.Sales, request.ClientId, header);
            invoice.ReplaceLines(request.Lines.Select(ToValues).ToList());
        });
        _db.Invoices.Add(invoice);
        await _db.SaveChangesAsync(ct);
        return await ToResponseAsync(invoice, ct);
    }

    /// <summary>Creates a draft invoice from an accepted quote (lines, discount and currency are copied).</summary>
    public async Task<InvoiceResponse> CreateFromQuoteAsync(Guid quoteId, CancellationToken ct)
    {
        var quote = await _quotes.FindForInvoiceAsync(quoteId, ct) ?? throw new NotFoundException("Quote", quoteId);
        if (!quote.IsAccepted)
        {
            throw new BusinessRuleException("Only accepted quotes can be invoiced.");
        }

        var settings = await SettingsAsync(ct);
        var billing = await BillingAsync(quote.ClientId, ct);
        var issue = Today;
        var currency = Money.Currency(quote.Currency);
        var header = new InvoiceHeader(
            new BillingValues(billing.LegalName, billing.TaxNumber, billing.TaxOffice, billing.Address, billing.City, billing.Email ?? quote.RecipientEmail),
            currency,
            await ResolveRateAsync(currency, null, issue, ct),
            issue,
            issue.AddDays(settings.PaymentTermDays),
            quote.DiscountPercent,
            $"Teklif: {quote.DisplayNumber} – {quote.Title}");

        var invoice = new Invoice(InvoiceKind.Sales, quote.ClientId, header, quoteId: quote.Id);
        Guard(() => invoice.ReplaceLines(quote.Lines.Select(l => new InvoiceLineValues(
            l.ProductId, l.Description, l.Quantity, Enum.TryParse<InvoiceUnit>(l.Unit, out var unit) ? unit : InvoiceUnit.Piece, l.UnitPrice, l.DiscountPercent, l.VatRate)).ToList()));
        _db.Invoices.Add(invoice);
        await _db.SaveChangesAsync(ct);
        return await ToResponseAsync(invoice, ct);
    }

    /// <summary>Drafts only; the client is fixed. Return drafts keep their link to the original invoice.</summary>
    public async Task<InvoiceResponse> UpdateInvoiceAsync(Guid id, InvoiceRequest request, CancellationToken ct)
    {
        await ValidateAsync(request, ct);
        var invoice = await FindInvoiceAsync(id, tracking: true, ct);
        if (request.ClientId != invoice.ClientId)
        {
            throw new BusinessRuleException("The client of an invoice cannot be changed.");
        }

        if (invoice.Kind == InvoiceKind.Return && Money.Currency(request.Currency) != invoice.Currency)
        {
            throw new BusinessRuleException("A return must use the currency of the original invoice.");
        }

        var header = await ToHeaderAsync(request, ct);
        Guard(() =>
        {
            invoice.SetHeader(header);
            invoice.ReplaceLines(request.Lines.Select(ToValues).ToList());
        });
        await _db.SaveChangesAsync(ct);
        return await ToResponseAsync(invoice, ct);
    }

    public async Task DeleteInvoiceAsync(Guid id, CancellationToken ct)
    {
        var invoice = await FindInvoiceAsync(id, tracking: true, ct);
        if (invoice.Status != InvoiceStatus.Draft)
        {
            throw new ConflictException("Only draft invoices can be deleted. Cancel an issued invoice instead.");
        }

        _db.Invoices.Remove(invoice);
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Issues a draft: takes the next number of its series in the same save (no gaps), records a return against the
    /// original invoice and remembers the billing details for the client's next invoice.
    /// </summary>
    public async Task<InvoiceResponse> IssueInvoiceAsync(Guid id, CancellationToken ct)
    {
        if (!await _db.Invoices.AnyAsync(i => i.Id == id, ct))
        {
            throw new NotFoundException("Invoice", id);
        }

        return await ToResponseAsync(await _issuer.IssueAsync(id, ct), ct);
    }

    /// <summary>Cancels an issued invoice (number kept, effect on balances removed). A cancelled return frees the original again.</summary>
    public async Task<InvoiceResponse> CancelInvoiceAsync(Guid id, ReasonRequest request, CancellationToken ct)
    {
        await ValidateAsync(request, ct);
        var cancelled = await WithRetryAsync(async () =>
        {
            var invoice = await FindInvoiceAsync(id, tracking: true, ct);
            await EnsureNoLiveEDocumentAsync(invoice.Id, ct);
            if (invoice.Kind == InvoiceKind.Return && invoice.Status == InvoiceStatus.Issued)
            {
                var original = await _db.Invoices.SingleAsync(i => i.Id == invoice.OriginalInvoiceId, ct);
                original.ReleaseReturn(invoice.GrandTotal);
            }

            Guard(() => invoice.Cancel(request.Reason, Now));
            await _db.SaveChangesAsync(ct);
            return invoice;
        });
        return await ToResponseAsync(cancelled, ct);
    }

    /// <summary>Starts a return draft for an issued sales invoice, prefilled with its lines (edit quantities before issuing).</summary>
    public async Task<InvoiceResponse> CreateReturnAsync(Guid id, CancellationToken ct)
    {
        var original = await FindInvoiceAsync(id, tracking: false, ct);
        if (original.Kind != InvoiceKind.Sales || original.Status != InvoiceStatus.Issued)
        {
            throw new BusinessRuleException("Only issued sales invoices can be returned.");
        }

        if (original.ReturnedAmount >= original.GrandTotal)
        {
            throw new BusinessRuleException("The invoice has already been fully returned.");
        }

        var issue = Today < original.IssueDate ? original.IssueDate : Today;
        var header = new InvoiceHeader(
            new BillingValues(original.BillingName, original.TaxNumber, original.TaxOffice, original.BillingAddress, original.BillingCity, original.BillingEmail),
            original.Currency, original.ExchangeRate, issue, issue, original.DiscountPercent, $"İade – {original.Number}");
        var draft = new Invoice(InvoiceKind.Return, original.ClientId, header, original.QuoteId, original.Id);
        draft.ReplaceLines(original.Lines.OrderBy(l => l.SortOrder).Select(l => l.ToValues()).ToList());
        _db.Invoices.Add(draft);
        await _db.SaveChangesAsync(ct);
        return await ToResponseAsync(draft, ct);
    }

    // ---- Helpers -----------------------------------------------------------------------------------

    private async Task<Invoice> FindInvoiceAsync(Guid id, bool tracking, CancellationToken ct)
    {
        var invoices = _db.Invoices.Include(i => i.Lines).AsQueryable();
        return await (tracking ? invoices : invoices.AsNoTracking()).SingleOrDefaultAsync(i => i.Id == id, ct) ?? throw new NotFoundException("Invoice", id);
    }

    private async Task<InvoiceHeader> ToHeaderAsync(InvoiceRequest r, CancellationToken ct)
    {
        var settings = await SettingsAsync(ct);
        var issue = r.IssueDate ?? Today;
        var currency = Money.Currency(r.Currency);
        BillingValues billing;
        if (r.Billing is { } b)
        {
            billing = ToValues(b);
        }
        else
        {
            var saved = await BillingAsync(r.ClientId, ct);
            billing = new BillingValues(saved.LegalName, saved.TaxNumber, saved.TaxOffice, saved.Address, saved.City, saved.Email);
        }

        return new InvoiceHeader(billing, currency, await ResolveRateAsync(currency, r.ExchangeRate, issue, ct), issue,
            r.DueDate ?? issue.AddDays(settings.PaymentTermDays), r.DiscountPercent ?? 0, r.Notes);
    }

    private static InvoiceLineValues ToValues(InvoiceLineRequest r) =>
        new(r.ProductId, r.Description, r.Quantity, r.Unit, r.UnitPrice, r.DiscountPercent ?? 0, r.VatRate);

    private static InvoiceListItem ToListItem(Invoice i, Dictionary<Guid, string> names, DateOnly today)
    {
        var open = i.Kind == InvoiceKind.Sales && i.Status == InvoiceStatus.Issued ? Math.Max(0, i.GrandTotal - i.PaidAmount - i.ReturnedAmount) : 0;
        var overdue = open > 0 && i.DueDate < today;
        return new InvoiceListItem(i.Id, i.Kind, i.Status, i.Number, i.ClientId, names.GetValueOrDefault(i.ClientId), i.BillingName, i.IssueDate, i.DueDate,
            i.Currency, i.Subtotal - i.DiscountTotal, i.GrandTotal, open, overdue, overdue ? today.DayNumber - i.DueDate.DayNumber : 0, i.QuoteId, i.OriginalInvoiceId);
    }

    private async Task<InvoiceResponse> ToResponseAsync(Invoice i, CancellationToken ct)
    {
        var client = (await _clients.GetSummariesAsync([i.ClientId], ct)).SingleOrDefault();
        var quoteNumber = i.QuoteId is { } qid ? (await _quotes.FindForInvoiceAsync(qid, ct))?.DisplayNumber : null;
        var originalNumber = i.OriginalInvoiceId is { } oid ? await _db.Invoices.Where(x => x.Id == oid).Select(x => x.Number).SingleOrDefaultAsync(ct) : null;

        var payments = (await (from a in _db.Allocations
                               join p in _db.Payments on a.PaymentId equals p.Id
                               where a.InvoiceId == i.Id
                               orderby p.Date
                               select new { p.Id, p.Number, p.Kind, p.Date, a.Amount, p.Status }).ToListAsync(ct))
            .Select(p => new LinkedDocument(p.Id, p.Number, p.Kind.ToString(), p.Date, p.Amount, p.Status.ToString())).ToList();
        var returns = (await _db.Invoices.AsNoTracking().Where(r => r.OriginalInvoiceId == i.Id && r.Kind == InvoiceKind.Return).OrderBy(r => r.IssueDate)
                .Select(r => new { r.Id, r.Number, r.IssueDate, r.GrandTotal, r.Status }).ToListAsync(ct))
            .Select(r => new LinkedDocument(r.Id, r.Number, nameof(InvoiceKind.Return), r.IssueDate, r.GrandTotal, r.Status.ToString())).ToList();
        var lines = i.Lines.OrderBy(l => l.SortOrder).ToList();
        var settings = await SettingsAsync(ct);

        return new InvoiceResponse(
            i.Id, i.Kind, i.Status, i.Number, i.ClientId, client?.Name, i.QuoteId, quoteNumber, i.OriginalInvoiceId, originalNumber,
            i.BillingName, i.TaxNumber, i.TaxOffice, i.BillingAddress, i.BillingCity, i.BillingEmail,
            i.Currency, i.ExchangeRate, i.IssueDate, i.DueDate, i.DiscountPercent, i.Notes,
            i.Subtotal, i.DiscountTotal, i.NetTotal, i.VatTotal, i.GrandTotal, i.GrandTotalBase, i.PaidAmount, i.ReturnedAmount, i.OpenAmount, i.IsOverdue(Today),
            lines.GroupBy(l => l.VatRate).OrderBy(g => g.Key).Select(g => new VatBreakdown(g.Key, g.Sum(l => l.DiscountedAmount), g.Sum(l => l.VatAmount))).ToList(),
            lines.Select(l => new InvoiceLineResponse(l.Id, l.SortOrder, l.ProductId, l.Description, l.Quantity, l.Unit, l.UnitPrice, l.DiscountPercent, l.VatRate,
                l.NetAmount, l.DiscountedAmount, l.VatAmount)).ToList(),
            payments,
            returns,
            await _agencyName.GetCurrentAgencyNameAsync(ct),
            settings.InvoiceNotes,
            i.CreatedAtUtc, i.IssuedAtUtc, i.CancelledAtUtc, i.CancelReason)
        {
            SubscriptionId = i.SubscriptionId,
            PeriodStart = i.PeriodStart,
            PeriodEnd = i.PeriodEnd,
            Reminders = (await _db.InvoiceReminders.AsNoTracking().Where(r => r.InvoiceId == i.Id).OrderBy(r => r.SentAtUtc).ToListAsync(ct))
                .Select(r => new ReminderInfo(r.Stage, r.SentAtUtc, r.Recipient)).ToList(),
        };
    }
}
