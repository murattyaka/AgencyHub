using System.Globalization;
using AgencyHub.Modules.Client.Contracts;
using AgencyHub.Modules.Finance.Domain;
using AgencyHub.Modules.Finance.Infrastructure;
using AgencyHub.SharedKernel.Errors;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Finance.Application;

internal enum SubscriptionRunOutcome
{
    NothingDue = 1,
    DraftCreated = 2,
    Issued = 3,
    Failed = 4,
}

internal sealed record SubscriptionRunResult(SubscriptionRunOutcome Outcome, Guid? InvoiceId, string? Error);

/// <summary>
/// Creates the invoice of the next due period of a subscription (tenant scope set by the caller). The invoice and the
/// subscription's move to the next period are saved together, and a unique (subscription, period) index makes a
/// concurrent second run fail instead of billing twice. Used by the daily automation and the "invoice now" action.
/// </summary>
internal sealed class SubscriptionBilling
{
    private readonly FinanceModuleDbContext _db;
    private readonly IClientDirectory _clients;
    private readonly InvoiceIssuer _issuer;
    private readonly TimeProvider _timeProvider;

    public SubscriptionBilling(FinanceModuleDbContext db, IClientDirectory clients, InvoiceIssuer issuer, TimeProvider timeProvider)
    {
        _db = db;
        _clients = clients;
        _issuer = issuer;
        _timeProvider = timeProvider;
    }

    public async Task<SubscriptionRunResult> InvoiceNextPeriodAsync(Guid subscriptionId, DateOnly today, CancellationToken ct)
    {
        var subscription = await _db.Subscriptions.Include(s => s.Lines).SingleOrDefaultAsync(s => s.Id == subscriptionId, ct);
        if (subscription is null || !subscription.IsDue(today))
        {
            return new SubscriptionRunResult(SubscriptionRunOutcome.NothingDue, null, null);
        }

        var (start, end) = subscription.PeriodAt(subscription.NextInvoiceDate!.Value);
        var settings = await _db.Settings.AsNoTracking().SingleOrDefaultAsync(ct);
        var billing = await BillingAsync(subscription.ClientId, ct);
        if (billing is null)
        {
            return await FailAsync(subscription, "The client no longer exists.", ct);
        }

        decimal rate = 1m;
        if (subscription.Currency != Money.BaseCurrency)
        {
            var suggested = await SuggestRateAsync(_db, subscription.Currency, today, settings?.RateKind ?? RateKind.ForexSelling, ct);
            if (suggested is not { } r)
            {
                return await FailAsync(subscription, $"No TCMB rate for {subscription.Currency}; the invoice will be created when a rate is available.", ct);
            }

            rate = r;
        }

        var period = string.Create(CultureInfo.InvariantCulture, $"{start:dd.MM.yyyy} – {end:dd.MM.yyyy}");
        var notes = $"Abonelik: {subscription.Title} · Dönem {period}" + (subscription.Notes is { } n ? Environment.NewLine + n : string.Empty);
        var header = new InvoiceHeader(billing, subscription.Currency, rate, today, today.AddDays(settings?.PaymentTermDays ?? FinanceSettings.DefaultPaymentTermDays),
            subscription.DiscountPercent, notes.Length <= Invoice.NotesMaxLength ? notes : notes[..Invoice.NotesMaxLength]);

        var invoice = new Invoice(InvoiceKind.Sales, subscription.ClientId, header);
        invoice.ReplaceLines(subscription.Lines.OrderBy(l => l.SortOrder).Select(l => l.ToValues()).ToList());
        invoice.LinkToSubscription(subscription.Id, start, end);
        subscription.MarkInvoiced(start);
        _db.Invoices.Add(invoice);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            _db.ChangeTracker.Clear(); // the period was billed concurrently
            return new SubscriptionRunResult(SubscriptionRunOutcome.NothingDue, null, null);
        }

        if (!subscription.AutoIssue)
        {
            return new SubscriptionRunResult(SubscriptionRunOutcome.DraftCreated, invoice.Id, null);
        }

        try
        {
            await _issuer.IssueAsync(invoice.Id, ct);
            return new SubscriptionRunResult(SubscriptionRunOutcome.Issued, invoice.Id, null);
        }
        catch (BusinessRuleException ex)
        {
            // Left as a draft for a person to fix (e.g. missing billing name); the period is not billed twice.
            _db.ChangeTracker.Clear();
            var fresh = await _db.Subscriptions.SingleAsync(s => s.Id == subscriptionId, ct);
            fresh.RecordError("Draft created but not issued: " + ex.Message);
            await _db.SaveChangesAsync(ct);
            return new SubscriptionRunResult(SubscriptionRunOutcome.DraftCreated, invoice.Id, ex.Message);
        }
    }

    /// <summary>TCMB rate for a document date: the latest bulletin before it (or the same day when none earlier).</summary>
    internal static async Task<decimal?> SuggestRateAsync(FinanceModuleDbContext db, string currency, DateOnly date, RateKind kind, CancellationToken ct)
    {
        var rate = await db.ExchangeRates.AsNoTracking().Where(r => r.Currency == currency && r.Date < date).OrderByDescending(r => r.Date).FirstOrDefaultAsync(ct)
            ?? await db.ExchangeRates.AsNoTracking().Where(r => r.Currency == currency && r.Date <= date).OrderByDescending(r => r.Date).FirstOrDefaultAsync(ct);
        return rate?.Value(kind) is > 0 ? rate.Value(kind) : null;
    }

    private async Task<BillingValues?> BillingAsync(Guid clientId, CancellationToken ct)
    {
        var saved = await _db.ClientBillings.AsNoTracking().SingleOrDefaultAsync(b => b.ClientId == clientId, ct);
        if (saved is not null)
        {
            return new BillingValues(saved.LegalName, saved.TaxNumber, saved.TaxOffice, saved.Address, saved.City, saved.Email);
        }

        var client = (await _clients.GetSummariesAsync([clientId], ct)).SingleOrDefault();
        return client is null ? null : new BillingValues(client.Name, null, null, null, null, client.ContactEmail);
    }

    private async Task<SubscriptionRunResult> FailAsync(Subscription subscription, string error, CancellationToken ct)
    {
        subscription.RecordError(error);
        await _db.SaveChangesAsync(ct);
        return new SubscriptionRunResult(SubscriptionRunOutcome.Failed, null, error);
    }
}
