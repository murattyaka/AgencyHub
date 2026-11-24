using AgencyHub.Infrastructure.Export;
using AgencyHub.Modules.Finance.Domain;
using AgencyHub.SharedKernel.Errors;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Finance.Application;

/// <summary>Balances, statements, aging, the dashboard summary and the Excel export (all per currency, never converted).</summary>
internal sealed partial class FinanceService
{
    private const int ExportRowLimit = 20_000;

    // ---- Client balances & statements (cari) ---------------------------------------------------------

    /// <summary>
    /// Client balance per currency: debit = issued sales invoices + refunds paid out; credit = issued returns +
    /// collections. Positive balance = the client owes the agency.
    /// </summary>
    public async Task<IReadOnlyList<PartyBalance>> ClientBalancesAsync(CancellationToken ct)
    {
        var today = Today;
        var invoices = await _db.Invoices.AsNoTracking().Where(i => i.Status == InvoiceStatus.Issued)
            .Select(i => new { i.ClientId, i.Currency, i.Kind, i.GrandTotal, Open = i.GrandTotal - i.PaidAmount - i.ReturnedAmount, i.DueDate }).ToListAsync(ct);
        var payments = await _db.Payments.AsNoTracking().Where(p => p.Status == PaymentStatus.Active && p.ClientId != null)
            .Select(p => new { ClientId = p.ClientId!.Value, p.Currency, p.Kind, p.Amount }).ToListAsync(ct);

        var rows = invoices.Select(i => (i.ClientId, i.Currency, Debit: i.Kind == InvoiceKind.Sales ? i.GrandTotal : 0, Credit: i.Kind == InvoiceKind.Return ? i.GrandTotal : 0,
                Overdue: i.Kind == InvoiceKind.Sales && i.Open > 0 && i.DueDate < today ? i.Open : 0))
            .Concat(payments.Select(p => (p.ClientId, p.Currency, Debit: p.Kind == PaymentKind.ClientRefund ? p.Amount : 0, Credit: p.Kind == PaymentKind.ClientCollection ? p.Amount : 0, Overdue: 0m)))
            .GroupBy(r => (r.ClientId, r.Currency)).ToList();
        var names = await ClientNamesAsync(rows.Select(g => g.Key.ClientId), ct);
        return rows.Select(g => new PartyBalance(g.Key.ClientId, names.GetValueOrDefault(g.Key.ClientId, "—"), g.Key.Currency,
                g.Sum(r => r.Debit), g.Sum(r => r.Credit), g.Sum(r => r.Debit) - g.Sum(r => r.Credit), g.Sum(r => r.Overdue)))
            .OrderByDescending(b => b.Balance).ThenBy(b => b.Name, StringComparer.CurrentCulture).ToList();
    }

    public async Task<StatementResponse> ClientStatementAsync(Guid clientId, CancellationToken ct)
    {
        var client = (await _clients.GetSummariesAsync([clientId], ct)).SingleOrDefault() ?? throw new NotFoundException("Client", clientId);
        var invoices = await _db.Invoices.AsNoTracking().Where(i => i.ClientId == clientId && i.Status == InvoiceStatus.Issued).ToListAsync(ct);
        var payments = await _db.Payments.AsNoTracking().Where(p => p.ClientId == clientId && p.Status == PaymentStatus.Active).ToListAsync(ct);

        var entries = invoices.Select(i => (i.Currency, i.IssueDate, Created: i.IssuedAtUtc ?? i.CreatedAtUtc,
                Type: i.Kind == InvoiceKind.Sales ? "Invoice" : "Return", i.Id, i.Number, Description: (string?)$"Vade {i.DueDate:dd.MM.yyyy}",
                Debit: i.Kind == InvoiceKind.Sales ? i.GrandTotal : 0, Credit: i.Kind == InvoiceKind.Return ? i.GrandTotal : 0))
            .Concat(payments.Select(p => (p.Currency, IssueDate: p.Date, Created: p.CreatedAtUtc,
                Type: p.Kind == PaymentKind.ClientCollection ? "Collection" : "Refund", p.Id, p.Number, p.Description,
                Debit: p.Kind == PaymentKind.ClientRefund ? p.Amount : 0, Credit: p.Kind == PaymentKind.ClientCollection ? p.Amount : 0)));
        return new StatementResponse(clientId, client.Name, "Client", BuildStatement(entries));
    }

