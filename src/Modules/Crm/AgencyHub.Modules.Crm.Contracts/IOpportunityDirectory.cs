namespace AgencyHub.Modules.Crm.Contracts;

/// <summary>Opportunity access for other modules (e.g. quotes). Always scoped to the current tenant.</summary>
public interface IOpportunityDirectory
{
    /// <summary>Null for unknown ids and for opportunities of other agencies.</summary>
    Task<OpportunityInfo?> FindAsync(Guid opportunityId, CancellationToken cancellationToken);

    /// <summary>
    /// Reflects a quote milestone on the opportunity: Sent moves an early-stage deal to "Proposal" and takes over the amount,
    /// Accepted marks it won with the quote's net amount, Rejected only logs. Every milestone is written to the sales history.
    /// Unknown or closed opportunities are ignored (Accepted on a lost deal is logged only).
    /// </summary>
    Task RecordQuoteAsync(Guid opportunityId, QuoteMilestone milestone, string quoteNumber, decimal netAmount, string currency, CancellationToken cancellationToken);
}

public sealed record OpportunityInfo(Guid Id, Guid ClientId, string Title, bool IsClosed);

public enum QuoteMilestone
{
    Sent = 1,
    Accepted = 2,
    Rejected = 3,
}
