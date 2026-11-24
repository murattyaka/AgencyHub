using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Client.Contracts;
using AgencyHub.Modules.Finance.Domain;
using AgencyHub.Modules.Finance.Infrastructure;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Sales.Contracts;
using AgencyHub.SharedKernel.Errors;
using AgencyHub.SharedKernel.Pagination;
using FluentValidation;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Finance.Application;

/// <summary>
/// Invoices, accounts, payments and expenses (F3). All queries run through the tenant filter; client and quote ids are
/// validated via contracts. Documents that carry a number are never deleted, only cancelled.
/// </summary>
internal sealed partial class FinanceService
{
    private const int ConflictAttempts = 10;

    private readonly FinanceModuleDbContext _db;
    private readonly IClientDirectory _clients;
    private readonly IQuoteDirectory _quotes;
    private readonly IAgencyNameProvider _agencyName;
    private readonly TimeProvider _timeProvider;
    private readonly IServiceProvider _validators;
    private readonly IDataProtectionProvider _dataProtection;
    private readonly InvoiceIssuer _issuer;
    private readonly SubscriptionBilling _billing;

    public FinanceService(
        FinanceModuleDbContext db,
        IClientDirectory clients,
        IQuoteDirectory quotes,
        IAgencyNameProvider agencyName,
        TimeProvider timeProvider,
        IServiceProvider validators,
        IDataProtectionProvider dataProtection,
        InvoiceIssuer issuer,
        SubscriptionBilling billing)
    {
        _db = db;
        _dataProtection = dataProtection;
        _issuer = issuer;
        _billing = billing;
        _clients = clients;
        _quotes = quotes;
        _agencyName = agencyName;
        _timeProvider = timeProvider;
        _validators = validators;
    }

    private DateTimeOffset Now => _timeProvider.GetUtcNow();

    /// <summary>Business dates follow Turkey time (UTC+3, no DST).</summary>
    private DateOnly Today => DateOnly.FromDateTime(Now.ToOffset(TimeSpan.FromHours(3)).DateTime);

    // ---- Settings ----------------------------------------------------------------------------------

    public async Task<FinanceSettingsResponse> SettingsAsync(CancellationToken ct)
    {
        var s = await _db.Settings.AsNoTracking().SingleOrDefaultAsync(ct);
        return s is null
            ? new FinanceSettingsResponse(FinanceSettings.DefaultInvoicePrefix, FinanceSettings.DefaultReturnPrefix, FinanceSettings.DefaultReceiptPrefix, FinanceSettings.DefaultPaymentTermDays, RateKind.ForexSelling, null)
            : new FinanceSettingsResponse(s.InvoicePrefix, s.ReturnPrefix, s.ReceiptPrefix, s.PaymentTermDays, s.RateKind, s.InvoiceNotes, s.ClientRemindersEnabled, s.TeamDigestEnabled);
    }

    public async Task<FinanceSettingsResponse> UpdateSettingsAsync(FinanceSettingsRequest request, CancellationToken ct)
    {
        await ValidateAsync(request, ct);
        var values = new FinanceSettingsValues(request.InvoicePrefix, request.ReturnPrefix, request.ReceiptPrefix, request.PaymentTermDays, request.RateKind, request.InvoiceNotes);
        var s = await _db.Settings.SingleOrDefaultAsync(ct);
        if (s is null)
        {
            s = new FinanceSettings(values);
            _db.Settings.Add(s);
        }
        else
        {
            s.Update(values);
        }

        s.SetAutomation(request.ClientRemindersEnabled ?? s.ClientRemindersEnabled, request.TeamDigestEnabled ?? s.TeamDigestEnabled);
        await _db.SaveChangesAsync(ct);
        return await SettingsAsync(ct);
    }

    // ---- Exchange rates ----------------------------------------------------------------------------

    /// <summary>
    /// Rates for a document date: the latest TCMB bulletin before that date (the bulletin of day D applies to D+1),
    /// or the same day's bulletin when no earlier one exists.
    /// </summary>
    public async Task<IReadOnlyList<RateResponse>> RatesAsync(DateOnly? date, CancellationToken ct)
    {
        var day = date ?? Today;
        var kind = (await SettingsAsync(ct)).RateKind;
        var bulletin = await _db.ExchangeRates.Where(r => r.Date < day).MaxAsync(r => (DateOnly?)r.Date, ct)
            ?? await _db.ExchangeRates.Where(r => r.Date <= day).MaxAsync(r => (DateOnly?)r.Date, ct);
        if (bulletin is null)
        {
            return [];
        }

        var rates = await _db.ExchangeRates.AsNoTracking().Where(r => r.Date == bulletin).OrderBy(r => r.Currency).ToListAsync(ct);
        return rates.Select(r => new RateResponse(r.Currency, r.Date, r.ForexBuying, r.ForexSelling, r.Value(kind))).ToList();
    }

