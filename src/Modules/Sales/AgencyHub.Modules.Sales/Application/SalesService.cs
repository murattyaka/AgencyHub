using AgencyHub.Infrastructure.Email;
using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Client.Contracts;
using AgencyHub.Modules.Crm.Contracts;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Sales.Domain;
using AgencyHub.Modules.Sales.Infrastructure;
using AgencyHub.SharedKernel.Errors;
using AgencyHub.SharedKernel.Pagination;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using AgencyHub.SharedKernel;

namespace AgencyHub.Modules.Sales.Application;

/// <summary>Catalog and quotes (F2). All queries run through the tenant filter; client/opportunity ids are validated via contracts.</summary>
internal sealed partial class SalesService
{
    private const int NumberAllocationAttempts = 10;

    private readonly SalesModuleDbContext _db;
    private readonly IClientDirectory _clients;
    private readonly IOpportunityDirectory _opportunities;
    private readonly IAgencyNameProvider _agencyName;
    private readonly IEmailSender _email;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SalesService> _logger;
    private readonly IValidator<ProductRequest> _productValidator;
    private readonly IValidator<QuoteRequest> _quoteValidator;
    private readonly IValidator<SendQuoteRequest> _sendValidator;
    private readonly IValidator<QuoteRejectRequest> _rejectValidator;
    private readonly IValidator<SalesSettingsRequest> _settingsValidator;
    private readonly IEnumerable<IAutomationEventPublisher> _automation;

    public SalesService(
        SalesModuleDbContext db,
        IClientDirectory clients,
        IOpportunityDirectory opportunities,
        IAgencyNameProvider agencyName,
        IEmailSender email,
        TimeProvider timeProvider,
        ILogger<SalesService> logger,
        IValidator<ProductRequest> productValidator,
        IValidator<QuoteRequest> quoteValidator,
        IValidator<SendQuoteRequest> sendValidator,
        IValidator<QuoteRejectRequest> rejectValidator,
        IValidator<SalesSettingsRequest> settingsValidator,
        IEnumerable<IAutomationEventPublisher> automation)
    {
        _db = db;
        _clients = clients;
        _opportunities = opportunities;
        _agencyName = agencyName;
        _email = email;
        _timeProvider = timeProvider;
        _logger = logger;
        _productValidator = productValidator;
        _quoteValidator = quoteValidator;
        _sendValidator = sendValidator;
        _rejectValidator = rejectValidator;
        _settingsValidator = settingsValidator;
        _automation = automation;
    }

    private DateTimeOffset Now => _timeProvider.GetUtcNow();

    /// <summary>Business dates follow Turkey time (UTC+3, no DST).</summary>
    private DateOnly Today => DateOnly.FromDateTime(Now.ToOffset(TimeSpan.FromHours(3)).DateTime);

    // ---- Settings ----------------------------------------------------------------------------------

    public async Task<SalesSettingsResponse> SettingsAsync(CancellationToken ct)
    {
        var s = await _db.Settings.AsNoTracking().SingleOrDefaultAsync(ct);
        return s is null
            ? new SalesSettingsResponse(SalesSettings.DefaultPrefix, SalesSettings.DefaultValidity, null)
            : new SalesSettingsResponse(s.QuotePrefix, s.ValidityDays, s.DefaultTerms);
    }

    public async Task<SalesSettingsResponse> UpdateSettingsAsync(SalesSettingsRequest request, CancellationToken ct)
    {
        await _settingsValidator.ValidateAndThrowAsync(request, ct);
        var s = await _db.Settings.SingleOrDefaultAsync(ct);
        if (s is null)
        {
            _db.Settings.Add(new SalesSettings(request.QuotePrefix, request.ValidityDays, request.DefaultTerms));
        }
        else
        {
            s.Update(request.QuotePrefix, request.ValidityDays, request.DefaultTerms);
        }

        await _db.SaveChangesAsync(ct);
        return await SettingsAsync(ct);
    }

    // ---- Catalog -----------------------------------------------------------------------------------

