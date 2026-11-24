using AgencyHub.Modules.Finance.Application;
using AgencyHub.Modules.Finance.Domain;

namespace AgencyHub.UnitTests.Finance;

public sealed class FinanceDomainTests
{
    private static readonly DateOnly Day = new(2026, 11, 18);

    private static InvoiceHeader Header(string currency = "TRY", decimal rate = 1m, decimal discount = 0) =>
        new(new BillingValues("Örnek Ltd.", "1234567890", "Kadıköy", null, null, null), currency, rate, Day, Day.AddDays(15), discount, null);

    private static InvoiceLineValues Line(decimal qty = 1, decimal price = 1_000m, decimal discount = 0, int vat = 20) =>
        new(null, "Hizmet", qty, InvoiceUnit.Hour, price, discount, vat);

    private static Invoice Issued(params InvoiceLineValues[] lines)
    {
        var invoice = new Invoice(InvoiceKind.Sales, Guid.NewGuid(), Header());
        invoice.ReplaceLines(lines.Length == 0 ? [Line()] : lines);
        invoice.Issue("FTR-2026-000001", DateTimeOffset.UtcNow);
        return invoice;
    }

    [Fact]
    public void Totals_apply_line_discount_then_general_discount_then_vat_per_line()
    {
        var invoice = new Invoice(InvoiceKind.Sales, Guid.NewGuid(), Header(discount: 10));
        invoice.ReplaceLines([Line(qty: 3, price: 333.33m, vat: 20), Line(price: 100m, discount: 50, vat: 10)]);

        // 999.99 → 899.99 (VAT 180.00); 50 → 45 (VAT 4.50)
        Assert.Equal((1_049.99m, 105.00m, 944.99m, 184.50m, 1_129.49m), (invoice.Subtotal, invoice.DiscountTotal, invoice.NetTotal, invoice.VatTotal, invoice.GrandTotal));
    }

    [Fact]
    public void Issue_needs_lines_and_a_billing_name_and_locks_the_invoice()
    {
        var empty = new Invoice(InvoiceKind.Sales, Guid.NewGuid(), Header());
        Assert.Throws<InvalidOperationException>(() => empty.Issue("X", DateTimeOffset.UtcNow));

        var invoice = Issued();
        Assert.Equal((InvoiceStatus.Issued, "FTR-2026-000001"), (invoice.Status, invoice.Number));
        Assert.Throws<InvalidOperationException>(() => invoice.ReplaceLines([Line()]));
        Assert.Throws<InvalidOperationException>(() => invoice.SetHeader(Header()));
    }

    [Fact]
    public void Payments_and_returns_cannot_exceed_the_invoice()
    {
        var invoice = Issued(); // 1.200
        invoice.ApplyPayment(1_000m);
        Assert.Throws<InvalidOperationException>(() => invoice.ApplyPayment(200.01m));
        invoice.ApplyReturn(200m);
        Assert.Equal(0m, invoice.OpenAmount);
        Assert.Throws<InvalidOperationException>(() => invoice.ApplyReturn(1_000.01m));

        // Fully paid then partly returned: open stays 0 (the difference is client credit).
        Assert.Throws<InvalidOperationException>(() => invoice.Cancel("x", DateTimeOffset.UtcNow));
        invoice.ReleasePayment(1_000m);
        invoice.ReleaseReturn(200m);
        invoice.Cancel("Yanlış müşteri", DateTimeOffset.UtcNow);
        Assert.Equal((InvoiceStatus.Cancelled, 0m), (invoice.Status, invoice.OpenAmount));
    }

    [Fact]
    public void Overdue_only_when_something_is_open_after_the_due_date()
    {
        var invoice = Issued();
        Assert.False(invoice.IsOverdue(Day.AddDays(15)));
        Assert.True(invoice.IsOverdue(Day.AddDays(16)));
        invoice.ApplyPayment(1_200m);
        Assert.False(invoice.IsOverdue(Day.AddDays(16)));
    }

