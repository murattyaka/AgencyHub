namespace AgencyHub.Modules.Crm.Contracts;

/// <summary>
/// Lets automations (e.g. overdue invoices, expiring quotes) open a follow-up task in the CRM. Tenant-scoped.
/// Idempotent: a second call with the same <see cref="CrmFollowUp.SourceKey"/> does nothing.
/// </summary>
/// <param name="Name">Person or company name (required).</param>
/// <param name="Company">Company, optional.</param>
/// <param name="Email">E-mail, optional (must be valid when given).</param>
/// <param name="Phone">Phone, optional.</param>
/// <param name="Notes">Free text (e.g. the form answers).</param>
public sealed record CrmLeadInput(string Name, string? Company, string? Email, string? Phone, string? Notes);

/// <summary>Creates CRM leads for other modules (public forms, ADR-046) with the same rules and events as the API.</summary>
public interface ICrmLeadWriter
{
    /// <returns>The new lead's id. Source "Web sitesi", status "Yeni", no owner.</returns>
    Task<Guid> CreateLeadAsync(CrmLeadInput input, CancellationToken cancellationToken);
}

public interface ICrmFollowUpWriter
{
    /// <returns>True when a new activity was created, false when one already existed for the source key.</returns>
    Task<bool> CreateFollowUpAsync(CrmFollowUp followUp, CancellationToken cancellationToken);
}

/// <param name="ClientId">Client the task is about.</param>
/// <param name="OpportunityId">Optional deal it belongs to.</param>
/// <param name="Subject">Short title.</param>
/// <param name="Body">Details.</param>
/// <param name="DueAtUtc">When the task is due.</param>
/// <param name="OwnerUserId">Responsible user (null = unassigned).</param>
/// <param name="SourceKey">Stable key of the trigger, e.g. "invoice-overdue:{invoiceId}" (max 100 characters).</param>
public sealed record CrmFollowUp(Guid ClientId, Guid? OpportunityId, string Subject, string? Body, DateTimeOffset DueAtUtc, Guid? OwnerUserId, string SourceKey);