    public async Task<PagedResult<ProductResponse>> ProductsAsync(ProductListQuery query, CancellationToken ct)
    {
        var products = _db.Products.AsNoTracking();
        if (query.IncludeInactive != true)
        {
            products = products.Where(p => p.IsActive);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            products = products.Where(p => p.Name.Contains(term) || (p.Code != null && p.Code.Contains(term)));
        }

        var page = await products.OrderBy(p => p.Name).ThenBy(p => p.Id).ToPagedResultAsync(Paging(query.Page, query.PageSize), ct);
        return new PagedResult<ProductResponse>(page.Items.Select(ToResponse).ToList(), page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<ProductResponse> GetProductAsync(Guid id, CancellationToken ct) =>
        ToResponse(await _db.Products.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Product", id));

    public async Task<ProductResponse> CreateProductAsync(ProductRequest request, CancellationToken ct)
    {
        await _productValidator.ValidateAndThrowAsync(request, ct);
        await EnsureUniqueCodeAsync(request.Code, null, ct);
        var product = new Product(ToValues(request));
        _db.Products.Add(product);
        await _db.SaveChangesAsync(ct);
        return ToResponse(product);
    }

    public async Task<ProductResponse> UpdateProductAsync(Guid id, ProductRequest request, CancellationToken ct)
    {
        await _productValidator.ValidateAndThrowAsync(request, ct);
        var product = await _db.Products.SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Product", id);
        await EnsureUniqueCodeAsync(request.Code, id, ct);
        product.Update(ToValues(request));
        await _db.SaveChangesAsync(ct);
        return ToResponse(product);
    }

    /// <summary>A product used in a quote is kept (deactivate it instead); quote lines hold their own copy anyway.</summary>
    public async Task DeleteProductAsync(Guid id, CancellationToken ct)
    {
        var product = await _db.Products.SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Product", id);
        if (await _db.QuoteLines.AnyAsync(l => l.ProductId == id, ct))
        {
            throw new ConflictException("The product is used in quotes. Deactivate it instead of deleting it.");
        }

        _db.Products.Remove(product);
        await _db.SaveChangesAsync(ct);
    }

    // ---- Quotes: queries ---------------------------------------------------------------------------

    public async Task<PagedResult<QuoteListItem>> QuotesAsync(QuoteListQuery query, CancellationToken ct)
    {
        var quotes = _db.Quotes.AsNoTracking();
        if (query.Status is { } status)
        {
            quotes = quotes.Where(q => q.Status == status);
        }
        else if (query.IncludeSuperseded != true)
        {
            quotes = quotes.Where(q => q.Status != QuoteStatus.Superseded);
        }

        if (query.ClientId is { } client)
        {
            quotes = quotes.Where(q => q.ClientId == client);
        }

        if (query.OpportunityId is { } opportunity)
        {
            quotes = quotes.Where(q => q.OpportunityId == opportunity);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            quotes = quotes.Where(q => q.Title.Contains(term) || q.Number.Contains(term));
        }

        var page = await quotes.OrderByDescending(q => q.CreatedAtUtc).ThenBy(q => q.Id).ToPagedResultAsync(Paging(query.Page, query.PageSize), ct);
        var names = await ClientNamesAsync(page.Items.Select(q => q.ClientId), ct);
        var today = Today;
        return new PagedResult<QuoteListItem>(
            page.Items.Select(q => new QuoteListItem(q.Id, q.Number, q.Revision, q.DisplayNumber, q.Title, q.ClientId, names.GetValueOrDefault(q.ClientId),
                q.OpportunityId, q.Status, q.IsExpired(today), q.IssueDate, q.ValidUntil, q.Currency, q.NetTotal, q.GrandTotal, q.CreatedAtUtc, q.SentAtUtc, q.DecidedAtUtc)).ToList(),
            page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<QuoteResponse> GetQuoteAsync(Guid id, CancellationToken ct) =>
        await ToResponseAsync(await FindQuoteAsync(id, tracking: false, ct), ct);

    public async Task<SalesSummaryResponse> SummaryAsync(CancellationToken ct)
    {
        var today = Today;
        var soon = today.AddDays(7);
        var monthStart = new DateTimeOffset(Now.Year, Now.Month, 1, 0, 0, 0, TimeSpan.Zero);

        var drafts = await _db.Quotes.CountAsync(q => q.Status == QuoteStatus.Draft, ct);
        var open = await _db.Quotes.AsNoTracking().Where(q => q.Status == QuoteStatus.Sent)
            .Select(q => new { q.Currency, q.Subtotal, q.DiscountTotal, q.ValidUntil }).ToListAsync(ct);
        var decided = await _db.Quotes.AsNoTracking().Where(q => q.DecidedAtUtc >= monthStart && (q.Status == QuoteStatus.Accepted || q.Status == QuoteStatus.Rejected))
            .Select(q => new { q.Status, q.Currency, q.Subtotal, q.DiscountTotal }).ToListAsync(ct);
        var accepted = decided.Where(q => q.Status == QuoteStatus.Accepted).ToList();

        return new SalesSummaryResponse(
            drafts,
            open.Count(q => q.ValidUntil >= today),
            Totals(open.Where(q => q.ValidUntil >= today).Select(q => (q.Currency, q.Subtotal - q.DiscountTotal))),
            open.Count(q => q.ValidUntil >= today && q.ValidUntil <= soon),
            open.Count(q => q.ValidUntil < today),
            accepted.Count,
            Totals(accepted.Select(q => (q.Currency, q.Subtotal - q.DiscountTotal))),
            decided.Count - accepted.Count);
    }

    // ---- Quotes: commands --------------------------------------------------------------------------

    public async Task<QuoteResponse> CreateQuoteAsync(QuoteRequest request, CancellationToken ct)
    {
        await _quoteValidator.ValidateAndThrowAsync(request, ct);
        if (!await _clients.ExistsAsync(request.ClientId, ct))
        {
            throw new NotFoundException("Client", request.ClientId);
        }

        await EnsureOpportunityAsync(request.OpportunityId, request.ClientId, ct);
        await EnsureProductsAsync(request.Lines, ct);

        var settings = await SettingsAsync(ct);
        var header = ToHeader(request, settings);
        var number = await NextNumberAsync(settings.QuotePrefix, header.IssueDate.Year, ct);

        var quote = new Quote(number, 0, request.ClientId, header);
        quote.ReplaceLines(request.Lines.Select(ToValues).ToList());
        _db.Quotes.Add(quote);
        await _db.SaveChangesAsync(ct);
        return await ToResponseAsync(quote, ct);
    }

    /// <summary>Drafts only; the client of a quote is fixed (the number belongs to it).</summary>
    public async Task<QuoteResponse> UpdateQuoteAsync(Guid id, QuoteRequest request, CancellationToken ct)
    {
        await _quoteValidator.ValidateAndThrowAsync(request, ct);
        var quote = await FindQuoteAsync(id, tracking: true, ct);
        if (request.ClientId != quote.ClientId)
        {
            throw new BusinessRuleException("The client of a quote cannot be changed.");
        }

        await EnsureOpportunityAsync(request.OpportunityId, quote.ClientId, ct);
        await EnsureProductsAsync(request.Lines, ct);
        var settings = await SettingsAsync(ct);
        Guard(() =>
        {
            quote.SetHeader(ToHeader(request, settings));
            quote.ReplaceLines(request.Lines.Select(ToValues).ToList());
        });
        await _db.SaveChangesAsync(ct);
        return await ToResponseAsync(quote, ct);
    }

    /// <summary>
    /// Marks the quote as sent and, when asked, e-mails it. The status change is saved first; an e-mail failure is reported
    /// back (EmailSent = false) instead of rolling back, so the user can resend or send it manually.
    /// </summary>
    public async Task<SendQuoteResponse> SendQuoteAsync(Guid id, SendQuoteRequest request, CancellationToken ct)
    {
        await _sendValidator.ValidateAndThrowAsync(request, ct);
        var quote = await FindQuoteAsync(id, tracking: true, ct);
        var to = Money.Clean(request.To) ?? quote.RecipientEmail;
        if (request.SendEmail && to is null)
        {
            throw new BusinessRuleException("The quote has no recipient e-mail address.");
        }

        Guard(() => quote.MarkSent(Now));
        await _db.SaveChangesAsync(ct);
        await RecordMilestoneAsync(quote, QuoteMilestone.Sent, ct);

        var response = await ToResponseAsync(quote, ct);
        if (!request.SendEmail)
        {
            return new SendQuoteResponse(response, false, null);
        }

        var agency = response.AgencyName ?? ProductInfo.Name;
        var (html, text) = QuoteEmail.Render(agency, response, Money.Clean(request.Message));
        try
        {
            await _email.SendAsync(new EmailMessage([to!], QuoteEmail.Subject(agency, response), html, text), ct);
            return new SendQuoteResponse(response, true, null);
        }
        catch (Exception ex) when (EmailFailure.IsDeliveryFailure(ex))
        {
            LogEmailFailed(_logger, quote.Id, ex);
            return new SendQuoteResponse(response, false, "E-posta gönderilemedi.");
        }
    }

    public async Task<QuoteResponse> AcceptQuoteAsync(Guid id, DecisionRequest request, CancellationToken ct)
    {
        if (request.Note is { Length: > Quote.ReasonMaxLength })
        {
            throw new BusinessRuleException("The note is too long.");
        }

        var quote = await FindQuoteAsync(id, tracking: true, ct);
        Guard(() => quote.Accept(request.Note, Now));
        await _db.SaveChangesAsync(ct);
        await RecordMilestoneAsync(quote, QuoteMilestone.Accepted, ct);
        var response = await ToResponseAsync(quote, ct);
        await PublishAcceptedAsync(response, ct);
        return response;
    }

    private async Task PublishAcceptedAsync(QuoteResponse quote, CancellationToken ct)
    {
        var data = new Dictionary<string, string?>
        {
            ["quoteId"] = quote.Id.ToString(),
            ["quoteNumber"] = quote.DisplayNumber,
            ["quoteTitle"] = quote.Title,
            ["clientId"] = quote.ClientId.ToString(),
            ["clientName"] = quote.ClientName,
            ["opportunityId"] = quote.OpportunityId?.ToString(),
            ["netTotal"] = quote.NetTotal.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["grandTotal"] = quote.GrandTotal.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["currency"] = quote.Currency,
        };
        foreach (var publisher in _automation)
        {
            await publisher.PublishAsync(new AutomationEvent(AutomationEventTypes.QuoteAccepted, $"quote-accepted:{quote.Id}", data), ct);
        }
    }

    public async Task<QuoteResponse> RejectQuoteAsync(Guid id, QuoteRejectRequest request, CancellationToken ct)
    {
        await _rejectValidator.ValidateAndThrowAsync(request, ct);
        var quote = await FindQuoteAsync(id, tracking: true, ct);
        Guard(() => quote.Reject(request.Reason, Now));
        await _db.SaveChangesAsync(ct);
        await RecordMilestoneAsync(quote, QuoteMilestone.Rejected, ct);
        return await ToResponseAsync(quote, ct);
    }

    public async Task<QuoteResponse> ReviseQuoteAsync(Guid id, CancellationToken ct)
    {
        var quote = await FindQuoteAsync(id, tracking: true, ct);
        var settings = await SettingsAsync(ct);
        var today = Today;
        Quote revision = null!;
        Guard(() => revision = quote.CreateRevision(today, today.AddDays(settings.ValidityDays)));
        _db.Quotes.Add(revision);
        await _db.SaveChangesAsync(ct);
        return await ToResponseAsync(revision, ct);
    }

    /// <summary>Only drafts can be deleted; deleting a revision draft brings the previous revision back.</summary>
    public async Task DeleteQuoteAsync(Guid id, CancellationToken ct)
    {
        var quote = await FindQuoteAsync(id, tracking: true, ct);
        if (quote.Status != QuoteStatus.Draft)
        {
            throw new ConflictException("Only draft quotes can be deleted.");
        }

        if (quote.Revision > 0)
        {
            var previous = await _db.Quotes.SingleOrDefaultAsync(q => q.Number == quote.Number && q.Revision == quote.Revision - 1, ct);
            previous?.RestoreFromSuperseded();
        }

        _db.Quotes.Remove(quote);
        await _db.SaveChangesAsync(ct);
    }

    // ---- Helpers -----------------------------------------------------------------------------------

    private static PageRequest Paging(int? page, int? pageSize) => new() { Page = page ?? 1, PageSize = pageSize ?? PageRequest.DefaultPageSize };

    private static ProductValues ToValues(ProductRequest r) =>
        new(r.Name, r.Code, r.Description, r.Unit, r.UnitPrice, string.IsNullOrWhiteSpace(r.Currency) ? "TRY" : r.Currency, r.VatRate, r.Recurrence, r.IsActive);

    private static QuoteLineValues ToValues(QuoteLineRequest r) =>
        new(r.ProductId, r.Description, r.Quantity, r.Unit, r.UnitPrice, r.DiscountPercent ?? 0, r.VatRate, r.Recurrence);

    private QuoteHeader ToHeader(QuoteRequest r, SalesSettingsResponse settings)
    {
        var issue = r.IssueDate ?? Today;
        return new QuoteHeader(r.OpportunityId, r.Title, r.RecipientName, r.RecipientEmail,
            string.IsNullOrWhiteSpace(r.Currency) ? "TRY" : r.Currency, issue, r.ValidUntil ?? issue.AddDays(settings.ValidityDays),
            r.DiscountPercent ?? 0, r.Notes, r.Terms ?? settings.DefaultTerms);
    }

    internal static IReadOnlyList<CurrencyAmount> Totals(IEnumerable<(string Currency, decimal Amount)> items) =>
        items.GroupBy(i => i.Currency).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new CurrencyAmount(g.Key, g.Sum(i => i.Amount))).ToList();

    /// <summary>Domain invariants surface as 422 instead of 500.</summary>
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

    private async Task<Quote> FindQuoteAsync(Guid id, bool tracking, CancellationToken ct)
    {
        var quotes = _db.Quotes.Include(q => q.Lines).AsQueryable();
        return await (tracking ? quotes : quotes.AsNoTracking()).SingleOrDefaultAsync(q => q.Id == id, ct) ?? throw new NotFoundException("Quote", id);
    }

    private async Task EnsureUniqueCodeAsync(string? code, Guid? except, CancellationToken ct)
    {
        var clean = Money.Clean(code);
        if (clean is not null && await _db.Products.AnyAsync(p => p.Code == clean && p.Id != except, ct))
        {
            throw new ConflictException("Another product already uses this code.");
        }
    }

    private async Task EnsureOpportunityAsync(Guid? opportunityId, Guid clientId, CancellationToken ct)
    {
        if (opportunityId is not { } id)
        {
            return;
        }

        var opportunity = await _opportunities.FindAsync(id, ct) ?? throw new NotFoundException("Opportunity", id);
        if (opportunity.ClientId != clientId)
        {
            throw new BusinessRuleException("The opportunity belongs to another client.");
        }
    }

    private async Task EnsureProductsAsync(IReadOnlyList<QuoteLineRequest> lines, CancellationToken ct)
    {
        var ids = lines.Where(l => l.ProductId.HasValue).Select(l => l.ProductId!.Value).Distinct().ToList();
        if (ids.Count > 0 && await _db.Products.CountAsync(p => ids.Contains(p.Id), ct) != ids.Count)
        {
            throw new BusinessRuleException("A quote line refers to an unknown product.");
        }
    }

    /// <summary>
    /// Allocates the next number of the year with optimistic concurrency (row version + unique index); a concurrent
    /// request retries. A failed quote save after this leaves a gap, which is acceptable for quotes (not for invoices).
    /// </summary>
    private async Task<string> NextNumberAsync(string prefix, int year, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var counter = await _db.Counters.SingleOrDefaultAsync(c => c.Year == year, ct);
            if (counter is null)
            {
                counter = new QuoteCounter(year);
                _db.Counters.Add(counter);
            }

            var next = counter.Next();
            try
            {
                await _db.SaveChangesAsync(ct);
                return $"{prefix}-{year}-{next:D4}";
            }
            catch (DbUpdateException) when (attempt < NumberAllocationAttempts)
            {
                _db.Entry(counter).State = EntityState.Detached;
            }
        }
    }

    private async Task RecordMilestoneAsync(Quote quote, QuoteMilestone milestone, CancellationToken ct)
    {
        if (quote.OpportunityId is { } opportunityId)
        {
            await _opportunities.RecordQuoteAsync(opportunityId, milestone, quote.DisplayNumber, quote.NetTotal, quote.Currency, ct);
        }
    }

    private async Task<Dictionary<Guid, string>> ClientNamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return list.Count == 0 ? [] : (await _clients.GetSummariesAsync(list, ct)).ToDictionary(c => c.Id, c => c.Name);
    }

    private static ProductResponse ToResponse(Product p) =>
        new(p.Id, p.Name, p.Code, p.Description, p.Unit, p.UnitPrice, p.Currency, p.VatRate, p.Recurrence, p.IsActive);

    private async Task<QuoteResponse> ToResponseAsync(Quote q, CancellationToken ct)
    {
        var client = (await _clients.GetSummariesAsync([q.ClientId], ct)).SingleOrDefault();
        var opportunity = q.OpportunityId is { } oid ? await _opportunities.FindAsync(oid, ct) : null;
        var revisions = await _db.Quotes.AsNoTracking().Where(r => r.Number == q.Number).OrderBy(r => r.Revision)
            .Select(r => new { r.Id, r.Number, r.Revision, r.Status, r.CreatedAtUtc }).ToListAsync(ct);
        var lines = q.Lines.OrderBy(l => l.SortOrder).ToList();

        return new QuoteResponse(
            q.Id, q.Number, q.Revision, q.DisplayNumber, q.ClientId, client?.Name, q.OpportunityId, opportunity?.Title,
            q.Title, q.RecipientName, q.RecipientEmail, q.Currency, q.IssueDate, q.ValidUntil, q.DiscountPercent, q.Notes, q.Terms,
            q.Status, q.IsExpired(Today), q.Subtotal, q.DiscountTotal, q.NetTotal, q.VatTotal, q.GrandTotal,
            lines.GroupBy(l => l.VatRate).OrderBy(g => g.Key).Select(g => new VatBreakdown(g.Key, g.Sum(l => l.DiscountedAmount), g.Sum(l => l.VatAmount))).ToList(),
            lines.Where(l => l.Recurrence == Recurrence.Monthly).Sum(l => l.DiscountedAmount),
            lines.Where(l => l.Recurrence == Recurrence.Yearly).Sum(l => l.DiscountedAmount),
            lines.Select(l => new QuoteLineResponse(l.Id, l.SortOrder, l.ProductId, l.Description, l.Quantity, l.Unit, l.UnitPrice, l.DiscountPercent,
                l.VatRate, l.Recurrence, l.NetAmount, l.DiscountedAmount, l.VatAmount)).ToList(),
            revisions.Select(r => new QuoteRevisionInfo(r.Id, r.Revision == 0 ? r.Number : $"{r.Number}-R{r.Revision}", r.Status, r.CreatedAtUtc)).ToList(),
            await _agencyName.GetCurrentAgencyNameAsync(ct),
            q.CreatedAtUtc, q.SentAtUtc, q.DecidedAtUtc, q.DecisionNote);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Quote e-mail failed for quote {QuoteId}")]
    private static partial void LogEmailFailed(ILogger logger, Guid quoteId, Exception exception);
}

/// <summary>Blocks deleting a client that has quotes.</summary>
internal sealed class SalesClientReferenceCheck : IClientReferenceCheck
{
    private readonly SalesModuleDbContext _db;

    public SalesClientReferenceCheck(SalesModuleDbContext db)
    {
        _db = db;
    }

    public async Task<string?> FindBlockingReferenceAsync(Guid clientId, CancellationToken cancellationToken) =>
        await _db.Quotes.AnyAsync(q => q.ClientId == clientId, cancellationToken)
            ? "The client has quotes. Archive the client instead of deleting it."
            : null;
}