    [Fact]
    public void Foreign_currency_needs_a_rate_and_converts_to_try()
    {
        Assert.Throws<InvalidOperationException>(() => new Invoice(InvoiceKind.Sales, Guid.NewGuid(), Header("USD", 0)));
        var invoice = new Invoice(InvoiceKind.Sales, Guid.NewGuid(), Header("usd", 34.56789m));
        invoice.ReplaceLines([Line()]);
        Assert.Equal(("USD", 34.5679m, 41_481.48m), (invoice.Currency, invoice.ExchangeRate, invoice.GrandTotalBase));
        Assert.Equal(1m, new Invoice(InvoiceKind.Sales, Guid.NewGuid(), Header("TRY", 99m)).ExchangeRate); // TRY is always 1
    }

    [Fact]
    public void A_return_must_refer_to_its_original()
    {
        Assert.Throws<InvalidOperationException>(() => new Invoice(InvoiceKind.Return, Guid.NewGuid(), Header()));
        var original = Issued();
        var draft = new Invoice(InvoiceKind.Return, original.ClientId, Header(), originalInvoiceId: Guid.NewGuid());
        Assert.Throws<InvalidOperationException>(() => draft.ApplyReturn(1m)); // returns cannot be returned
    }

    [Fact]
    public void Collections_settle_only_invoices_of_the_same_client_and_currency()
    {
        var invoice = Issued();
        var payment = new Payment(new PaymentValues(PaymentKind.ClientCollection, Guid.NewGuid(), null, invoice.ClientId, null, Day, 1_500m, "TRY", 1m, null), "TAH-2026-000001");
        payment.AllocateToInvoice(invoice, 1_200m);
        Assert.Equal((300m, 1_200m), (payment.UnallocatedAmount, invoice.PaidAmount));

        var other = new Payment(new PaymentValues(PaymentKind.ClientCollection, Guid.NewGuid(), null, Guid.NewGuid(), null, Day, 10m, "TRY", 1m, null), null);
        Assert.Throws<InvalidOperationException>(() => other.AllocateToInvoice(Issued(), 10m));
        var small = new Payment(new PaymentValues(PaymentKind.ClientCollection, Guid.NewGuid(), null, invoice.ClientId, null, Day, 10m, "TRY", 1m, null), null);
        Assert.Throws<InvalidOperationException>(() => small.AllocateToInvoice(Issued(), 20m));
    }

