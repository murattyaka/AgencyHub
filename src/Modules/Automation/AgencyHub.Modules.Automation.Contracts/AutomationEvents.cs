namespace AgencyHub.Modules.Automation.Contracts;

/// <summary>Event types other modules may publish. Each type has a field catalog in the Automation module.</summary>
public static class AutomationEventTypes
{
    public const string WebsiteDown = "website.down";
    public const string WebsiteRecovered = "website.recovered";
    public const string LeadCreated = "lead.created";
    public const string QuoteAccepted = "quote.accepted";
    public const string TaskCompleted = "task.completed";
    public const string InvoiceIssued = "invoice.issued";

    /// <summary>A sales invoice became overdue (first day after its due date, still open; data as invoice.issued + daysOverdue).</summary>
    public const string InvoiceOverdue = "invoice.overdue";

    /// <summary>A site's valid SSL certificate has 30 days or less left (data: websiteId, websiteName, url, daysLeft, expiresOn).</summary>
    public const string SslExpiring = "ssl.expiring";

    /// <summary>A domain registration (RDAP) has 30 days or less left (data: websiteId, domain, daysLeft, expiresOn, registrar).</summary>
    public const string DomainExpiring = "domain.expiring";

    /// <summary>A public form was submitted (data: formId, formName, submissionId, leadId + the form's own field keys).</summary>
    public const string FormSubmitted = "form.submitted";
}

/// <summary>Payment state of an invoice as seen by workflows (value of the "paymentStatus" field).</summary>
public static class InvoicePaymentStatus
{
    public const string Unpaid = "Unpaid";
    public const string PartiallyPaid = "PartiallyPaid";
    public const string Paid = "Paid";
    public const string Cancelled = "Cancelled";
}

/// <summary>
/// Re-reads the live values of an event's record (e.g. an invoice's open amount) when a workflow continues after a
/// wait or an approval, so "3 gün sonra hâlâ ödenmediyse" checks today's state, not the state at the event.
/// Called inside the event's tenant scope. Inject as <c>IEnumerable&lt;IAutomationDataRefresher&gt;</c>.
/// </summary>
public interface IAutomationDataRefresher
{
    /// <summary>Event type this refresher understands, one of <see cref="AutomationEventTypes"/>.</summary>
    string EventType { get; }

    /// <param name="data">The event data as stored (ids included).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Fields whose current values replace the stored ones; null when the record no longer exists.</returns>
    Task<IReadOnlyDictionary<string, string?>?> RefreshAsync(IReadOnlyDictionary<string, string?> data, CancellationToken cancellationToken);
}

/// <param name="Type">One of <see cref="AutomationEventTypes"/>.</param>
/// <param name="SourceKey">Stable key of the occurrence, e.g. "incident:{id}" (max 150 characters); the same key is stored once.</param>
/// <param name="Data">Field values as plain text (numbers in invariant culture). Ids end with "Id".</param>
public sealed record AutomationEvent(string Type, string SourceKey, IReadOnlyDictionary<string, string?> Data);

/// <summary>
/// Reports a business event to the current agency's workflows. Must be called inside a tenant scope, after the
/// business change was saved. Never throws: a failing automation store must not break the business operation.
/// Inject as <c>IEnumerable&lt;IAutomationEventPublisher&gt;</c> so the module stays optional.
/// </summary>
public interface IAutomationEventPublisher
{
    Task PublishAsync(AutomationEvent automationEvent, CancellationToken cancellationToken);
}
