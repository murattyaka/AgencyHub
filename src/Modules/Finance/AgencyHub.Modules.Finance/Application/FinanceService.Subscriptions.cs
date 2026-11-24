using AgencyHub.Modules.Finance.Domain;
using AgencyHub.SharedKernel.Errors;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AgencyHub.Modules.Finance.Application;

// ---- Contracts -------------------------------------------------------------------------------------

internal sealed record SubscriptionRequest(
    Guid ClientId,
    string Title,
    BillingPeriod Period,
    string? Currency,
    DateOnly StartDate,
    DateOnly? EndDate,
    decimal? DiscountPercent,
    bool AutoIssue,
    string? Notes,
    IReadOnlyList<InvoiceLineRequest> Lines);

/// <summary>Creates one subscription per billing period found among the quote's recurring lines.</summary>
internal sealed record SubscriptionFromQuoteRequest(DateOnly StartDate, bool AutoIssue);

internal sealed record EndSubscriptionRequest(DateOnly LastDay);

internal sealed record SubscriptionListQuery(SubscriptionStatus? Status, Guid? ClientId);

internal sealed record SubscriptionResponse(
    Guid Id,
    Guid ClientId,
    string? ClientName,
    Guid? QuoteId,
    string Title,
    BillingPeriod Period,
    string Currency,
    DateOnly StartDate,
    DateOnly? EndDate,
    decimal DiscountPercent,
    bool AutoIssue,
    string? Notes,
    SubscriptionStatus Status,
    DateOnly? NextInvoiceDate,
    DateOnly? LastInvoicedPeriodStart,
    string? LastError,
    decimal NetPerPeriod,
    decimal GrossPerPeriod,
    IReadOnlyList<InvoiceLineRequest> Lines,
    IReadOnlyList<LinkedDocument> Invoices);

internal sealed record AutomationStatusResponse(DateOnly? LastRunDate, DateTimeOffset? LastRunAtUtc, string? LastSummary, bool ClientRemindersEnabled, bool TeamDigestEnabled);

internal sealed class SubscriptionRequestValidator : AbstractValidator<SubscriptionRequest>
{
    public SubscriptionRequestValidator()
    {
        RuleFor(x => x.ClientId).NotEmpty();
        RuleFor(x => x.Title).NotEmpty().MaximumLength(Subscription.TitleMaxLength);
        RuleFor(x => x.Period).IsInEnum();
        RuleFor(x => x.Currency).Matches(Rules.CurrencyPattern).When(x => !string.IsNullOrWhiteSpace(x.Currency)).WithMessage(Rules.CurrencyMessage);
        RuleFor(x => x.EndDate).GreaterThanOrEqualTo(x => x.StartDate).When(x => x.EndDate.HasValue).WithMessage("The end date cannot be before the start date.");
        RuleFor(x => x.DiscountPercent).InclusiveBetween(0, 100).When(x => x.DiscountPercent.HasValue);
        RuleFor(x => x.Notes).MaximumLength(Invoice.NotesMaxLength);
        RuleFor(x => x.Lines).NotNull().Must(l => l.Count is > 0 and <= Subscription.MaxLines).WithMessage($"A subscription needs 1–{Subscription.MaxLines} lines.");
        RuleForEach(x => x.Lines).SetValidator(new InvoiceLineRequestValidator());
    }
}

// ---- Service ---------------------------------------------------------------------------------------

internal sealed partial class FinanceService
{
    public async Task<IReadOnlyList<SubscriptionResponse>> SubscriptionsAsync(SubscriptionListQuery query, CancellationToken ct)
    {
        var subscriptions = _db.Subscriptions.AsNoTracking().Include(s => s.Lines).AsQueryable();
        if (query.Status is { } status)
        {
            subscriptions = subscriptions.Where(s => s.Status == status);
        }

        if (query.ClientId is { } client)
        {
            subscriptions = subscriptions.Where(s => s.ClientId == client);
        }

        var list = await subscriptions.OrderBy(s => s.Status).ThenBy(s => s.NextInvoiceDate).Take(500).ToListAsync(ct);
        var names = await ClientNamesAsync(list.Select(s => s.ClientId), ct);
        return list.Select(s => ToResponse(s, names.GetValueOrDefault(s.ClientId), [])).ToList();
    }

    public async Task<SubscriptionResponse> GetSubscriptionAsync(Guid id, CancellationToken ct)
    {
        var s = await FindSubscriptionAsync(id, tracking: false, ct);
        return await ToResponseAsync(s, ct);
    }

