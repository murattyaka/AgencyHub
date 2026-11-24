using AgencyHub.SharedKernel.Domain;
using AgencyHub.SharedKernel.Tenancy;

namespace AgencyHub.Modules.Finance.Domain;

internal enum BillingPeriod
{
    Monthly = 1,
    Yearly = 2,
}

internal enum SubscriptionStatus
{
    Active = 1,
    Paused = 2,
    Ended = 3,
}

internal sealed record SubscriptionValues(
    string Title,
    BillingPeriod Period,
    string Currency,
    DateOnly StartDate,
    DateOnly? EndDate,
    decimal DiscountPercent,
    bool AutoIssue,
    string? Notes);

/// <summary>
/// A recurring service (maintenance, hosting) billed every month or year. Each period is invoiced once:
/// <see cref="NextInvoiceDate"/> is the start of the next period to bill. The invoice of a period is either a draft
/// (checked and issued by a person) or issued automatically (<see cref="AutoIssue"/>).
/// </summary>
internal sealed class Subscription : Entity, ITenantOwned, IAuditableEntity
{
    public const int TitleMaxLength = 200;
    public const int MaxLines = 50;
    public const int ErrorMaxLength = 500;

    private readonly List<SubscriptionLine> _lines = [];

    private Subscription()
    {
    }

    public Subscription(Guid clientId, SubscriptionValues values, Guid? quoteId = null)
    {
        ClientId = clientId;
        QuoteId = quoteId;
        Status = SubscriptionStatus.Active;
        Update(values);
        NextInvoiceDate = values.StartDate;
    }

    public Guid AgencyId { get; private set; }

    public Guid ClientId { get; private set; }

    public Guid? QuoteId { get; private set; }

    public string Title { get; private set; } = string.Empty;

    public BillingPeriod Period { get; private set; }

    public string Currency { get; private set; } = Money.BaseCurrency;

    public DateOnly StartDate { get; private set; }

    /// <summary>Last day of service (inclusive); null = until cancelled.</summary>
    public DateOnly? EndDate { get; private set; }

    public decimal DiscountPercent { get; private set; }

    public bool AutoIssue { get; private set; }

    public string? Notes { get; private set; }

    public SubscriptionStatus Status { get; private set; }

    /// <summary>Start of the next period to invoice; null when nothing is left to bill.</summary>
    public DateOnly? NextInvoiceDate { get; private set; }

    public DateOnly? LastInvoicedPeriodStart { get; private set; }

    /// <summary>Why the last automatic run could not create the invoice (e.g. no exchange rate); cleared on success.</summary>
    public string? LastError { get; private set; }

    public DateTimeOffset? RenewalTaskCreatedAtUtc { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public IReadOnlyList<SubscriptionLine> Lines => _lines;

    public bool IsDue(DateOnly today) => Status == SubscriptionStatus.Active && NextInvoiceDate is { } next && next <= today;

    /// <summary>The period starting at <paramref name="start"/>, cut at the end date.</summary>
    public (DateOnly Start, DateOnly End) PeriodAt(DateOnly start)
    {
        var end = NextAfter(start).AddDays(-1);
        return (start, EndDate is { } last && last < end ? last : end);
    }

    /// <summary>
    /// First period start after <paramref name="date"/>, always counted from the start date so a subscription that
    /// starts on the 31st bills on the last day of short months and returns to the 31st afterwards.
    /// </summary>
    private DateOnly NextAfter(DateOnly date)
    {
        var k = Period == BillingPeriod.Monthly
            ? ((date.Year - StartDate.Year) * 12) + date.Month - StartDate.Month
            : date.Year - StartDate.Year;
        for (k = Math.Max(k, 0); ; k++)
        {
            var candidate = Period == BillingPeriod.Monthly ? StartDate.AddMonths(k) : StartDate.AddYears(k);
            if (candidate > date)
            {
                return candidate;
            }
        }
    }

    public void Update(SubscriptionValues values)
    {
        if (values.EndDate is { } end && end < values.StartDate)
        {
            throw new InvalidOperationException("The end date cannot be before the start date.");
        }

        if (LastInvoicedPeriodStart is not null && (values.StartDate != StartDate || values.Period != Period || Money.Currency(values.Currency) != Currency))
        {
            throw new InvalidOperationException("Start date, period and currency cannot change after the first invoice.");
        }

        Title = values.Title.Trim();
        Period = values.Period;
        Currency = Money.Currency(values.Currency);
        StartDate = values.StartDate;
        EndDate = values.EndDate;
        DiscountPercent = Math.Clamp(values.DiscountPercent, 0, 100);
        AutoIssue = values.AutoIssue;
        Notes = Money.Clean(values.Notes);
        if (LastInvoicedPeriodStart is null)
        {
            NextInvoiceDate = values.StartDate;
        }

        EndIfFinished();
    }

    public void ReplaceLines(IReadOnlyList<InvoiceLineValues> lines)
    {
        if (lines.Count is 0 or > MaxLines)
        {
            throw new InvalidOperationException($"A subscription needs 1–{MaxLines} lines.");
        }

        _lines.Clear();
        for (var i = 0; i < lines.Count; i++)
        {
            _lines.Add(new SubscriptionLine(i + 1, lines[i]));
        }
    }

    /// <summary>Records that the period starting at <paramref name="periodStart"/> was invoiced and moves to the next one.</summary>
    public void MarkInvoiced(DateOnly periodStart)
    {
        if (NextInvoiceDate != periodStart)
        {
            throw new InvalidOperationException("This period is not the next one to invoice.");
        }

        LastInvoicedPeriodStart = periodStart;
        NextInvoiceDate = NextAfter(periodStart);
        LastError = null;
        EndIfFinished();
    }

    public void RecordError(string error) => LastError = error.Length <= ErrorMaxLength ? error : error[..ErrorMaxLength];

    public void Pause()
    {
        if (Status != SubscriptionStatus.Active)
        {
            throw new InvalidOperationException("Only active subscriptions can be paused.");
        }

        Status = SubscriptionStatus.Paused;
    }

    /// <summary>Resumes billing; periods missed while paused are skipped (billing continues from the current period).</summary>
    public void Resume(DateOnly today)
    {
        if (Status != SubscriptionStatus.Paused)
        {
            throw new InvalidOperationException("Only paused subscriptions can be resumed.");
        }

        Status = SubscriptionStatus.Active;
        while (NextInvoiceDate is { } next && NextAfter(next) <= today)
        {
            NextInvoiceDate = NextAfter(next);
        }

        EndIfFinished();
    }

    /// <summary>Sets the last day of service; a period that started before it is still billed (no proration).</summary>
    public void End(DateOnly lastDay)
    {
        if (Status == SubscriptionStatus.Ended)
        {
            throw new InvalidOperationException("The subscription has already ended.");
        }

        EndDate = lastDay < StartDate ? StartDate : lastDay;
        EndIfFinished();
    }

    public void MarkRenewalTask(DateTimeOffset now) => RenewalTaskCreatedAtUtc ??= now;

    private void EndIfFinished()
    {
        if (EndDate is { } end && NextInvoiceDate is { } next && next > end)
        {
            NextInvoiceDate = null;
        }

        if (NextInvoiceDate is null)
        {
            Status = SubscriptionStatus.Ended;
        }
    }
}

internal sealed class SubscriptionLine : Entity, ITenantOwned
{
    private SubscriptionLine()
    {
    }