    private async Task<decimal> ResolveRateAsync(string currency, decimal? provided, DateOnly date, CancellationToken ct)
    {
        if (currency == Money.BaseCurrency)
        {
            return 1m;
        }

        if (provided is > 0)
        {
            return provided.Value;
        }

        var rate = (await RatesAsync(date, ct)).FirstOrDefault(r => r.Currency == currency);
        return rate?.Suggested is > 0
            ? rate.Suggested
            : throw new BusinessRuleException($"No TCMB rate is available for {currency}. Enter the exchange rate manually.");
    }

    // ---- Client billing ----------------------------------------------------------------------------

    public async Task<BillingResponse> BillingAsync(Guid clientId, CancellationToken ct)
    {
        var client = (await _clients.GetSummariesAsync([clientId], ct)).SingleOrDefault() ?? throw new NotFoundException("Client", clientId);
        var b = await _db.ClientBillings.AsNoTracking().SingleOrDefaultAsync(x => x.ClientId == clientId, ct);
        return b is null
            ? new BillingResponse(clientId, client.Name, client.Name, null, null, null, null, client.ContactEmail, false)
            : new BillingResponse(clientId, client.Name, b.LegalName, b.TaxNumber, b.TaxOffice, b.Address, b.City, b.Email, true, b.RemindersDisabled);
    }

    public async Task<BillingResponse> UpdateBillingAsync(Guid clientId, BillingRequest request, CancellationToken ct)
    {
        await ValidateAsync(request, ct);
        if (!await _clients.ExistsAsync(clientId, ct))
        {
            throw new NotFoundException("Client", clientId);
        }

        var values = ToValues(request);
        var b = await _db.ClientBillings.SingleOrDefaultAsync(x => x.ClientId == clientId, ct);
        if (b is null)
        {
            b = new ClientBilling(clientId, values);
            _db.ClientBillings.Add(b);
        }
        else
        {
            b.Update(values);
        }

        if (request.RemindersDisabled is { } disabled)
        {
            b.SetRemindersDisabled(disabled);
        }

        await _db.SaveChangesAsync(ct);
        return await BillingAsync(clientId, ct);
    }

    // ---- Accounts ----------------------------------------------------------------------------------

    public async Task<IReadOnlyList<AccountResponse>> AccountsAsync(bool includeInactive, CancellationToken ct)
    {
        var accounts = await _db.Accounts.AsNoTracking().Where(a => includeInactive || a.IsActive).OrderBy(a => a.Name).ToListAsync(ct);
        var movements = await AccountMovementsAsync(ct);
        var used = (await _db.Payments.Select(p => p.AccountId).Distinct().ToListAsync(ct))
            .Concat(await _db.Payments.Where(p => p.TargetAccountId != null).Select(p => p.TargetAccountId!.Value).Distinct().ToListAsync(ct))
            .ToHashSet();
        return accounts.Select(a => ToResponse(a, movements.GetValueOrDefault(a.Id), used.Contains(a.Id))).ToList();
    }

    public async Task<AccountResponse> CreateAccountAsync(AccountRequest request, CancellationToken ct)
    {
        await ValidateAsync(request, ct);
        var account = new FinanceAccount(request.Name, request.Type, Money.Currency(request.Currency), request.Iban, request.OpeningBalance);
        _db.Accounts.Add(account);
        await _db.SaveChangesAsync(ct);
        return ToResponse(account, 0, false);
    }

    /// <summary>The currency of an account is fixed (its payments are in that currency).</summary>
    public async Task<AccountResponse> UpdateAccountAsync(Guid id, AccountRequest request, CancellationToken ct)
    {
        await ValidateAsync(request, ct);
        var account = await _db.Accounts.SingleOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Account", id);
        if (!string.IsNullOrWhiteSpace(request.Currency) && Money.Currency(request.Currency) != account.Currency)
        {
            throw new BusinessRuleException("The currency of an account cannot be changed.");
        }

        account.Update(request.Name, request.Type, request.Iban, request.OpeningBalance, request.IsActive);
        await _db.SaveChangesAsync(ct);
        return (await AccountsAsync(true, ct)).Single(a => a.Id == id);
    }