    /// <summary>Supplier balance per currency: credit = expenses (owed by the agency), debit = payments. Positive = the agency owes.</summary>
    public async Task<StatementResponse> SupplierStatementAsync(Guid supplierId, CancellationToken ct)
    {
        var supplier = await _db.Suppliers.AsNoTracking().SingleOrDefaultAsync(s => s.Id == supplierId, ct) ?? throw new NotFoundException("Supplier", supplierId);
        var expenses = await _db.Expenses.AsNoTracking().Where(e => e.SupplierId == supplierId).ToListAsync(ct);
        var payments = await _db.Payments.AsNoTracking().Where(p => p.SupplierId == supplierId && p.Status == PaymentStatus.Active).ToListAsync(ct);

        // "Debit" is the column that raises the balance: for a supplier that is an expense (what the agency owes).
        var entries = expenses.Select(e => (e.Currency, IssueDate: e.ExpenseDate, Created: e.CreatedAtUtc, Type: "Expense", e.Id, Number: e.DocumentNumber,
                Description: (string?)e.Description, Debit: e.TotalAmount, Credit: 0m))
            .Concat(payments.Select(p => (p.Currency, IssueDate: p.Date, Created: p.CreatedAtUtc, Type: "Payment", p.Id, p.Number, p.Description, Debit: 0m, Credit: p.Amount)));
        return new StatementResponse(supplierId, supplier.Name, "Supplier", BuildStatement(entries));
    }

    // ---- Aging -------------------------------------------------------------------------------------