    [Fact]
    public void Payment_kinds_need_their_counterparties()
    {
        var account = Guid.NewGuid();
        Assert.Throws<InvalidOperationException>(() => new Payment(new PaymentValues(PaymentKind.ClientCollection, account, null, null, null, Day, 1m, "TRY", 1m, null), null));
        Assert.Throws<InvalidOperationException>(() => new Payment(new PaymentValues(PaymentKind.Transfer, account, account, null, null, Day, 1m, "TRY", 1m, null), null));
        Assert.Throws<InvalidOperationException>(() => new Payment(new PaymentValues(PaymentKind.SupplierPayment, account, null, null, null, Day, 0m, "TRY", 1m, null), null));

        var refund = new Payment(new PaymentValues(PaymentKind.ClientRefund, account, null, Guid.NewGuid(), null, Day, 5m, "TRY", 1m, null), null);
        Assert.Throws<InvalidOperationException>(() => refund.AllocateToInvoice(Issued(), 1m));
        refund.Cancel("Hatalı", DateTimeOffset.UtcNow);
        Assert.Throws<InvalidOperationException>(() => refund.Cancel("Tekrar", DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Expenses_compute_vat_and_protect_paid_amounts()
    {
        var supplier = Guid.NewGuid();
        var expense = new Expense(new ExpenseValues(Guid.NewGuid(), supplier, "Sunucu", null, Day, null, "TRY", 1m, 1_000.005m, 20));
        Assert.Equal((1_000.01m, 200.00m, 1_200.01m, Day), (expense.NetAmount, expense.VatAmount, expense.TotalAmount, expense.EffectiveDueDate));

        var payment = new Payment(new PaymentValues(PaymentKind.SupplierPayment, Guid.NewGuid(), null, null, supplier, Day, 1_000m, "TRY", 1m, null), null);
        payment.AllocateToExpense(expense, 1_000m);
        Assert.Throws<InvalidOperationException>(() => expense.Update(new ExpenseValues(expense.CategoryId, supplier, "Sunucu", null, Day, null, "TRY", 1m, 500m, 20)));
        Assert.Throws<InvalidOperationException>(() => expense.Update(new ExpenseValues(expense.CategoryId, supplier, "Sunucu", null, Day, null, "EUR", 40m, 1_000m, 20)));

        var otherSupplier = new Payment(new PaymentValues(PaymentKind.SupplierPayment, Guid.NewGuid(), null, null, Guid.NewGuid(), Day, 1m, "TRY", 1m, null), null);
        Assert.Throws<InvalidOperationException>(() => otherSupplier.AllocateToExpense(expense, 1m));
    }

    [Fact]
    public void Document_numbers_have_six_digits()
    {
        Assert.Equal("FTR-2026-000042", DocumentCounter.Format("FTR", 2026, 42));
    }

    [Theory]
    [InlineData(0, "current")]
    [InlineData(-3, "current")]
    [InlineData(1, "30")]
    [InlineData(30, "30")]
    [InlineData(31, "60")]
    [InlineData(90, "90")]
    [InlineData(91, "over")]
    public void Aging_buckets_by_days_past_due(int daysPastDue, string bucket)
    {
        var row = FinanceService.Bucket(Guid.Empty, "A", "TRY", [(Day.AddDays(-daysPastDue), 10m)], Day);
        var actual = (row.Current, row.Days1To30, row.Days31To60, row.Days61To90, row.Over90) switch
        {
            (10m, _, _, _, _) => "current",
            (_, 10m, _, _, _) => "30",
            (_, _, 10m, _, _) => "60",
            (_, _, _, 10m, _) => "90",
            _ => "over",
        };
        Assert.Equal((bucket, 10m), (actual, row.Total));
    }

    [Fact]
    public void Statements_keep_a_running_balance_per_currency()
    {
        var statement = FinanceService.BuildStatement(
        [
            ("TRY", Day.AddDays(2), DateTimeOffset.UtcNow, "Collection", Guid.NewGuid(), "TAH-1", null, 0m, 700m),
            ("TRY", Day, DateTimeOffset.UtcNow, "Invoice", Guid.NewGuid(), "FTR-1", null, 1_000m, 0m),
            ("USD", Day, DateTimeOffset.UtcNow, "Invoice", Guid.NewGuid(), "FTR-2", null, 50m, 0m),
        ]);

        var tl = statement.Single(s => s.Currency == "TRY");
        Assert.Equal([1_000m, 300m], tl.Lines.Select(l => l.Balance));
        Assert.Equal((300m, 50m), (tl.Balance, statement.Single(s => s.Currency == "USD").Balance));
    }

    [Fact]
    public void Tcmb_bulletin_is_parsed_per_unit()
    {
        const string xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <Tarih_Date Tarih="18.11.2026" Date="11/18/2026" Bulten_No="2026/219">
              <Currency CrossOrder="0" Kod="USD" CurrencyCode="USD"><Unit>1</Unit><ForexBuying>34.1234</ForexBuying><ForexSelling>34.1849</ForexSelling></Currency>
              <Currency CrossOrder="1" Kod="JPY" CurrencyCode="JPY"><Unit>100</Unit><ForexBuying>22.5000</ForexBuying><ForexSelling>22.6500</ForexSelling></Currency>
              <Currency CrossOrder="2" Kod="XDR" CurrencyCode="XDR"><Unit>1</Unit><ForexBuying></ForexBuying><ForexSelling></ForexSelling></Currency>
            </Tarih_Date>
            """;

        var bulletin = TcmbParser.Parse(xml, ["USD", "JPY", "XDR"]);

        Assert.NotNull(bulletin);
        Assert.Equal(new DateOnly(2026, 11, 18), bulletin.Date);
        Assert.Equal([new ParsedRate("USD", 34.1234m, 34.1849m), new ParsedRate("JPY", 0.2250m, 0.2265m)], bulletin.Rates);
    }

    [Fact]
    public void Tcmb_parser_rejects_dtds_and_garbage()
    {
        const string xxe = """<?xml version="1.0"?><!DOCTYPE x [<!ENTITY e SYSTEM "file:///c:/windows/win.ini">]><Tarih_Date Date="11/18/2026">&e;</Tarih_Date>""";
        Assert.Null(TcmbParser.Parse(xxe, ["USD"]));
        Assert.Null(TcmbParser.Parse("<html>bakım</html>", ["USD"]));
        Assert.Null(TcmbParser.Parse("not xml", ["USD"]));
    }
}
