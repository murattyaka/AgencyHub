using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Finance.Domain;
using AgencyHub.SharedKernel.Errors;
using AgencyHub.SharedKernel.Pagination;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Finance.Application;

internal sealed partial class FinanceService
{
    // ---- Payments ----------------------------------------------------------------------------------

    public async Task<PagedResult<PaymentResponse>> PaymentsAsync(PaymentListQuery query, CancellationToken ct)
    {
        var payments = _db.Payments.AsNoTracking().Include(p => p.Allocations).AsQueryable();
        if (query.IncludeCancelled != true)
        {
            payments = payments.Where(p => p.Status == PaymentStatus.Active);
        }

        if (query.Kind is { } kind)
        {
            payments = payments.Where(p => p.Kind == kind);
        }

        if (query.AccountId is { } account)
        {
            payments = payments.Where(p => p.AccountId == account || p.TargetAccountId == account);
        }

        if (query.ClientId is { } client)
        {
            payments = payments.Where(p => p.ClientId == client);
        }

        if (query.SupplierId is { } supplier)
        {
            payments = payments.Where(p => p.SupplierId == supplier);
        }

        if (query.From is { } from)
        {
            payments = payments.Where(p => p.Date >= from);
        }

        if (query.To is { } to)
        {
            payments = payments.Where(p => p.Date <= to);
        }

        var page = await payments.OrderByDescending(p => p.Date).ThenByDescending(p => p.CreatedAtUtc).ThenBy(p => p.Id)
            .ToPagedResultAsync(Paging(query.Page, query.PageSize), ct);
        var names = await PartyNamesAsync(page.Items, ct);
        return new PagedResult<PaymentResponse>(page.Items.Select(p => ToResponse(p, names, [], null)).ToList(), page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<PaymentResponse> GetPaymentAsync(Guid id, CancellationToken ct)
    {
        var payment = await _db.Payments.AsNoTracking().Include(p => p.Allocations).SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Payment", id);
        return await ToResponseAsync(payment, ct);
    }

    /// <summary>
    /// Records money in or out of an account. The currency is the account's. Collections get the next receipt number
    /// in the same save; allocations settle invoices (collections) or expenses (supplier payments) and must not exceed
    /// the payment or the documents' open amounts. Concurrent settlements of the same document retry on conflict.
    /// </summary>
    public async Task<PaymentResponse> CreatePaymentAsync(PaymentRequest request, CancellationToken ct)
    {
        await ValidateAsync(request, ct);
        var allocations = request.Allocations ?? [];
        if (allocations.Select(a => a.DocumentId).Distinct().Count() != allocations.Count)
        {
            throw new BusinessRuleException("A document can be allocated only once per payment.");
        }

        var account = await _db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == request.AccountId, ct) ?? throw new NotFoundException("Account", request.AccountId);
        if (!account.IsActive)
        {
            throw new BusinessRuleException("The account is inactive.");
        }

        if (request.Kind == PaymentKind.Transfer)
        {
            var target = await _db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == request.TargetAccountId, ct) ?? throw new NotFoundException("Account", request.TargetAccountId!.Value);
            if (!target.IsActive || target.Currency != account.Currency)
            {
                throw new BusinessRuleException("Transfers need an active target account in the same currency.");
            }
        }

        if (request.Kind is PaymentKind.ClientCollection or PaymentKind.ClientRefund && !await _clients.ExistsAsync(request.ClientId!.Value, ct))
        {
            throw new NotFoundException("Client", request.ClientId!.Value);
        }

        if (request.Kind == PaymentKind.SupplierPayment && request.SupplierId is { } supplierId && !await _db.Suppliers.AnyAsync(s => s.Id == supplierId, ct))
        {
            throw new NotFoundException("Supplier", supplierId);
        }

        var date = request.Date ?? Today;
        var rate = await ResolveRateAsync(account.Currency, request.ExchangeRate, date, ct);
        var settings = await SettingsAsync(ct);
        var values = new PaymentValues(request.Kind, account.Id, request.TargetAccountId, request.ClientId, request.SupplierId, date, request.Amount, account.Currency, rate, request.Description);

        var created = await WithRetryAsync(async () =>
        {
            var number = request.Kind == PaymentKind.ClientCollection ? await NextNumberAsync(DocumentSeries.Receipt, settings.ReceiptPrefix, date.Year, ct) : null;
            Payment payment = null!;
            Guard(() => payment = new Payment(values, number));
            await AllocateAsync(payment, allocations, ct);
            _db.Payments.Add(payment);
            await _db.SaveChangesAsync(ct);
            return payment;
        });
        return await ToResponseAsync(created, ct);
    }