    public async Task<SubscriptionResponse> CreateSubscriptionAsync(SubscriptionRequest request, CancellationToken ct)
    {
        await ValidateAsync(request, ct);
        if (!await _clients.ExistsAsync(request.ClientId, ct))
        {
            throw new NotFoundException("Client", request.ClientId);
        }

        Subscription subscription = null!;
        Guard(() =>
        {
            subscription = new Subscription(request.ClientId, ToValues(request));
            subscription.ReplaceLines(request.Lines.Select(ToValues).ToList());
        });
        _db.Subscriptions.Add(subscription);
        await _db.SaveChangesAsync(ct);
        return await ToResponseAsync(subscription, ct);
    }

    /// <summary>The client is fixed; start, period and currency are fixed after the first invoice.</summary>
    public async Task<SubscriptionResponse> UpdateSubscriptionAsync(Guid id, SubscriptionRequest request, CancellationToken ct)
    {
        await ValidateAsync(request, ct);
        var subscription = await FindSubscriptionAsync(id, tracking: true, ct);
        if (request.ClientId != subscription.ClientId)
        {
            throw new BusinessRuleException("The client of a subscription cannot be changed.");
        }

        Guard(() =>
        {
            subscription.Update(ToValues(request));
            subscription.ReplaceLines(request.Lines.Select(ToValues).ToList());
        });
        await _db.SaveChangesAsync(ct);
        return await ToResponseAsync(subscription, ct);
    }

    public async Task<IReadOnlyList<SubscriptionResponse>> CreateSubscriptionsFromQuoteAsync(Guid quoteId, SubscriptionFromQuoteRequest request, CancellationToken ct)
    {
        var quote = await _quotes.FindForInvoiceAsync(quoteId, ct) ?? throw new NotFoundException("Quote", quoteId);
        if (!quote.IsAccepted)
        {
            throw new BusinessRuleException("Only accepted quotes can start subscriptions.");
        }

        var groups = quote.Lines.Where(l => l.Recurrence is "Monthly" or "Yearly").GroupBy(l => l.Recurrence).ToList();
        if (groups.Count == 0)
        {
            throw new BusinessRuleException("The quote has no monthly or yearly lines.");
        }

        var created = new List<Subscription>();
        foreach (var group in groups)
        {
            var period = group.Key == "Yearly" ? BillingPeriod.Yearly : BillingPeriod.Monthly;
            var subscription = new Subscription(quote.ClientId,
                new SubscriptionValues($"{quote.Title} ({(period == BillingPeriod.Monthly ? "aylık" : "yıllık")})", period, quote.Currency, request.StartDate, null,
                    quote.DiscountPercent, request.AutoIssue, $"Teklif: {quote.DisplayNumber}"),
                quote.Id);
            subscription.ReplaceLines(group.Select(l => new InvoiceLineValues(l.ProductId, l.Description, l.Quantity,
                Enum.TryParse<InvoiceUnit>(l.Unit, out var unit) ? unit : InvoiceUnit.Piece, l.UnitPrice, l.DiscountPercent, l.VatRate)).ToList());
            _db.Subscriptions.Add(subscription);
            created.Add(subscription);
        }

        await _db.SaveChangesAsync(ct);
        var name = (await ClientNamesAsync([quote.ClientId], ct)).GetValueOrDefault(quote.ClientId);
        return created.Select(s => ToResponse(s, name, [])).ToList();
    }

    public Task<SubscriptionResponse> PauseSubscriptionAsync(Guid id, CancellationToken ct) => ChangeSubscriptionAsync(id, s => s.Pause(), ct);

    public Task<SubscriptionResponse> ResumeSubscriptionAsync(Guid id, CancellationToken ct) => ChangeSubscriptionAsync(id, s => s.Resume(Today), ct);

    public Task<SubscriptionResponse> EndSubscriptionAsync(Guid id, EndSubscriptionRequest request, CancellationToken ct) => ChangeSubscriptionAsync(id, s => s.End(request.LastDay), ct);

