using AgencyHub.Modules.Sales.Application;
using AgencyHub.Modules.Sales.Domain;

namespace AgencyHub.UnitTests.Sales;

public sealed class QuoteTests
{
    private static readonly DateOnly Day = new(2026, 11, 18);
    private static readonly DateTimeOffset Now = new(2026, 11, 18, 9, 0, 0, TimeSpan.Zero);

    private static Quote NewQuote(decimal generalDiscount = 0, params QuoteLineValues[] lines)
    {
        var quote = new Quote("TKL-2026-0001", 0, Guid.NewGuid(),
            new QuoteHeader(null, "Kurumsal site", "Ayşe", "ayse@ornek.com", "try", Day, Day.AddDays(30), generalDiscount, null, null));
        quote.ReplaceLines(lines);
        return quote;
    }

    private static QuoteLineValues Line(decimal qty, decimal price, decimal discount = 0, int vat = 20, Recurrence recurrence = Recurrence.None) =>
        new(null, "Kalem", qty, ProductUnit.Piece, price, discount, vat, recurrence);

    [Fact]
    public void Totals_apply_line_discount_then_general_discount_and_vat_per_line()
    {
        // 2 × 1.000 −10% = 1.800 ; 3 × 333,33 = 999,99 ; general −5%
        var quote = NewQuote(5, Line(2, 1_000m, 10), Line(3, 333.33m, 0, 10));

        Assert.Equal(2_799.99m, quote.Subtotal);
        // 1.800 → 1.710 (VAT 20% = 342) ; 999,99 → 949,99 (VAT 10% = 95,00)
        Assert.Equal(140.00m, quote.DiscountTotal);
        Assert.Equal(437.00m, quote.VatTotal);
        Assert.Equal(2_659.99m, quote.NetTotal);
        Assert.Equal(3_096.99m, quote.GrandTotal);
        Assert.Equal("TRY", quote.Currency);
    }

    [Fact]
    public void Rounding_is_half_away_from_zero_per_line()
    {
        var quote = NewQuote(0, Line(1, 10.005m, 0, 20)); // unit price rounds to 10,01
        Assert.Equal(10.01m, quote.Subtotal);
        Assert.Equal(2.00m, quote.VatTotal); // 2,002 → 2,00
        Assert.Equal(12.01m, quote.GrandTotal);
    }

    [Fact]
    public void Only_drafts_change_and_only_sent_quotes_are_decided()
    {
        var quote = NewQuote(0, Line(1, 100m));
        Assert.Throws<InvalidOperationException>(() => quote.Accept(null, Now));

        quote.MarkSent(Now);
        Assert.Throws<InvalidOperationException>(() => quote.ReplaceLines([Line(1, 1m)]));
        Assert.Throws<InvalidOperationException>(() => quote.Reject(" ", Now));

        quote.Accept("Telefonda onaylandı", Now);
        Assert.Equal((QuoteStatus.Accepted, Now), (quote.Status, quote.DecidedAtUtc));
        Assert.Throws<InvalidOperationException>(() => quote.Reject("x", Now));
        Assert.Throws<InvalidOperationException>(() => quote.CreateRevision(Day, Day));
    }

    [Fact]
    public void An_empty_quote_cannot_be_sent_and_validity_cannot_precede_issue()
    {
        Assert.Throws<InvalidOperationException>(() => NewQuote().MarkSent(Now));
        Assert.Throws<InvalidOperationException>(() => new Quote("X", 0, Guid.NewGuid(),
            new QuoteHeader(null, "t", null, null, "TRY", Day, Day.AddDays(-1), 0, null, null)));
    }