    /// <summary>Cancels a payment (receipt number kept) and releases what it settled.</summary>
    public async Task<PaymentResponse> CancelPaymentAsync(Guid id, ReasonRequest request, CancellationToken ct)
    {
        await ValidateAsync(request, ct);
        var cancelled = await WithRetryAsync(async () =>
        {
            var payment = await _db.Payments.Include(p => p.Allocations).SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Payment", id);
            Guard(() => payment.Cancel(request.Reason, Now));
            await ReleaseAsync(payment, ct);
            await _db.SaveChangesAsync(ct);
            return payment;
        });
        return await ToResponseAsync(cancelled, ct);
    }

    // ---- Expenses ----------------------------------------------------------------------------------

    public async Task<PagedResult<ExpenseResponse>> ExpensesAsync(ExpenseListQuery query, CancellationToken ct)
    {
        var expenses = _db.Expenses.AsNoTracking();
        if (query.CategoryId is { } category)
        {
            expenses = expenses.Where(e => e.CategoryId == category);
        }

        if (query.SupplierId is { } supplier)
        {
            expenses = expenses.Where(e => e.SupplierId == supplier);
        }

        if (query.OpenOnly == true)
        {
            expenses = expenses.Where(e => e.TotalAmount > e.PaidAmount);
        }

        if (query.From is { } from)
        {
            expenses = expenses.Where(e => e.ExpenseDate >= from);
        }

        if (query.To is { } to)
        {
            expenses = expenses.Where(e => e.ExpenseDate <= to);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            expenses = expenses.Where(e => e.Description.Contains(term) || (e.DocumentNumber != null && e.DocumentNumber.Contains(term)));
        }

        var page = await expenses.OrderByDescending(e => e.ExpenseDate).ThenByDescending(e => e.CreatedAtUtc).ThenBy(e => e.Id)
            .ToPagedResultAsync(Paging(query.Page, query.PageSize), ct);
        var categories = await _db.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var suppliers = await SupplierNamesAsync(page.Items.Where(e => e.SupplierId.HasValue).Select(e => e.SupplierId!.Value), ct);
        return new PagedResult<ExpenseResponse>(page.Items.Select(e => ToResponse(e, categories, suppliers, [])).ToList(), page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<ExpenseResponse> GetExpenseAsync(Guid id, CancellationToken ct) =>
        await ToResponseAsync(await _db.Expenses.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw new NotFoundException("Expense", id), ct);

    public async Task<ExpenseResponse> CreateExpenseAsync(ExpenseRequest request, CancellationToken ct)
    {
        await ValidateAsync(request, ct);
        var values = await ToValuesAsync(request, ct);
        if (request.PayFromAccountId is { } payFrom)
        {
            // Checked up front so a bad account does not leave an expense without its payment.
            var account = await _db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == payFrom, ct) ?? throw new NotFoundException("Account", payFrom);
            if (!account.IsActive || account.Currency != values.Currency)
            {
                throw new BusinessRuleException("Pay from an active account in the currency of the expense.");
            }
        }

        Expense expense = null!;
        Guard(() => expense = new Expense(values));
        _db.Expenses.Add(expense);
        await _db.SaveChangesAsync(ct);

        if (request.PayFromAccountId is { } accountId)
        {
            await CreatePaymentAsync(new PaymentRequest(PaymentKind.SupplierPayment, accountId, null, null, expense.SupplierId, request.PaidOn ?? expense.ExpenseDate,
                expense.TotalAmount, expense.Currency == Money.BaseCurrency ? null : expense.ExchangeRate, expense.Description, [new AllocationRequest(expense.Id, expense.TotalAmount)]), ct);
        }

        return await GetExpenseAsync(expense.Id, ct);
    }

    public async Task<ExpenseResponse> UpdateExpenseAsync(Guid id, ExpenseRequest request, CancellationToken ct)
    {
        await ValidateAsync(request, ct);
        var values = await ToValuesAsync(request, ct);
        var expense = await _db.Expenses.SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw new NotFoundException("Expense", id);
        if (expense.PaidAmount > 0 && values.SupplierId != expense.SupplierId)
        {
            throw new BusinessRuleException("The supplier of a paid expense cannot be changed.");
        }

        Guard(() => expense.Update(values));
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("The expense was changed by someone else. Reload and try again.");
        }

        return await GetExpenseAsync(id, ct);
    }

