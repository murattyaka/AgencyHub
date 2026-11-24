using AgencyHub.Modules.Crm.Contracts;
using AgencyHub.Modules.Crm.Domain;
using AgencyHub.Modules.Crm.Infrastructure;
using AgencyHub.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Crm.Application;

internal sealed class OpportunityDirectory : IOpportunityDirectory
{
    private readonly CrmModuleDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _timeProvider;

    public OpportunityDirectory(CrmModuleDbContext db, ICurrentUser currentUser, TimeProvider timeProvider)
    {
        _db = db;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
    }

    public async Task<OpportunityInfo?> FindAsync(Guid opportunityId, CancellationToken cancellationToken) =>
        await _db.Opportunities.AsNoTracking()
            .Where(o => o.Id == opportunityId)
            .Select(o => new OpportunityInfo(o.Id, o.ClientId, o.Title, o.Stage == OpportunityStage.Won || o.Stage == OpportunityStage.Lost))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task RecordQuoteAsync(Guid opportunityId, QuoteMilestone milestone, string quoteNumber, decimal netAmount, string currency, CancellationToken cancellationToken)
    {
        var opportunity = await _db.Opportunities.SingleOrDefaultAsync(o => o.Id == opportunityId, cancellationToken);
        if (opportunity is null)
        {
            return;
        }

        var now = _timeProvider.GetUtcNow();
        string subject;
        switch (milestone)
        {
            case QuoteMilestone.Sent:
                subject = $"Teklif gönderildi: {quoteNumber}";
                if (!opportunity.IsClosed)
                {
                    opportunity.Update(opportunity.Title, netAmount, currency, opportunity.OwnerUserId, opportunity.ExpectedCloseDate, opportunity.Notes, null);
                    if (opportunity.Stage is OpportunityStage.Discovery or OpportunityStage.NeedsAnalysis)
                    {
                        opportunity.MoveTo(OpportunityStage.Proposal, null, now);
                    }
                }

                break;
            case QuoteMilestone.Accepted:
                subject = $"Teklif kabul edildi: {quoteNumber}";
                if (opportunity.Stage != OpportunityStage.Lost)
                {
                    opportunity.Update(opportunity.Title, netAmount, currency, opportunity.OwnerUserId, opportunity.ExpectedCloseDate, opportunity.Notes, null);
                    opportunity.MoveTo(OpportunityStage.Won, null, now);
                }

                break;
            default:
                subject = $"Teklif reddedildi: {quoteNumber}";
                break;
        }

        _db.Activities.Add(new Activity(ActivityType.Email, Lead.Cut(subject, Activity.SubjectMaxLength), null, null, true,
            _currentUser.UserId, null, opportunity.Id, opportunity.ClientId, null, now));
        await _db.SaveChangesAsync(cancellationToken);
    }
}