    public async Task DeleteAccountAsync(Guid id, CancellationToken ct)
    {
        var account = await _db.Accounts.SingleOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Account", id);
        if (await _db.Payments.AnyAsync(p => p.AccountId == id || p.TargetAccountId == id, ct))
        {
            throw new ConflictException("The account has transactions. Deactivate it instead of deleting it.");
        }

        _db.Accounts.Remove(account);
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>Account ledger with a running balance (opening balance first).</summary>
    public async Task<IReadOnlyList<AccountTransaction>> AccountTransactionsAsync(Guid id, CancellationToken ct)
    {
        var account = await _db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Account", id);
        var payments = await _db.Payments.AsNoTracking()
            .Where(p => p.Status == PaymentStatus.Active && (p.AccountId == id || p.TargetAccountId == id))
            .OrderBy(p => p.Date).ThenBy(p => p.CreatedAtUtc).ToListAsync(ct);
        var names = await PartyNamesAsync(payments, ct);

        var balance = account.OpeningBalance;
        var rows = new List<AccountTransaction>(payments.Count);
        foreach (var p in payments)
        {
            var incoming = p.Kind == PaymentKind.ClientCollection || (p.Kind == PaymentKind.Transfer && p.TargetAccountId == id);
            balance += incoming ? p.Amount : -p.Amount;
            rows.Add(new AccountTransaction(p.Id, p.Date, p.Kind, p.Number, Counterparty(p, names, id), p.Description, incoming ? p.Amount : 0, incoming ? 0 : p.Amount, balance));
        }

        return rows;
    }

    // ---- Suppliers ---------------------------------------------------------------------------------

    public async Task<IReadOnlyList<SupplierResponse>> SuppliersAsync(bool includeInactive, string? search, CancellationToken ct)
    {
        var suppliers = _db.Suppliers.AsNoTracking().Where(s => includeInactive || s.IsActive);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            suppliers = suppliers.Where(s => s.Name.Contains(term) || (s.TaxNumber != null && s.TaxNumber.Contains(term)));
        }

        var list = await suppliers.OrderBy(s => s.Name).Take(500).ToListAsync(ct);
        var balances = await SupplierBalancesAsync(ct);
        return list.Select(s => ToResponse(s, balances.Where(b => b.Id == s.Id).Select(b => new CurrencyAmount(b.Currency, b.Balance)).ToList())).ToList();
    }

    public async Task<SupplierResponse> CreateSupplierAsync(SupplierRequest request, CancellationToken ct)
    {
        await ValidateAsync(request, ct);
        var supplier = new Supplier(ToValues(request));
        _db.Suppliers.Add(supplier);
        await _db.SaveChangesAsync(ct);
        return ToResponse(supplier, []);
    }

    public async Task<SupplierResponse> UpdateSupplierAsync(Guid id, SupplierRequest request, CancellationToken ct)
    {
        await ValidateAsync(request, ct);
        var supplier = await _db.Suppliers.SingleOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Supplier", id);
        supplier.Update(ToValues(request));
        await _db.SaveChangesAsync(ct);
        return (await SuppliersAsync(true, null, ct)).Single(s => s.Id == id);
    }

    public async Task DeleteSupplierAsync(Guid id, CancellationToken ct)
    {
        var supplier = await _db.Suppliers.SingleOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Supplier", id);
        if (await _db.Expenses.AnyAsync(e => e.SupplierId == id, ct) || await _db.Payments.AnyAsync(p => p.SupplierId == id, ct))
        {
            throw new ConflictException("The supplier has expenses or payments. Deactivate it instead of deleting it.");
        }

        _db.Suppliers.Remove(supplier);
        await _db.SaveChangesAsync(ct);
    }

    // ---- Expense categories ------------------------------------------------------------------------

    /// <summary>A new agency gets the default categories on first use.</summary>
    public async Task<IReadOnlyList<CategoryResponse>> CategoriesAsync(CancellationToken ct)
    {
        if (!await _db.Categories.AnyAsync(ct))
        {
            _db.Categories.AddRange(ExpenseCategory.Defaults.Select(n => new ExpenseCategory(n)));
            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                _db.ChangeTracker.Clear(); // a concurrent request seeded them first
            }
        }