    /// <summary>Only unpaid expenses can be deleted (cancel the payments first).</summary>
    public async Task DeleteExpenseAsync(Guid id, CancellationToken ct)
    {
        var expense = await _db.Expenses.SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw new NotFoundException("Expense", id);
        if (expense.PaidAmount > 0)
        {
            throw new ConflictException("The expense has payments. Cancel them before deleting it.");
        }

        _db.Expenses.Remove(expense);
        await _db.SaveChangesAsync(ct);
    }

    // ---- Helpers -----------------------------------------------------------------------------------

    private async Task AllocateAsync(Payment payment, IReadOnlyList<AllocationRequest> allocations, CancellationToken ct)
    {
        if (allocations.Count == 0)
        {
            return;
        }

        var ids = allocations.Select(a => a.DocumentId).ToList();
        if (payment.Kind == PaymentKind.ClientCollection)
        {
            var invoices = await _db.Invoices.Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
            foreach (var a in allocations)
            {
                var invoice = invoices.GetValueOrDefault(a.DocumentId) ?? throw new NotFoundException("Invoice", a.DocumentId);
                Guard(() => payment.AllocateToInvoice(invoice, a.Amount));
            }
        }
        else if (payment.Kind == PaymentKind.SupplierPayment)
        {
            var expenses = await _db.Expenses.Where(e => ids.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct);
            foreach (var a in allocations)
            {
                var expense = expenses.GetValueOrDefault(a.DocumentId) ?? throw new NotFoundException("Expense", a.DocumentId);
                Guard(() => payment.AllocateToExpense(expense, a.Amount));
            }
        }
        else
        {
            throw new BusinessRuleException("Refunds and transfers cannot be allocated.");
        }
    }