    public SubscriptionLine(int sortOrder, InvoiceLineValues values)
    {
        SortOrder = sortOrder;
        ProductId = values.ProductId;
        Description = values.Description.Trim();
        Quantity = values.Quantity;
        Unit = values.Unit;
        UnitPrice = Money.Round(values.UnitPrice);
        DiscountPercent = Math.Clamp(values.DiscountPercent, 0, 100);
        VatRate = values.VatRate;
    }

    public Guid AgencyId { get; private set; }

    public Guid SubscriptionId { get; private set; }

    public int SortOrder { get; private set; }

    public Guid? ProductId { get; private set; }

    public string Description { get; private set; } = string.Empty;

    public decimal Quantity { get; private set; }

    public InvoiceUnit Unit { get; private set; }

    public decimal UnitPrice { get; private set; }

    public decimal DiscountPercent { get; private set; }

    public int VatRate { get; private set; }

    public InvoiceLineValues ToValues() => new(ProductId, Description, Quantity, Unit, UnitPrice, DiscountPercent, VatRate);
}

/// <summary>Payment reminder stages, relative to the due date.</summary>
internal enum ReminderStage
{
    /// <summary>3 days before the due date.</summary>
    Upcoming = 1,

    /// <summary>Due date reached (until 6 days late).</summary>
    Due = 2,

    /// <summary>7–29 days late.</summary>
    Overdue7 = 3,

    /// <summary>30 days or more late.</summary>
    Overdue30 = 4,
}

/// <summary>A payment reminder sent to the client for one invoice and stage (sent at most once per stage).</summary>
internal sealed class InvoiceReminder : Entity, ITenantOwned
{
    private InvoiceReminder()
    {
    }

    public InvoiceReminder(Guid invoiceId, ReminderStage stage, string recipient, DateTimeOffset sentAtUtc)
    {
        InvoiceId = invoiceId;
        Stage = stage;
        Recipient = recipient;
        SentAtUtc = sentAtUtc;
    }

    public Guid AgencyId { get; private set; }

    public Guid InvoiceId { get; private set; }

    public ReminderStage Stage { get; private set; }

    /// <summary>E-mail address (personal data – KVKK).</summary>
    public string Recipient { get; private set; } = string.Empty;

    public DateTimeOffset SentAtUtc { get; private set; }

    /// <summary>The stage that applies on <paramref name="today"/> for an invoice due on <paramref name="due"/>, or null.</summary>
    public static ReminderStage? StageFor(DateOnly due, DateOnly today)
    {
        var days = today.DayNumber - due.DayNumber;
        return days switch
        {
            >= -3 and < 0 => ReminderStage.Upcoming,
            >= 0 and < 7 => ReminderStage.Due,
            >= 7 and < 30 => ReminderStage.Overdue7,
            >= 30 => ReminderStage.Overdue30,
            _ => null,
        };
    }
}

/// <summary>Per-agency bookkeeping of the daily automation run (one row per agency).</summary>
internal sealed class AutomationState : Entity, ITenantOwned
{
    public Guid AgencyId { get; private set; }

    public DateOnly? LastRunDate { get; private set; }

    public DateTimeOffset? LastRunAtUtc { get; private set; }

    public string? LastSummary { get; private set; }

    public void Ran(DateOnly date, DateTimeOffset now, string summary)
    {
        LastRunDate = date;
        LastRunAtUtc = now;
        LastSummary = summary.Length <= 500 ? summary : summary[..500];
    }
}
