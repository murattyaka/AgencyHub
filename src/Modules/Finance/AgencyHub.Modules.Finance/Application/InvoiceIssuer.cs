using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Finance.Domain;
using AgencyHub.Modules.Finance.Infrastructure;
using AgencyHub.SharedKernel.Errors;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Finance.Application;

/// <summary>
/// Issues a draft invoice: takes the next number of its series in the same save (no gaps; a concurrent issue retries
/// the whole unit on fresh data), records a return against the original, remembers the client's billing details and
/// queues the e-document when the agency enabled automatic sending. Shared by the API and the Worker (subscriptions).
/// </summary>
internal sealed class InvoiceIssuer
{
    private const int ConflictAttempts = 10;

    private readonly FinanceModuleDbContext _db;
    private readonly TimeProvider _timeProvider;
    private readonly IEnumerable<IAutomationEventPublisher> _automation;

    public InvoiceIssuer(FinanceModuleDbContext db, TimeProvider timeProvider, IEnumerable<IAutomationEventPublisher> automation)
    {
        _db = db;
        _timeProvider = timeProvider;
        _automation = automation;
    }

    public async Task<Invoice> IssueAsync(Guid invoiceId, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var invoice = await IssueOnceAsync(invoiceId, ct);
                if (invoice.Kind == InvoiceKind.Sales)
                {
                    foreach (var publisher in _automation)
                    {
                        await publisher.PublishAsync(InvoiceAutomationData.IssuedEvent(invoice), ct);
                    }
                }

                return invoice;
            }
            catch (DbUpdateException) when (attempt < ConflictAttempts)
            {
                _db.ChangeTracker.Clear();
            }
        }
    }

    private async Task<Invoice> IssueOnceAsync(Guid invoiceId, CancellationToken ct)
    {
        var now = _timeProvider.GetUtcNow();
        var settings = await _db.Settings.AsNoTracking().SingleOrDefaultAsync(ct);
        var invoice = await _db.Invoices.Include(i => i.Lines).SingleOrDefaultAsync(i => i.Id == invoiceId, ct) ?? throw new NotFoundException("Invoice", invoiceId);
        if (invoice.Status != InvoiceStatus.Draft)
        {
            throw new BusinessRuleException("The invoice is already issued.");
        }

        if (invoice.Kind == InvoiceKind.Return)
        {
            var original = await _db.Invoices.SingleOrDefaultAsync(i => i.Id == invoice.OriginalInvoiceId, ct)
                ?? throw new BusinessRuleException("The original invoice no longer exists.");
            Guard(() => original.ApplyReturn(invoice.GrandTotal));
        }

        var series = invoice.Kind == InvoiceKind.Return ? DocumentSeries.Return : DocumentSeries.Invoice;
        var prefix = invoice.Kind == InvoiceKind.Return
            ? settings?.ReturnPrefix ?? FinanceSettings.DefaultReturnPrefix
            : settings?.InvoicePrefix ?? FinanceSettings.DefaultInvoicePrefix;
        var year = invoice.IssueDate.Year;
        var counter = await _db.Counters.SingleOrDefaultAsync(c => c.Series == series && c.Year == year, ct);
        if (counter is null)
        {
            counter = new DocumentCounter(series, year);
            _db.Counters.Add(counter);
        }

        var number = DocumentCounter.Format(prefix, year, counter.Next());
        Guard(() => invoice.Issue(number, now));

        if (!await _db.ClientBillings.AnyAsync(b => b.ClientId == invoice.ClientId, ct))
        {
            _db.ClientBillings.Add(new ClientBilling(invoice.ClientId, new BillingValues(
                invoice.BillingName, invoice.TaxNumber, invoice.TaxOffice, invoice.BillingAddress, invoice.BillingCity, invoice.BillingEmail)));
        }

        var eSettings = await _db.EInvoiceSetup.AsNoTracking().SingleOrDefaultAsync(ct);
        if (eSettings is { AutoSendOnIssue: true } && eSettings.MissingForSending().Count == 0 && !await _db.EDocuments.AnyAsync(d => d.InvoiceId == invoice.Id, ct))
        {
            _db.EDocuments.Add(new EDocument(invoice.Id, Guid.NewGuid(), now));
        }

        await _db.SaveChangesAsync(ct);
        return invoice;
    }

    private static void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (InvalidOperationException ex)
        {
            throw new BusinessRuleException(ex.Message);
        }
    }
}
