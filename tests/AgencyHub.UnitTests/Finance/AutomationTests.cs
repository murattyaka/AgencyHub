using AgencyHub.Modules.Finance.Application;
using AgencyHub.Modules.Finance.Domain;

namespace AgencyHub.UnitTests.Finance;

public sealed class AutomationTests
{
    private static readonly DateOnly Jan31 = new(2026, 1, 31);

    private static Subscription Monthly(DateOnly start, DateOnly? end = null)
    {
        var s = new Subscription(Guid.NewGuid(), new SubscriptionValues("Bakım", BillingPeriod.Monthly, "TRY", start, end, 0, false, null));
        s.ReplaceLines([new InvoiceLineValues(null, "Web sitesi bakımı", 1, InvoiceUnit.Month, 2_500m, 0, 20)]);
        return s;
    }

    [Fact]
    public void Monthly_periods_follow_the_calendar_and_are_billed_once()
    {
        var s = Monthly(Jan31);
        Assert.True(s.IsDue(Jan31));
        Assert.False(s.IsDue(Jan31.AddDays(-1)));
        Assert.Equal((Jan31, new DateOnly(2026, 2, 27)), s.PeriodAt(Jan31)); // 31 Jan + 1 month = 28 Feb → period ends the day before

        s.MarkInvoiced(Jan31);
        Assert.Equal(new DateOnly(2026, 2, 28), s.NextInvoiceDate);
        Assert.Throws<InvalidOperationException>(() => s.MarkInvoiced(Jan31)); // the same period twice
        s.MarkInvoiced(new DateOnly(2026, 2, 28));
        Assert.Equal(new DateOnly(2026, 3, 31), s.NextInvoiceDate); // back to the 31st, no drift
    }