    [Fact]
    public void A_revision_copies_lines_supersedes_the_original_and_can_be_undone()
    {
        var quote = NewQuote(10, Line(2, 50m, 0, 20, Recurrence.Monthly), Line(1, 500m));
        quote.MarkSent(Now);
        quote.Reject("Pahalı", Now);

        var revision = quote.CreateRevision(Day.AddDays(2), Day.AddDays(32));

        Assert.Equal((QuoteStatus.Superseded, 1, "TKL-2026-0001-R1"), (quote.Status, revision.Revision, revision.DisplayNumber));
        Assert.Equal(QuoteStatus.Draft, revision.Status);
        Assert.Equal(quote.GrandTotal, revision.GrandTotal);
        Assert.Equal([Recurrence.Monthly, Recurrence.None], revision.Lines.Select(l => l.Recurrence));

        quote.RestoreFromSuperseded();
        Assert.Equal(QuoteStatus.Rejected, quote.Status);
    }

    [Fact]
    public void Expired_only_applies_to_sent_quotes()
    {
        var quote = NewQuote(0, Line(1, 1m));
        Assert.False(quote.IsExpired(Day.AddDays(60)));
        quote.MarkSent(Now);
        Assert.False(quote.IsExpired(Day.AddDays(30)));
        Assert.True(quote.IsExpired(Day.AddDays(31)));
    }

    [Fact]
    public void Email_encodes_every_value_and_lists_totals()
    {
        var line = new QuoteLineResponse(Guid.NewGuid(), 1, null, "<script>alert(1)</script>", 1, ProductUnit.Month, 1_000m, 0, 20, Recurrence.Monthly, 1_000m, 1_000m, 200m);
        var quote = new QuoteResponse(Guid.NewGuid(), "TKL-2026-0001", 0, "TKL-2026-0001", Guid.NewGuid(), "Müşteri", null, null,
            "Bakım <b>paketi</b>", "Ali & Veli", "a@b.com", "TRY", Day, Day.AddDays(30), 0, "Not\nikinci satır", null, QuoteStatus.Sent, false,
            1_000m, 0, 1_000m, 200m, 1_200m, [new VatBreakdown(20, 1_000m, 200m)], 1_000m, 0, [line], [], "Ajans \"X\"", Now, Now, null, null);

        var (html, text) = QuoteEmail.Render("Ajans \"X\"", quote, "<img src=x onerror=alert(1)>");

        Assert.DoesNotContain("<script>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<img", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>paketi", html, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", html, StringComparison.Ordinal);
        Assert.Contains("Ali &amp; Veli", html, StringComparison.Ordinal);
        Assert.Contains("Not<br>ikinci satır", html, StringComparison.Ordinal);
        Assert.Contains("1.200,00 TRY", html, StringComparison.Ordinal);
        Assert.Contains(" / ay", text, StringComparison.Ordinal);
        Assert.Equal("[Ajans \"X\"] Teklif TKL-2026-0001: Bakım <b>paketi</b>", QuoteEmail.Subject("Ajans \"X\"", quote));
    }

    [Fact]
    public void Validators_reject_bad_vat_rates_quantities_and_dates()
    {
        var lineValidator = new QuoteLineRequestValidator();
        var quoteValidator = new QuoteRequestValidator();
        var line = new QuoteLineRequest(null, "Tasarım", 1, ProductUnit.Hour, 100m, null, 20, Recurrence.None);

        Assert.True(lineValidator.Validate(line).IsValid);
        Assert.False(lineValidator.Validate(line with { VatRate = 18 }).IsValid);
        Assert.False(lineValidator.Validate(line with { Quantity = 0 }).IsValid);
        Assert.False(lineValidator.Validate(line with { Quantity = 1.2345m }).IsValid);
        Assert.False(lineValidator.Validate(line with { DiscountPercent = 101 }).IsValid);
        Assert.False(quoteValidator.Validate(new QuoteRequest(Guid.NewGuid(), null, "t", null, null, null, Day, Day.AddDays(-1), null, null, null, [line])).IsValid);
        Assert.False(quoteValidator.Validate(new QuoteRequest(Guid.NewGuid(), null, "t", null, "not-an-email", null, null, null, null, null, null, [line])).IsValid);
        Assert.False(new SalesSettingsRequestValidator().Validate(new SalesSettingsRequest("TK-L", 30, null)).IsValid);
    }
}