        var counts = await _db.Expenses.GroupBy(e => e.CategoryId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return (await _db.Categories.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct))
            .Select(c => new CategoryResponse(c.Id, c.Name, c.IsActive, counts.GetValueOrDefault(c.Id))).ToList();
    }

    public async Task<CategoryResponse> CreateCategoryAsync(CategoryRequest request, CancellationToken ct)
    {
        await ValidateAsync(request, ct);
        await EnsureUniqueCategoryAsync(request.Name, null, ct);
        var category = new ExpenseCategory(request.Name);
        category.Rename(request.Name, request.IsActive);
        _db.Categories.Add(category);
        await _db.SaveChangesAsync(ct);
        return new CategoryResponse(category.Id, category.Name, category.IsActive, 0);
    }

    public async Task<CategoryResponse> UpdateCategoryAsync(Guid id, CategoryRequest request, CancellationToken ct)
    {
        await ValidateAsync(request, ct);
        var category = await _db.Categories.SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Category", id);
        await EnsureUniqueCategoryAsync(request.Name, id, ct);
        category.Rename(request.Name, request.IsActive);
        await _db.SaveChangesAsync(ct);
        return new CategoryResponse(category.Id, category.Name, category.IsActive, await _db.Expenses.CountAsync(e => e.CategoryId == id, ct));
    }

    public async Task DeleteCategoryAsync(Guid id, CancellationToken ct)
    {
        var category = await _db.Categories.SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Category", id);
        if (await _db.Expenses.AnyAsync(e => e.CategoryId == id, ct))
        {
            throw new ConflictException("The category is used by expenses. Deactivate it instead of deleting it.");
        }

        _db.Categories.Remove(category);
        await _db.SaveChangesAsync(ct);
    }

    // ---- Shared helpers ----------------------------------------------------------------------------

    private async Task ValidateAsync<T>(T request, CancellationToken ct)
    {
        var validator = (IValidator<T>?)_validators.GetService(typeof(IValidator<T>)) ?? throw new InvalidOperationException($"No validator for {typeof(T).Name}.");
        await validator.ValidateAndThrowAsync(request, ct);
    }

    private static PageRequest Paging(int? page, int? pageSize) => new() { Page = page ?? 1, PageSize = pageSize ?? PageRequest.DefaultPageSize };

    internal static IReadOnlyList<CurrencyAmount> Totals(IEnumerable<(string Currency, decimal Amount)> items) =>
        items.GroupBy(i => i.Currency).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new CurrencyAmount(g.Key, g.Sum(i => i.Amount))).Where(c => c.Amount != 0).ToList();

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

    /// <summary>
    /// Runs a load-change-save unit again when a concurrent request changed the same rows (row versions on counters,
    /// invoices and expenses) or took the same number. The tracker is cleared so every attempt reloads fresh data.
    /// </summary>
    private async Task<T> WithRetryAsync<T>(Func<Task<T>> operation)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await operation();
            }
            catch (DbUpdateException) when (attempt < ConflictAttempts)
            {
                _db.ChangeTracker.Clear();
            }
        }
    }

    /// <summary>Takes the next number of a series; saved together with the document by the caller.</summary>
    private async Task<string> NextNumberAsync(DocumentSeries series, string prefix, int year, CancellationToken ct)
    {
        var counter = await _db.Counters.SingleOrDefaultAsync(c => c.Series == series && c.Year == year, ct);
        if (counter is null)
        {
            counter = new DocumentCounter(series, year);
            _db.Counters.Add(counter);
        }

        return DocumentCounter.Format(prefix, year, counter.Next());
    }

    private async Task<Dictionary<Guid, string>> ClientNamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return list.Count == 0 ? [] : (await _clients.GetSummariesAsync(list, ct)).ToDictionary(c => c.Id, c => c.Name);
    }

    private async Task<Dictionary<Guid, string>> SupplierNamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return list.Count == 0 ? [] : await _db.Suppliers.AsNoTracking().Where(s => list.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
    }

    private async Task<Dictionary<Guid, string>> AccountNamesAsync(CancellationToken ct) =>
        await _db.Accounts.AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Name, ct);

    /// <summary>Client, supplier and account names used by a set of payments (one dictionary, ids never collide).</summary>
    private async Task<Dictionary<Guid, string>> PartyNamesAsync(IReadOnlyCollection<Payment> payments, CancellationToken ct)
    {
        var names = await ClientNamesAsync(payments.Where(p => p.ClientId.HasValue).Select(p => p.ClientId!.Value), ct);
        foreach (var (id, name) in await SupplierNamesAsync(payments.Where(p => p.SupplierId.HasValue).Select(p => p.SupplierId!.Value), ct))
        {
            names[id] = name;
        }

        foreach (var (id, name) in await AccountNamesAsync(ct))
        {
            names[id] = name;
        }

        return names;
    }

    private static string Counterparty(Payment p, Dictionary<Guid, string> names, Guid? perspectiveAccount = null) => p.Kind switch
    {
        PaymentKind.ClientCollection or PaymentKind.ClientRefund => names.GetValueOrDefault(p.ClientId ?? Guid.Empty, "—"),
        PaymentKind.SupplierPayment => p.SupplierId is { } s ? names.GetValueOrDefault(s, "—") : "—",
        _ => perspectiveAccount == p.TargetAccountId
            ? "← " + names.GetValueOrDefault(p.AccountId, "—")
            : "→ " + names.GetValueOrDefault(p.TargetAccountId ?? Guid.Empty, "—"),
    };

    /// <summary>Net movement (in − out) per account, active payments only.</summary>
    private async Task<Dictionary<Guid, decimal>> AccountMovementsAsync(CancellationToken ct)
    {
        var active = _db.Payments.Where(p => p.Status == PaymentStatus.Active);
        var outgoing = await active.Where(p => p.Kind != PaymentKind.ClientCollection).GroupBy(p => p.AccountId)
            .Select(g => new { g.Key, Sum = g.Sum(p => p.Amount) }).ToListAsync(ct);
        var incoming = await active.Where(p => p.Kind == PaymentKind.ClientCollection).GroupBy(p => p.AccountId)
            .Select(g => new { g.Key, Sum = g.Sum(p => p.Amount) }).ToListAsync(ct);
        var transfersIn = await active.Where(p => p.Kind == PaymentKind.Transfer && p.TargetAccountId != null).GroupBy(p => p.TargetAccountId!.Value)
            .Select(g => new { g.Key, Sum = g.Sum(p => p.Amount) }).ToListAsync(ct);

        var result = new Dictionary<Guid, decimal>();
        foreach (var x in incoming.Concat(transfersIn))
        {
            result[x.Key] = result.GetValueOrDefault(x.Key) + x.Sum;
        }

        foreach (var x in outgoing)
        {
            result[x.Key] = result.GetValueOrDefault(x.Key) - x.Sum;
        }

        return result;
    }

    private async Task EnsureUniqueCategoryAsync(string name, Guid? except, CancellationToken ct)
    {
        var clean = name.Trim();
        if (await _db.Categories.AnyAsync(c => c.Name == clean && c.Id != except, ct))
        {
            throw new ConflictException("Another category already uses this name.");
        }
    }

    private static BillingValues ToValues(BillingRequest r) => new(r.LegalName, r.TaxNumber, r.TaxOffice, r.Address, r.City, r.Email);

    private static SupplierValues ToValues(SupplierRequest r) => new(r.Name, r.TaxNumber, r.TaxOffice, r.Email, r.Phone, r.Address, r.Notes, r.IsActive);

    private static AccountResponse ToResponse(FinanceAccount a, decimal movement, bool hasTransactions) =>
        new(a.Id, a.Name, a.Type, a.Currency, a.Iban, a.OpeningBalance, a.OpeningBalance + movement, a.IsActive, hasTransactions);

    private static SupplierResponse ToResponse(Supplier s, IReadOnlyList<CurrencyAmount> balance) =>
        new(s.Id, s.Name, s.TaxNumber, s.TaxOffice, s.Email, s.Phone, s.Address, s.Notes, s.IsActive, balance);
}

/// <summary>Blocks deleting a client that has invoices or payments.</summary>
internal sealed class FinanceClientReferenceCheck : IClientReferenceCheck
{
    private readonly FinanceModuleDbContext _db;

    public FinanceClientReferenceCheck(FinanceModuleDbContext db)
    {
        _db = db;
    }

    public async Task<string?> FindBlockingReferenceAsync(Guid clientId, CancellationToken cancellationToken) =>
        await _db.Invoices.AnyAsync(i => i.ClientId == clientId, cancellationToken) || await _db.Payments.AnyAsync(p => p.ClientId == clientId, cancellationToken)
            ? "The client has invoices or payments. Archive the client instead of deleting it."
            : null;
}