    private async Task ReleaseAsync(Payment payment, CancellationToken ct)
    {
        var invoiceIds = payment.Allocations.Where(a => a.InvoiceId.HasValue).Select(a => a.InvoiceId!.Value).ToList();
        var expenseIds = payment.Allocations.Where(a => a.ExpenseId.HasValue).Select(a => a.ExpenseId!.Value).ToList();
        var invoices = invoiceIds.Count == 0 ? [] : await _db.Invoices.Where(i => invoiceIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var expenses = expenseIds.Count == 0 ? [] : await _db.Expenses.Where(e => expenseIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct);
        foreach (var a in payment.Allocations)
        {
            if (a.InvoiceId is { } invoiceId && invoices.TryGetValue(invoiceId, out var invoice))
            {
                invoice.ReleasePayment(a.Amount);
            }
            else if (a.ExpenseId is { } expenseId && expenses.TryGetValue(expenseId, out var expense))
            {
                expense.ReleasePayment(a.Amount);
            }
        }
    }

    private async Task<ExpenseValues> ToValuesAsync(ExpenseRequest r, CancellationToken ct)
    {
        if (!await _db.Categories.AnyAsync(c => c.Id == r.CategoryId, ct))
        {
            throw new NotFoundException("Category", r.CategoryId);
        }

        if (r.SupplierId is { } supplierId && !await _db.Suppliers.AnyAsync(s => s.Id == supplierId, ct))
        {
            throw new NotFoundException("Supplier", supplierId);
        }

        var currency = Money.Currency(r.Currency);
        return new ExpenseValues(r.CategoryId, r.SupplierId, r.Description, r.DocumentNumber, r.ExpenseDate, r.DueDate, currency,
            await ResolveRateAsync(currency, r.ExchangeRate, r.ExpenseDate, ct), r.NetAmount, r.VatRate);
    }

    private async Task<PaymentResponse> ToResponseAsync(Payment p, CancellationToken ct)
    {
        var names = await PartyNamesAsync([p], ct);
        var invoiceIds = p.Allocations.Where(a => a.InvoiceId.HasValue).Select(a => a.InvoiceId!.Value).ToList();
        var expenseIds = p.Allocations.Where(a => a.ExpenseId.HasValue).Select(a => a.ExpenseId!.Value).ToList();
        var invoices = await _db.Invoices.AsNoTracking().Where(i => invoiceIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => (i.Number, i.BillingName), ct);
        var expenses = await _db.Expenses.AsNoTracking().Where(e => expenseIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => (e.DocumentNumber, e.Description), ct);
        var allocations = p.Allocations.Select(a => a.InvoiceId is { } iid
            ? new AllocationResponse(iid, "Invoice", invoices.GetValueOrDefault(iid).Number, invoices.GetValueOrDefault(iid).BillingName, a.Amount)
            : new AllocationResponse(a.ExpenseId!.Value, "Expense", expenses.GetValueOrDefault(a.ExpenseId.Value).DocumentNumber, expenses.GetValueOrDefault(a.ExpenseId.Value).Description, a.Amount)).ToList();
        return ToResponse(p, names, allocations, await _agencyName.GetCurrentAgencyNameAsync(ct));
    }

    private static PaymentResponse ToResponse(Payment p, Dictionary<Guid, string> names, IReadOnlyList<AllocationResponse> allocations, string? agency) =>
        new(p.Id, p.Kind, p.Status, p.Number, p.AccountId, names.GetValueOrDefault(p.AccountId), p.TargetAccountId, p.TargetAccountId is { } t ? names.GetValueOrDefault(t) : null,
            p.ClientId, p.ClientId is { } c ? names.GetValueOrDefault(c) : null, p.SupplierId, p.SupplierId is { } s ? names.GetValueOrDefault(s) : null,
            p.Date, p.Amount, p.Currency, p.ExchangeRate, Money.ToBase(p.Amount, p.ExchangeRate),
            p.Kind is PaymentKind.ClientCollection or PaymentKind.SupplierPayment ? p.UnallocatedAmount : 0, p.Description, allocations, agency,
            p.CreatedAtUtc, p.CancelledAtUtc, p.CancelReason);

    private async Task<ExpenseResponse> ToResponseAsync(Expense e, CancellationToken ct)
    {
        var categories = await _db.Categories.AsNoTracking().Where(c => c.Id == e.CategoryId).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var suppliers = await SupplierNamesAsync(e.SupplierId is { } s ? [s] : [], ct);
        var payments = (await (from a in _db.Allocations
                               join p in _db.Payments on a.PaymentId equals p.Id
                               where a.ExpenseId == e.Id
                               orderby p.Date
                               select new { p.Id, p.Number, p.Kind, p.Date, a.Amount, p.Status }).ToListAsync(ct))
            .Select(p => new LinkedDocument(p.Id, p.Number, p.Kind.ToString(), p.Date, p.Amount, p.Status.ToString())).ToList();
        return ToResponse(e, categories, suppliers, payments);
    }

    private ExpenseResponse ToResponse(Expense e, Dictionary<Guid, string> categories, Dictionary<Guid, string> suppliers, IReadOnlyList<LinkedDocument> payments) =>
        new(e.Id, e.CategoryId, categories.GetValueOrDefault(e.CategoryId), e.SupplierId, e.SupplierId is { } s ? suppliers.GetValueOrDefault(s) : null,
            e.Description, e.DocumentNumber, e.ExpenseDate, e.DueDate, e.Currency, e.ExchangeRate, e.NetAmount, e.VatRate, e.VatAmount, e.TotalAmount,
            e.PaidAmount, e.OpenAmount, e.OpenAmount > 0 && e.EffectiveDueDate < Today, payments, e.CreatedAtUtc);
}