    public async Task DeleteSubscriptionAsync(Guid id, CancellationToken ct)
    {
        var subscription = await FindSubscriptionAsync(id, tracking: true, ct);
        if (await _db.Invoices.AnyAsync(i => i.SubscriptionId == id, ct))
        {
            throw new ConflictException("The subscription has invoices. End it instead of deleting it.");
        }

        _db.Subscriptions.Remove(subscription);
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>Invoices the current due period right away (instead of waiting for the daily run).</summary>
    public async Task<InvoiceResponse> InvoiceSubscriptionNowAsync(Guid id, CancellationToken ct)
    {
        var subscription = await FindSubscriptionAsync(id, tracking: false, ct);
        var result = await _billing.InvoiceNextPeriodAsync(id, Today, ct);
        return result switch
        {
            { InvoiceId: { } invoiceId } => await GetInvoiceAsync(invoiceId, ct),
            { Outcome: SubscriptionRunOutcome.Failed } => throw new BusinessRuleException(result.Error ?? "The invoice could not be created."),
            _ => throw new BusinessRuleException(subscription.NextInvoiceDate is { } next
                ? $"Nothing to invoice yet; the next period starts on {next:dd.MM.yyyy}."
                : "The subscription has no period left to invoice."),
        };
    }

    public async Task<AutomationStatusResponse> AutomationStatusAsync(CancellationToken ct)
    {
        var state = await _db.AutomationStates.AsNoTracking().SingleOrDefaultAsync(ct);
        var settings = await _db.Settings.AsNoTracking().SingleOrDefaultAsync(ct);
        return new AutomationStatusResponse(state?.LastRunDate, state?.LastRunAtUtc, state?.LastSummary, settings?.ClientRemindersEnabled ?? false, settings?.TeamDigestEnabled ?? true);
    }

    /// <summary>Runs today's automation for the current agency now (idempotent; the Worker then skips today).</summary>
    public async Task<AutomationStatusResponse> RunAutomationAsync(CancellationToken ct)
    {
        await _validators.GetRequiredService<FinanceAutomation>().RunAsync(ct);
        return await AutomationStatusAsync(ct);
    }

    // ---- Helpers -----------------------------------------------------------------------------------

    private async Task<SubscriptionResponse> ChangeSubscriptionAsync(Guid id, Action<Subscription> change, CancellationToken ct)
    {
        var subscription = await FindSubscriptionAsync(id, tracking: true, ct);
        Guard(() => change(subscription));
        await _db.SaveChangesAsync(ct);
        return await ToResponseAsync(subscription, ct);
    }

    private async Task<Subscription> FindSubscriptionAsync(Guid id, bool tracking, CancellationToken ct)
    {
        var query = _db.Subscriptions.Include(s => s.Lines).AsQueryable();
        return await (tracking ? query : query.AsNoTracking()).SingleOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Subscription", id);
    }

    private static SubscriptionValues ToValues(SubscriptionRequest r) =>
        new(r.Title, r.Period, Money.Currency(r.Currency), r.StartDate, r.EndDate, r.DiscountPercent ?? 0, r.AutoIssue, r.Notes);

    private async Task<SubscriptionResponse> ToResponseAsync(Subscription s, CancellationToken ct)
    {
        var name = (await ClientNamesAsync([s.ClientId], ct)).GetValueOrDefault(s.ClientId);
        var invoices = (await _db.Invoices.AsNoTracking().Where(i => i.SubscriptionId == s.Id).OrderByDescending(i => i.PeriodStart).Take(60)
                .Select(i => new { i.Id, i.Number, i.PeriodStart, i.IssueDate, i.GrandTotal, i.Status }).ToListAsync(ct))
            .Select(i => new LinkedDocument(i.Id, i.Number, "Invoice", i.PeriodStart ?? i.IssueDate, i.GrandTotal, i.Status.ToString())).ToList();
        return ToResponse(s, name, invoices);
    }

    private static SubscriptionResponse ToResponse(Subscription s, string? clientName, IReadOnlyList<LinkedDocument> invoices)
    {
        decimal net = 0, gross = 0;
        foreach (var l in s.Lines)
        {
            var lineNet = Money.Round(l.Quantity * l.UnitPrice * (1 - (l.DiscountPercent / 100m)));
            var discounted = Money.Round(lineNet * (1 - (s.DiscountPercent / 100m)));
            net += discounted;
            gross += discounted + Money.Round(discounted * l.VatRate / 100m);
        }

        return new SubscriptionResponse(s.Id, s.ClientId, clientName, s.QuoteId, s.Title, s.Period, s.Currency, s.StartDate, s.EndDate, s.DiscountPercent, s.AutoIssue,
            s.Notes, s.Status, s.NextInvoiceDate, s.LastInvoicedPeriodStart, s.LastError, net, gross,
            s.Lines.OrderBy(l => l.SortOrder).Select(l => new InvoiceLineRequest(l.ProductId, l.Description, l.Quantity, l.Unit, l.UnitPrice, l.DiscountPercent, l.VatRate)).ToList(),
            invoices);
    }
}
