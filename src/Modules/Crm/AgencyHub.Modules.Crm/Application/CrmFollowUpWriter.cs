using AgencyHub.Modules.Crm.Contracts;
using AgencyHub.Modules.Crm.Domain;
using AgencyHub.Modules.Crm.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Crm.Application;

/// <summary>Contract adapter: leads from public forms go through the API's validation and publish "lead.created".</summary>
internal sealed class CrmLeadWriter : ICrmLeadWriter
{
    private readonly CrmService _service;

    public CrmLeadWriter(CrmService service) => _service = service;

    public async Task<Guid> CreateLeadAsync(CrmLeadInput input, CancellationToken cancellationToken)
    {
        static string? Cut(string? value, int max) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim() is var v && v.Length <= max ? v : v[..max];

        var request = new LeadRequest(
            Cut(input.Name, Lead.NameMaxLength) ?? "Form başvurusu",
            Cut(input.Company, Lead.CompanyMaxLength),
            Cut(input.Email, Lead.EmailMaxLength),
            Cut(input.Phone, Lead.PhoneMaxLength),
            LeadSource.Website,
            LeadStatus.New,
            null,
            null,
            Cut(input.Notes, Lead.NotesMaxLength));
        return (await _service.CreateLeadAsync(request, cancellationToken)).Id;
    }
}

/// <summary>Creates automation tasks ("Task" activities) once per source key.</summary>
internal sealed class CrmFollowUpWriter : ICrmFollowUpWriter
{
    private readonly CrmModuleDbContext _db;
    private readonly TimeProvider _timeProvider;

    public CrmFollowUpWriter(CrmModuleDbContext db, TimeProvider timeProvider)
    {
        _db = db;
        _timeProvider = timeProvider;
    }

    public async Task<bool> CreateFollowUpAsync(CrmFollowUp followUp, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(followUp);
        var key = followUp.SourceKey.Length <= Activity.SourceKeyMaxLength ? followUp.SourceKey : followUp.SourceKey[..Activity.SourceKeyMaxLength];
        if (await _db.Activities.AnyAsync(a => a.SourceKey == key, cancellationToken))
        {
            return false;
        }

        var activity = new Activity(ActivityType.Task, Lead.Cut(followUp.Subject, Activity.SubjectMaxLength),
            followUp.Body is null ? null : Lead.Cut(followUp.Body, Activity.BodyMaxLength), followUp.DueAtUtc, false,
            followUp.OwnerUserId, null, followUp.OpportunityId, followUp.ClientId, null, _timeProvider.GetUtcNow());
        activity.MarkAutomated(key);
        _db.Activities.Add(activity);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException)
        {
            _db.Entry(activity).State = EntityState.Detached; // created concurrently (unique source key)
            return false;
        }
    }
}