    [Fact]
    public void Yearly_period_and_end_date_cut_the_last_period_and_end_the_subscription()
    {
        var start = new DateOnly(2026, 3, 1);
        var yearly = new Subscription(Guid.NewGuid(), new SubscriptionValues("Hosting", BillingPeriod.Yearly, "TRY", start, null, 0, true, null));
        Assert.Equal((start, new DateOnly(2027, 2, 28)), yearly.PeriodAt(start));

        var s = Monthly(start, end: new DateOnly(2026, 4, 15));
        Assert.Equal((new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 15)), s.PeriodAt(new DateOnly(2026, 4, 1)));
        s.MarkInvoiced(start);
        s.MarkInvoiced(new DateOnly(2026, 4, 1));
        Assert.Equal((SubscriptionStatus.Ended, (DateOnly?)null), (s.Status, s.NextInvoiceDate));
    }

    [Fact]
    public void Pausing_skips_the_missed_periods_and_end_stops_billing()
    {
        var s = Monthly(new DateOnly(2026, 1, 1));
        s.MarkInvoiced(new DateOnly(2026, 1, 1));
        s.Pause();
        Assert.False(s.IsDue(new DateOnly(2026, 6, 1)));
        Assert.Throws<InvalidOperationException>(() => s.Pause());

        s.Resume(new DateOnly(2026, 5, 20));
        Assert.Equal(new DateOnly(2026, 5, 1), s.NextInvoiceDate); // February–April were not billed

        s.End(new DateOnly(2026, 4, 30));
        Assert.Equal(SubscriptionStatus.Ended, s.Status);
        Assert.Throws<InvalidOperationException>(() => s.End(new DateOnly(2026, 4, 30)));
    }

    [Fact]
    public void Start_period_and_currency_are_fixed_after_the_first_invoice()
    {
        var s = Monthly(new DateOnly(2026, 1, 1));
        s.Update(new SubscriptionValues("Bakım+", BillingPeriod.Monthly, "TRY", new DateOnly(2026, 2, 1), null, 10, true, "not"));
        Assert.Equal(new DateOnly(2026, 2, 1), s.NextInvoiceDate);

        s.MarkInvoiced(new DateOnly(2026, 2, 1));
        Assert.Throws<InvalidOperationException>(() => s.Update(new SubscriptionValues("Bakım", BillingPeriod.Yearly, "TRY", new DateOnly(2026, 2, 1), null, 0, false, null)));
        s.Update(new SubscriptionValues("Bakım (yeni fiyat)", BillingPeriod.Monthly, "TRY", new DateOnly(2026, 2, 1), null, 0, false, null)); // title/discount still editable
        Assert.Throws<InvalidOperationException>(() => s.ReplaceLines([]));
    }

    [Theory]
    [InlineData(-4, 0)]
    [InlineData(-3, 1)]
    [InlineData(-1, 1)]
    [InlineData(0, 2)]
    [InlineData(6, 2)]
    [InlineData(7, 3)]
    [InlineData(29, 3)]
    [InlineData(30, 4)]
    [InlineData(400, 4)]
    public void Reminder_stage_depends_on_days_past_due(int daysPastDue, int expectedStage)
    {
        var due = new DateOnly(2026, 11, 1);
        Assert.Equal(expectedStage == 0 ? null : (ReminderStage)expectedStage, InvoiceReminder.StageFor(due, due.AddDays(daysPastDue)));
    }

    [Fact]
    public void Reminder_email_is_encoded_and_shows_the_open_amount()
    {
        var invoice = new Invoice(InvoiceKind.Sales, Guid.NewGuid(),
            new InvoiceHeader(new BillingValues("<b>Kötü</b> Ltd.", null, null, null, null, "a@b.test"), "TRY", 1m, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 10), 0, null));
        invoice.ReplaceLines([new InvoiceLineValues(null, "Hizmet", 1, InvoiceUnit.Piece, 1_000m, 0, 20)]);
        invoice.Issue("FTR-2026-000009", DateTimeOffset.UtcNow);
        invoice.ApplyPayment(200m);

        var (subject, html, text) = ReminderEmail.Render("Ajans & Co", invoice, ReminderStage.Overdue7, new DateOnly(2026, 11, 20), "IBAN: TR00");

        Assert.Contains("FTR-2026-000009", subject, StringComparison.Ordinal);
        Assert.Contains("1.000,00 TRY", html, StringComparison.Ordinal); // 1.200 − 200 paid
        Assert.Contains("10 gün", text, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>Kötü</b>", html, StringComparison.Ordinal);
        Assert.Contains("Ajans &amp; Co", html, StringComparison.Ordinal);
    }

    [Fact]
    public void The_overdue_event_has_the_invoice_fields_days_overdue_and_one_key_per_invoice()
    {
        var invoice = new Invoice(InvoiceKind.Sales, Guid.NewGuid(),
            new InvoiceHeader(new BillingValues("Lale Ltd.", null, null, null, null, null), "TRY", 1m, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 10), 0, null));
        invoice.ReplaceLines([new InvoiceLineValues(null, "Hizmet", 1, InvoiceUnit.Piece, 1_000m, 0, 20)]);
        invoice.Issue("FTR-2026-000011", DateTimeOffset.UtcNow);
        invoice.ApplyPayment(200m);

        var first = InvoiceAutomationData.OverdueEvent(invoice, new DateOnly(2026, 11, 11));
        var later = InvoiceAutomationData.OverdueEvent(invoice, new DateOnly(2026, 11, 14));

        Assert.Equal("invoice.overdue", first.Type);
        Assert.Equal(first.SourceKey, later.SourceKey); // the same invoice is stored once
        Assert.True(first.SourceKey.Length <= 150);
        Assert.Equal("1", first.Data["daysOverdue"]);
        Assert.Equal("4", later.Data["daysOverdue"]);
        Assert.Equal("10.11.2026", first.Data["dueDate"]);
        Assert.Equal("1000", first.Data["openAmount"]); // 1.200 gross - 200 paid
        Assert.Equal("PartiallyPaid", first.Data["paymentStatus"]);
        Assert.Equal("FTR-2026-000011", first.Data["invoiceNumber"]);
    }

    [Fact]
    public void Subscription_invoice_link_is_only_for_drafts()
    {
        var invoice = new Invoice(InvoiceKind.Sales, Guid.NewGuid(),
            new InvoiceHeader(new BillingValues("A", null, null, null, null, null), "TRY", 1m, Jan31, Jan31, 0, null));
        invoice.ReplaceLines([new InvoiceLineValues(null, "Hizmet", 1, InvoiceUnit.Month, 100m, 0, 20)]);
        var subscription = Guid.NewGuid();
        invoice.LinkToSubscription(subscription, Jan31, Jan31.AddDays(27));
        Assert.Equal((subscription, Jan31), (invoice.SubscriptionId, invoice.PeriodStart!.Value));
        invoice.Issue("FTR-2026-000010", DateTimeOffset.UtcNow);
        Assert.Throws<InvalidOperationException>(() => invoice.LinkToSubscription(subscription, Jan31, Jan31));
    }
}