    /// <summary>Open receivables (type "receivable") or payables ("payable") by days past due, per currency and party.</summary>
    public async Task<AgingResponse> AgingAsync(string? type, CancellationToken ct)
    {
        var today = Today;
        var payable = string.Equals(type, "payable", StringComparison.OrdinalIgnoreCase);
        List<(Guid Party, string Currency, DateOnly Due, decimal Open)> items;
        Dictionary<Guid, string> names;
        if (payable)
        {
            var expenses = await _db.Expenses.AsNoTracking().Where(e => e.TotalAmount > e.PaidAmount).ToListAsync(ct);
            items = expenses.Select(e => (e.SupplierId ?? Guid.Empty, e.Currency, e.EffectiveDueDate, e.OpenAmount)).ToList();
            names = await SupplierNamesAsync(items.Select(i => i.Party).Where(p => p != Guid.Empty), ct);
            names[Guid.Empty] = "Tedarikçisiz giderler";
        }
        else
        {
            var invoices = await _db.Invoices.AsNoTracking()
                .Where(i => i.Kind == InvoiceKind.Sales && i.Status == InvoiceStatus.Issued && i.GrandTotal - i.PaidAmount - i.ReturnedAmount > 0)
                .Select(i => new { i.ClientId, i.Currency, i.DueDate, Open = i.GrandTotal - i.PaidAmount - i.ReturnedAmount }).ToListAsync(ct);
            items = invoices.Select(i => (i.ClientId, i.Currency, i.DueDate, i.Open)).ToList();
            names = await ClientNamesAsync(items.Select(i => i.Party), ct);
        }

        var rows = items.GroupBy(i => (i.Party, i.Currency))
            .Select(g => Bucket(g.Key.Party, names.GetValueOrDefault(g.Key.Party, "—"), g.Key.Currency, g.Select(i => (i.Due, i.Open)), today))
            .OrderBy(r => r.Currency, StringComparer.Ordinal).ThenByDescending(r => r.Total).ToList();
        var totals = rows.GroupBy(r => r.Currency).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new AgingBucket(g.Key, g.Sum(r => r.Current), g.Sum(r => r.Days1To30), g.Sum(r => r.Days31To60), g.Sum(r => r.Days61To90), g.Sum(r => r.Over90), g.Sum(r => r.Total)))
            .ToList();
        return new AgingResponse(payable ? "payable" : "receivable", today, totals, rows);
    }

    internal static AgingRow Bucket(Guid party, string name, string currency, IEnumerable<(DateOnly Due, decimal Open)> items, DateOnly today)
    {
        decimal current = 0, d30 = 0, d60 = 0, d90 = 0, over = 0;
        foreach (var (due, open) in items)
        {
            var days = today.DayNumber - due.DayNumber;
            switch (days)
            {
                case <= 0: current += open; break;
                case <= 30: d30 += open; break;
                case <= 60: d60 += open; break;
                case <= 90: d90 += open; break;
                default: over += open; break;
            }
        }

        return new AgingRow(party, name, currency, current, d30, d60, d90, over, current + d30 + d60 + d90 + over);
    }

    // ---- Summary -----------------------------------------------------------------------------------

    public async Task<FinanceSummaryResponse> SummaryAsync(CancellationToken ct)
    {
        var today = Today;
        var monthStart = new DateOnly(today.Year, today.Month, 1);

        var open = await _db.Invoices.AsNoTracking()
            .Where(i => i.Kind == InvoiceKind.Sales && i.Status == InvoiceStatus.Issued && i.GrandTotal - i.PaidAmount - i.ReturnedAmount > 0)
            .Select(i => new { i.Currency, i.DueDate, Open = i.GrandTotal - i.PaidAmount - i.ReturnedAmount }).ToListAsync(ct);
        var overdue = open.Where(i => i.DueDate < today).ToList();
        var payable = await _db.Expenses.AsNoTracking().Where(e => e.TotalAmount > e.PaidAmount)
            .Select(e => new { e.Currency, Open = e.TotalAmount - e.PaidAmount }).ToListAsync(ct);
        var invoiced = await _db.Invoices.AsNoTracking().Where(i => i.Status == InvoiceStatus.Issued && i.IssueDate >= monthStart)
            .Select(i => new { i.Currency, i.Kind, Net = i.Subtotal - i.DiscountTotal }).ToListAsync(ct);
        var collected = await _db.Payments.AsNoTracking().Where(p => p.Status == PaymentStatus.Active && p.Kind == PaymentKind.ClientCollection && p.Date >= monthStart)
            .Select(p => new { p.Currency, p.Amount }).ToListAsync(ct);
        var spent = await _db.Expenses.AsNoTracking().Where(e => e.ExpenseDate >= monthStart).Select(e => new { e.Currency, e.TotalAmount }).ToListAsync(ct);

        return new FinanceSummaryResponse(
            Totals(open.Select(i => (i.Currency, i.Open))),
            Totals(overdue.Select(i => (i.Currency, i.Open))),
            overdue.Count,
            Totals(payable.Select(e => (e.Currency, e.Open))),
            Totals(invoiced.Select(i => (i.Currency, i.Kind == InvoiceKind.Sales ? i.Net : -i.Net))),
            Totals(collected.Select(p => (p.Currency, p.Amount))),
            Totals(spent.Select(e => (e.Currency, e.TotalAmount))),
            await _db.Invoices.CountAsync(i => i.Status == InvoiceStatus.Draft, ct),
            (await AccountsAsync(false, ct)).Select(a => new AccountBalance(a.Id, a.Name, a.Type, a.Currency, a.Balance)).ToList());
    }

    // ---- Excel export ------------------------------------------------------------------------------

    /// <summary>Invoices, payments, expenses (by document date) and current client balances, for the accountant.</summary>
    public async Task<byte[]> ExportAsync(PeriodQuery period, CancellationToken ct)
    {
        var to = period.To ?? Today;
        var from = period.From ?? new DateOnly(to.Year, to.Month, 1);
        if (from > to)
        {
            throw new BusinessRuleException("The start date must not be after the end date.");
        }

        var invoices = await _db.Invoices.AsNoTracking().Where(i => i.Status != InvoiceStatus.Draft && i.IssueDate >= from && i.IssueDate <= to)
            .OrderBy(i => i.IssueDate).ThenBy(i => i.Number).Take(ExportRowLimit).ToListAsync(ct);
        var payments = await _db.Payments.AsNoTracking().Where(p => p.Date >= from && p.Date <= to)
            .OrderBy(p => p.Date).ThenBy(p => p.CreatedAtUtc).Take(ExportRowLimit).ToListAsync(ct);
        var expenses = await _db.Expenses.AsNoTracking().Where(e => e.ExpenseDate >= from && e.ExpenseDate <= to)
            .OrderBy(e => e.ExpenseDate).Take(ExportRowLimit).ToListAsync(ct);
        var categories = await _db.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var parties = await PartyNamesAsync(payments, ct);
        foreach (var (id, name) in await SupplierNamesAsync(expenses.Where(e => e.SupplierId.HasValue).Select(e => e.SupplierId!.Value), ct))
        {
            parties[id] = name;
        }

        var invoiceSheet = new XlsxWriter.Sheet("Faturalar",
            ["Tür", "Durum", "No", "Tarih", "Vade", "Unvan", "VKN/TCKN", "Vergi dairesi", "Para birimi", "Kur", "Matrah", "KDV", "Toplam", "Toplam (TL)", "Tahsil edilen", "İade", "Açık", "İptal nedeni"],
            invoices.Select(i => (IReadOnlyList<object?>)
            [
                i.Kind == InvoiceKind.Sales ? "Satış" : "İade", i.Status == InvoiceStatus.Issued ? "Kesildi" : "İptal", i.Number, i.IssueDate, i.DueDate,
                i.BillingName, i.TaxNumber, i.TaxOffice, i.Currency, i.ExchangeRate, i.NetTotal, i.VatTotal, i.GrandTotal, i.GrandTotalBase,
                i.PaidAmount, i.ReturnedAmount, i.OpenAmount, i.CancelReason,
            ]).ToList());
        var paymentSheet = new XlsxWriter.Sheet("Tahsilat ve ödemeler",
            ["Tür", "Durum", "Makbuz no", "Tarih", "Hesap", "Karşı taraf", "Para birimi", "Kur", "Tutar", "Tutar (TL)", "Açıklama"],
            payments.Select(p => (IReadOnlyList<object?>)
            [
                KindLabel(p.Kind), p.Status == PaymentStatus.Active ? "Geçerli" : "İptal", p.Number, p.Date, parties.GetValueOrDefault(p.AccountId),
                Counterparty(p, parties), p.Currency, p.ExchangeRate, p.Amount, Money.ToBase(p.Amount, p.ExchangeRate), p.Description,
            ]).ToList());
        var expenseSheet = new XlsxWriter.Sheet("Giderler",
            ["Tarih", "Vade", "Kategori", "Tedarikçi", "Belge no", "Açıklama", "Para birimi", "Kur", "Matrah", "KDV %", "KDV", "Toplam", "Toplam (TL)", "Ödenen", "Açık"],
            expenses.Select(e => (IReadOnlyList<object?>)
            [
                e.ExpenseDate, e.DueDate, categories.GetValueOrDefault(e.CategoryId), e.SupplierId is { } s ? parties.GetValueOrDefault(s) : null, e.DocumentNumber, e.Description,
                e.Currency, e.ExchangeRate, e.NetAmount, e.VatRate, e.VatAmount, e.TotalAmount, Money.ToBase(e.TotalAmount, e.ExchangeRate), e.PaidAmount, e.OpenAmount,
            ]).ToList());
        var balanceSheet = new XlsxWriter.Sheet("Cari bakiyeler",
            ["Müşteri", "Para birimi", "Borç", "Alacak", "Bakiye", "Vadesi geçmiş"],
            (await ClientBalancesAsync(ct)).Select(b => (IReadOnlyList<object?>)[b.Name, b.Currency, b.Debit, b.Credit, b.Balance, b.Overdue]).ToList());

        return XlsxWriter.Write([invoiceSheet, paymentSheet, expenseSheet, balanceSheet]);
    }

    // ---- Helpers -----------------------------------------------------------------------------------

    private static string KindLabel(PaymentKind kind) => kind switch
    {
        PaymentKind.ClientCollection => "Tahsilat",
        PaymentKind.ClientRefund => "Müşteriye iade",
        PaymentKind.SupplierPayment => "Ödeme",
        _ => "Virman",
    };

    /// <summary>Orders entries by date and builds a running balance (debit − credit) per currency.</summary>
    internal static IReadOnlyList<StatementCurrency> BuildStatement(
        IEnumerable<(string Currency, DateOnly IssueDate, DateTimeOffset Created, string Type, Guid Id, string? Number, string? Description, decimal Debit, decimal Credit)> entries) =>
        entries.GroupBy(e => e.Currency).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g =>
        {
            decimal balance = 0;
            var lines = g.OrderBy(e => e.IssueDate).ThenBy(e => e.Created).Select(e =>
            {
                balance += e.Debit - e.Credit;
                return new StatementLine(e.IssueDate, e.Type, e.Id, e.Number, e.Description, e.Debit, e.Credit, balance);
            }).ToList();
            return new StatementCurrency(g.Key, lines.Sum(l => l.Debit), lines.Sum(l => l.Credit), balance, lines);
        }).ToList();

    private async Task<List<PartyBalance>> SupplierBalancesAsync(CancellationToken ct)
    {
        var expenses = await _db.Expenses.AsNoTracking().Where(e => e.SupplierId != null)
            .GroupBy(e => new { e.SupplierId, e.Currency }).Select(g => new { g.Key.SupplierId, g.Key.Currency, Sum = g.Sum(e => e.TotalAmount) }).ToListAsync(ct);
        var payments = await _db.Payments.AsNoTracking().Where(p => p.Status == PaymentStatus.Active && p.SupplierId != null)
            .GroupBy(p => new { p.SupplierId, p.Currency }).Select(g => new { g.Key.SupplierId, g.Key.Currency, Sum = g.Sum(p => p.Amount) }).ToListAsync(ct);
        return expenses.Select(e => (Id: e.SupplierId!.Value, e.Currency, Credit: e.Sum, Debit: 0m))
            .Concat(payments.Select(p => (Id: p.SupplierId!.Value, p.Currency, Credit: 0m, Debit: p.Sum)))
            .GroupBy(x => (x.Id, x.Currency))
            .Select(g => new PartyBalance(g.Key.Id, string.Empty, g.Key.Currency, g.Sum(x => x.Debit), g.Sum(x => x.Credit), g.Sum(x => x.Credit) - g.Sum(x => x.Debit), 0))
            .Where(b => b.Balance != 0)
            .ToList();
    }
}
