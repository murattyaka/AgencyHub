using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Client.Contracts;
using AgencyHub.Modules.Crm.Domain;
using AgencyHub.Modules.Crm.Infrastructure;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Project.Contracts;
using AgencyHub.Modules.Website.Contracts;
using AgencyHub.SharedKernel.Errors;
using AgencyHub.SharedKernel.Pagination;
using AgencyHub.SharedKernel.Security;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Crm.Application;

/// <summary>
/// CRM (F1): leads, opportunity pipeline, activities, client contacts and the client 360° overview.
/// Every query goes through the tenant filter; references into other modules are validated via their contracts.
/// </summary>
internal sealed class CrmService
{
    private const int PipelineItemsPerStage = 50;

    private readonly CrmModuleDbContext _db;
    private readonly IClientDirectory _clients;
    private readonly IClientProvisioning _clientProvisioning;
    private readonly IProjectDirectory _projects;
    private readonly IWebsiteDirectory _websites;
    private readonly IActionDirectory _actions;
    private readonly IAgencyMemberDirectory _members;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _timeProvider;
    private readonly IValidator<LeadRequest> _leadValidator;
    private readonly IValidator<OpportunityRequest> _opportunityValidator;
    private readonly IValidator<ActivityRequest> _activityValidator;
    private readonly IValidator<ContactRequest> _contactValidator;
    private readonly IValidator<ReasonRequest> _reasonValidator;
    private readonly IEnumerable<IAutomationEventPublisher> _automation;

    public CrmService(
        CrmModuleDbContext db,
        IClientDirectory clients,
        IClientProvisioning clientProvisioning,
        IProjectDirectory projects,
        IWebsiteDirectory websites,
        IActionDirectory actions,
        IAgencyMemberDirectory members,
        ICurrentUser currentUser,
        TimeProvider timeProvider,
        IValidator<LeadRequest> leadValidator,
        IValidator<OpportunityRequest> opportunityValidator,
        IValidator<ActivityRequest> activityValidator,
        IValidator<ContactRequest> contactValidator,
        IValidator<ReasonRequest> reasonValidator,
        IEnumerable<IAutomationEventPublisher> automation)
    {
        _db = db;
        _clients = clients;
        _clientProvisioning = clientProvisioning;
        _projects = projects;
        _websites = websites;
        _actions = actions;
        _members = members;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
        _leadValidator = leadValidator;
        _opportunityValidator = opportunityValidator;
        _activityValidator = activityValidator;
        _contactValidator = contactValidator;
        _reasonValidator = reasonValidator;
        _automation = automation;
    }

    private DateTimeOffset Now => _timeProvider.GetUtcNow();

    private DateTimeOffset MonthStart => new(Now.Year, Now.Month, 1, 0, 0, 0, TimeSpan.Zero);

    // ---- Leads -----------------------------------------------------------------------------------

    public async Task<PagedResult<LeadResponse>> LeadsAsync(LeadListQuery query, CancellationToken ct)
    {
        var leads = _db.Leads.AsNoTracking();
        if (query.Status is { } status)
        {
            leads = leads.Where(l => l.Status == status);
        }
        else if (query.IncludeClosed != true)
        {
            leads = leads.Where(l => l.Status != LeadStatus.Converted && l.Status != LeadStatus.Lost);
        }

        if (query.OwnerId is { } owner)
        {
            leads = leads.Where(l => l.OwnerUserId == owner);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            leads = leads.Where(l => l.Name.Contains(term) || (l.Company != null && l.Company.Contains(term)) || (l.Email != null && l.Email.Contains(term)));
        }

        var page = await leads.OrderByDescending(l => l.CreatedAtUtc).ThenBy(l => l.Id)
            .ToPagedResultAsync(Paging(query.Page, query.PageSize), ct);
        var members = await MemberNamesAsync(ct);
        return new PagedResult<LeadResponse>(page.Items.Select(l => ToResponse(l, members)).ToList(), page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<LeadResponse> GetLeadAsync(Guid id, CancellationToken ct) =>
        ToResponse(await FindLeadAsync(id, tracking: false, ct), await MemberNamesAsync(ct));

    public async Task<LeadResponse> CreateLeadAsync(LeadRequest request, CancellationToken ct)
    {
        await _leadValidator.ValidateAndThrowAsync(request, ct);
        await EnsureAssignableAsync(request.OwnerUserId, ct);
        var lead = new Lead(ToValues(request));
        _db.Leads.Add(lead);
        await _db.SaveChangesAsync(ct);
        var response = ToResponse(lead, await MemberNamesAsync(ct));
        await PublishLeadCreatedAsync(response, ct);
        return response;
    }

    private async Task PublishLeadCreatedAsync(LeadResponse lead, CancellationToken ct)
    {
        var data = new Dictionary<string, string?>
        {
            ["leadId"] = lead.Id.ToString(),
            ["leadName"] = lead.Name,
            ["company"] = lead.Company,
            ["email"] = lead.Email,
            ["phone"] = lead.Phone,
            ["source"] = lead.Source.ToString(),
            ["ownerName"] = lead.OwnerName,
            ["ownerUserId"] = lead.OwnerUserId?.ToString(),
            ["estimatedValue"] = lead.EstimatedValue?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["leadStatus"] = lead.Status.ToString(),
        };
        foreach (var publisher in _automation)
        {
            await publisher.PublishAsync(new AutomationEvent(AutomationEventTypes.LeadCreated, $"lead:{lead.Id}", data), ct);
        }
    }

    public async Task<LeadResponse> UpdateLeadAsync(Guid id, LeadRequest request, CancellationToken ct)
    {
        await _leadValidator.ValidateAndThrowAsync(request, ct);
        await EnsureAssignableAsync(request.OwnerUserId, ct);
        var lead = await FindLeadAsync(id, tracking: true, ct);
        Guard(() => lead.Update(ToValues(request)));
        await _db.SaveChangesAsync(ct);
        return ToResponse(lead, await MemberNamesAsync(ct));
    }

    /// <summary>
    /// Won lead → client (new or existing) + primary contact from the lead's person + optional opportunity.
    /// The lead's activities move to the client so the history is not lost.
    /// </summary>
    public async Task<ConvertLeadResponse> ConvertLeadAsync(Guid id, ConvertLeadRequest request, CancellationToken ct)
    {
        var lead = await FindLeadAsync(id, tracking: true, ct);
        if (lead.IsClosed)
        {
            throw new BusinessRuleException("The lead is already closed.");
        }

        Guid clientId;
        if (request.ExistingClientId is { } existing)
        {
            if (!await _clients.ExistsAsync(existing, ct))
            {
                throw new BusinessRuleException("The client does not exist.");
            }

            clientId = existing;
        }
        else
        {
            clientId = await _clientProvisioning.CreateAsync(lead.ClientName, lead.Name, lead.Email, lead.Notes, ct);
        }

        var hasPrimary = await _db.Contacts.AnyAsync(c => c.ClientId == clientId && c.IsPrimary, ct);
        var contact = new Contact(clientId, lead.Name, null, lead.Email, lead.Phone, isPrimary: !hasPrimary, notes: null);
        _db.Contacts.Add(contact);

        Opportunity? opportunity = null;
        if (request.CreateOpportunity)
        {
            var title = string.IsNullOrWhiteSpace(request.OpportunityTitle) ? $"{lead.ClientName} – yeni iş" : request.OpportunityTitle.Trim();
            var amount = request.Amount ?? lead.EstimatedValue ?? 0;
            if (amount < 0 || title.Length > Opportunity.TitleMaxLength)
            {
                throw new BusinessRuleException("Invalid opportunity title or amount.");
            }

            opportunity = new Opportunity(clientId, title, amount, "TRY", lead.OwnerUserId ?? _currentUser.UserId, null, null, lead.Id);
            _db.Opportunities.Add(opportunity);
        }

        foreach (var activity in await _db.Activities.Where(a => a.LeadId == lead.Id).ToListAsync(ct))
        {
            activity.AttachToClient(clientId, opportunity?.Id);
        }

        lead.MarkConverted(clientId, opportunity?.Id, Now);
        await _db.SaveChangesAsync(ct);
        return new ConvertLeadResponse(clientId, opportunity?.Id, contact.Id);
    }

    public async Task<LeadResponse> LoseLeadAsync(Guid id, ReasonRequest request, CancellationToken ct)
    {
        await _reasonValidator.ValidateAndThrowAsync(request, ct);
        var lead = await FindLeadAsync(id, tracking: true, ct);
        Guard(() => lead.MarkLost(request.Reason, Now));
        await _db.SaveChangesAsync(ct);
        return ToResponse(lead, await MemberNamesAsync(ct));
    }

    public async Task<LeadResponse> ReopenLeadAsync(Guid id, CancellationToken ct)
    {
        var lead = await FindLeadAsync(id, tracking: true, ct);
        Guard(lead.Reopen);
        await _db.SaveChangesAsync(ct);
        return ToResponse(lead, await MemberNamesAsync(ct));
    }

    public async Task DeleteLeadAsync(Guid id, CancellationToken ct)
    {
        var lead = await FindLeadAsync(id, tracking: true, ct);
        if (lead.Status == LeadStatus.Converted)
        {
            throw new ConflictException("A converted lead is part of the client's history and cannot be deleted.");
        }

        await _db.Activities.Where(a => a.LeadId == id && a.ClientId == null).ExecuteDeleteAsync(ct);
        _db.Leads.Remove(lead);
        await _db.SaveChangesAsync(ct);
    }

    // ---- Opportunities ---------------------------------------------------------------------------

    public async Task<PagedResult<OpportunityResponse>> OpportunitiesAsync(OpportunityListQuery query, CancellationToken ct)
    {
        var opportunities = _db.Opportunities.AsNoTracking();
        if (query.Stage is { } stage)
        {
            opportunities = opportunities.Where(o => o.Stage == stage);
        }
        else if (query.IncludeClosed != true)
        {
            opportunities = opportunities.Where(o => o.Stage != OpportunityStage.Won && o.Stage != OpportunityStage.Lost);
        }

        if (query.ClientId is { } client)
        {
            opportunities = opportunities.Where(o => o.ClientId == client);
        }

        if (query.OwnerId is { } owner)
        {
            opportunities = opportunities.Where(o => o.OwnerUserId == owner);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            opportunities = opportunities.Where(o => o.Title.Contains(term));
        }

        var page = await opportunities.OrderBy(o => o.ExpectedCloseDate == null).ThenBy(o => o.ExpectedCloseDate).ThenByDescending(o => o.CreatedAtUtc).ThenBy(o => o.Id)
            .ToPagedResultAsync(Paging(query.Page, query.PageSize), ct);
        var names = await NamesAsync(page.Items, ct);
        return new PagedResult<OpportunityResponse>(page.Items.Select(o => ToResponse(o, names)).ToList(), page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<OpportunityResponse> GetOpportunityAsync(Guid id, CancellationToken ct)
    {
        var opportunity = await FindOpportunityAsync(id, tracking: false, ct);
        return ToResponse(opportunity, await NamesAsync([opportunity], ct));
    }

    public async Task<PipelineResponse> PipelineAsync(Guid? ownerId, CancellationToken ct)
    {
        var all = _db.Opportunities.AsNoTracking();
        if (ownerId is { } owner)
        {
            all = all.Where(o => o.OwnerUserId == owner);
        }

        var monthStart = MonthStart;
        var open = await all.Where(o => o.Stage != OpportunityStage.Won && o.Stage != OpportunityStage.Lost).ToListAsync(ct);
        var closedThisMonth = await all.Where(o => o.ClosedAtUtc >= monthStart && (o.Stage == OpportunityStage.Won || o.Stage == OpportunityStage.Lost)).ToListAsync(ct);
        var names = await NamesAsync(open, ct);

        var stages = new[] { OpportunityStage.Discovery, OpportunityStage.NeedsAnalysis, OpportunityStage.Proposal, OpportunityStage.Negotiation }
            .Select(stage =>
            {
                var items = open.Where(o => o.Stage == stage).OrderBy(o => o.ExpectedCloseDate ?? DateOnly.MaxValue).ThenByDescending(o => o.Amount).ToList();
                return new PipelineStage(stage, items.Count, Totals(items, o => o.Amount), Totals(items, o => o.WeightedAmount),
                    items.Take(PipelineItemsPerStage).Select(o => ToResponse(o, names)).ToList());
            })
            .ToList();

        var won = closedThisMonth.Where(o => o.Stage == OpportunityStage.Won).ToList();
        var lost = closedThisMonth.Count - won.Count;
        return new PipelineResponse(
            stages,
            Totals(open, o => o.Amount),
            Totals(open, o => o.WeightedAmount),
            won.Count,
            Totals(won, o => o.Amount),
            lost,
            closedThisMonth.Count == 0 ? null : (int)Math.Round(won.Count * 100.0 / closedThisMonth.Count));
    }

    public async Task<OpportunityResponse> CreateOpportunityAsync(OpportunityRequest request, CancellationToken ct)
    {
        await _opportunityValidator.ValidateAndThrowAsync(request, ct);
        await EnsureClientAsync(request.ClientId, ct);
        await EnsureAssignableAsync(request.OwnerUserId, ct);
        var opportunity = new Opportunity(request.ClientId, request.Title, request.Amount, request.Currency ?? "TRY", request.OwnerUserId, request.ExpectedCloseDate, request.Notes, null);
        if (request.Probability is { } p)
        {
            opportunity.Update(request.Title, request.Amount, request.Currency ?? "TRY", request.OwnerUserId, request.ExpectedCloseDate, request.Notes, p);
        }

        _db.Opportunities.Add(opportunity);
        await _db.SaveChangesAsync(ct);
        return ToResponse(opportunity, await NamesAsync([opportunity], ct));
    }

    /// <summary>The client of an opportunity is fixed; everything else can change.</summary>
    public async Task<OpportunityResponse> UpdateOpportunityAsync(Guid id, OpportunityRequest request, CancellationToken ct)
    {
        await _opportunityValidator.ValidateAndThrowAsync(request, ct);
        await EnsureAssignableAsync(request.OwnerUserId, ct);
        var opportunity = await FindOpportunityAsync(id, tracking: true, ct);
        if (request.ClientId != opportunity.ClientId)
        {
            throw new BusinessRuleException("The client of an opportunity cannot be changed.");
        }

        opportunity.Update(request.Title, request.Amount, request.Currency ?? opportunity.Currency, request.OwnerUserId, request.ExpectedCloseDate, request.Notes, request.Probability);
        await _db.SaveChangesAsync(ct);
        return ToResponse(opportunity, await NamesAsync([opportunity], ct));
    }

    /// <summary>Moves the deal on the board. Stage changes are logged as activities (sales history).</summary>
    public async Task<OpportunityResponse> MoveStageAsync(Guid id, StageRequest request, CancellationToken ct)
    {
        if (!Enum.IsDefined(request.Stage))
        {
            throw new BusinessRuleException("Unknown stage.");
        }

        var opportunity = await FindOpportunityAsync(id, tracking: true, ct);
        var previous = opportunity.Stage;
        var changed = false;
        Guard(() => changed = opportunity.MoveTo(request.Stage, request.LostReason, Now));
        if (changed)
        {
            var note = request.Stage == OpportunityStage.Lost ? $"Neden: {opportunity.LostReason}" : null;
            _db.Activities.Add(new Activity(ActivityType.Note, $"Aşama: {StageLabel(previous)} → {StageLabel(request.Stage)}", note, null, true,
                _currentUser.UserId, null, opportunity.Id, opportunity.ClientId, null, Now));
            await _db.SaveChangesAsync(ct);
        }

        return ToResponse(opportunity, await NamesAsync([opportunity], ct));
    }

    public async Task DeleteOpportunityAsync(Guid id, CancellationToken ct)
    {
        var opportunity = await FindOpportunityAsync(id, tracking: true, ct);
        if (opportunity.Stage == OpportunityStage.Won)
        {
            throw new ConflictException("A won opportunity is part of the sales history and cannot be deleted.");
        }

        foreach (var activity in await _db.Activities.Where(a => a.OpportunityId == id).ToListAsync(ct))
        {
            if (activity.ClientId is null)
            {
                _db.Activities.Remove(activity);
            }
        }

        _db.Opportunities.Remove(opportunity);
        await _db.SaveChangesAsync(ct);
    }

    // ---- Activities ------------------------------------------------------------------------------

    public async Task<PagedResult<ActivityResponse>> ActivitiesAsync(ActivityListQuery query, CancellationToken ct)
    {
        var now = Now;
        var dayStart = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var dayEnd = dayStart.AddDays(1);
        var activities = _db.Activities.AsNoTracking();

        if (query.LeadId is { } lead)
        {
            activities = activities.Where(a => a.LeadId == lead);
        }

        if (query.OpportunityId is { } opportunity)
        {
            activities = activities.Where(a => a.OpportunityId == opportunity);
        }

        if (query.ClientId is { } client)
        {
            activities = activities.Where(a => a.ClientId == client);
        }

        if (query.Mine == true && _currentUser.UserId is { } me)
        {
            activities = activities.Where(a => a.OwnerUserId == me);
        }

        var view = (query.View ?? "log").ToLowerInvariant();
        activities = view switch
        {
            "open" => activities.Where(a => a.CompletedAtUtc == null && a.DueAtUtc != null),
            "overdue" => activities.Where(a => a.CompletedAtUtc == null && a.DueAtUtc < now),
            "today" => activities.Where(a => a.CompletedAtUtc == null && a.DueAtUtc >= dayStart && a.DueAtUtc < dayEnd),
            "upcoming" => activities.Where(a => a.CompletedAtUtc == null && a.DueAtUtc >= now),
            "log" => activities,
            _ => throw new BusinessRuleException("Unknown activity view."),
        };

        var ordered = view == "log"
            ? activities.OrderByDescending(a => a.CompletedAtUtc ?? a.DueAtUtc ?? a.CreatedAtUtc).ThenBy(a => a.Id)
            : activities.OrderBy(a => a.DueAtUtc).ThenBy(a => a.Id);
        var page = await ordered.ToPagedResultAsync(Paging(query.Page, query.PageSize), ct);
        return new PagedResult<ActivityResponse>(await ToResponsesAsync(page.Items, ct), page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<ActivityResponse> CreateActivityAsync(ActivityRequest request, CancellationToken ct)
    {
        await _activityValidator.ValidateAndThrowAsync(request, ct);
        await EnsureAssignableAsync(request.OwnerUserId, ct);
        var (clientId, opportunityId, leadId, contactId) = await ResolveActivityLinksAsync(request, ct);
        var activity = new Activity(request.Type, request.Subject, request.Body, request.DueAtUtc, request.Completed,
            request.OwnerUserId ?? _currentUser.UserId, leadId, opportunityId, clientId, contactId, Now);
        _db.Activities.Add(activity);
        await _db.SaveChangesAsync(ct);
        return (await ToResponsesAsync([activity], ct))[0];
    }

    public async Task<ActivityResponse> UpdateActivityAsync(Guid id, ActivityRequest request, CancellationToken ct)
    {
        await _activityValidator.ValidateAndThrowAsync(request, ct);
        await EnsureAssignableAsync(request.OwnerUserId, ct);
        var activity = await _db.Activities.SingleOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Activity", id);
        activity.Update(request.Subject, request.Body, request.DueAtUtc, request.OwnerUserId ?? activity.OwnerUserId);
        if (request.Completed)
        {
            activity.Complete(Now);
        }

        await _db.SaveChangesAsync(ct);
        return (await ToResponsesAsync([activity], ct))[0];
    }

    public async Task<ActivityResponse> CompleteActivityAsync(Guid id, CancellationToken ct)
    {
        var activity = await _db.Activities.SingleOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Activity", id);
        activity.Complete(Now);
        await _db.SaveChangesAsync(ct);
        return (await ToResponsesAsync([activity], ct))[0];
    }

    public async Task DeleteActivityAsync(Guid id, CancellationToken ct)
    {
        var activity = await _db.Activities.SingleOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Activity", id);
        _db.Activities.Remove(activity);
        await _db.SaveChangesAsync(ct);
    }

    // ---- Contacts --------------------------------------------------------------------------------

    public async Task<IReadOnlyList<ContactResponse>> ContactsAsync(Guid clientId, CancellationToken ct)
    {
        await EnsureClientAsync(clientId, ct);
        return await _db.Contacts.AsNoTracking().Where(c => c.ClientId == clientId)
            .OrderByDescending(c => c.IsPrimary).ThenBy(c => c.FullName)
            .Select(c => new ContactResponse(c.Id, c.ClientId, c.FullName, c.Title, c.Email, c.Phone, c.IsPrimary, c.Notes))
            .ToListAsync(ct);
    }

    public async Task<ContactResponse> CreateContactAsync(ContactRequest request, CancellationToken ct)
    {
        await _contactValidator.ValidateAndThrowAsync(request, ct);
        await EnsureClientAsync(request.ClientId, ct);
        if (request.IsPrimary)
        {
            await ClearPrimaryAsync(request.ClientId, null, ct);
        }

        var contact = new Contact(request.ClientId, request.FullName, request.Title, request.Email, request.Phone, request.IsPrimary, request.Notes);
        _db.Contacts.Add(contact);
        await _db.SaveChangesAsync(ct);
        return ToResponse(contact);
    }

    public async Task<ContactResponse> UpdateContactAsync(Guid id, ContactRequest request, CancellationToken ct)
    {
        await _contactValidator.ValidateAndThrowAsync(request, ct);
        var contact = await _db.Contacts.SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Contact", id);
        if (request.ClientId != contact.ClientId)
        {
            throw new BusinessRuleException("A contact cannot be moved to another client.");
        }

        if (request.IsPrimary)
        {
            await ClearPrimaryAsync(contact.ClientId, contact.Id, ct);
        }

        contact.Update(request.FullName, request.Title, request.Email, request.Phone, request.IsPrimary, request.Notes);
        await _db.SaveChangesAsync(ct);
        return ToResponse(contact);
    }

    /// <summary>Deleting a contact (e.g. a KVKK erasure request) keeps activities but drops the link to the person.</summary>
    public async Task DeleteContactAsync(Guid id, CancellationToken ct)
    {
        var contact = await _db.Contacts.SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Contact", id);
        await _db.Activities.Where(a => a.ContactId == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.ContactId, (Guid?)null), ct);
        _db.Contacts.Remove(contact);
        await _db.SaveChangesAsync(ct);
    }

    // ---- Summary and client 360° -------------------------------------------------------------------

    public async Task<CrmSummaryResponse> SummaryAsync(CancellationToken ct)
    {
        var now = Now;
        var monthStart = MonthStart;
        var dayStart = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var dayEnd = dayStart.AddDays(1);
        var me = _currentUser.UserId;

        var openLeads = await _db.Leads.CountAsync(l => l.Status != LeadStatus.Converted && l.Status != LeadStatus.Lost, ct);
        var newLeads = await _db.Leads.CountAsync(l => l.CreatedAtUtc >= monthStart, ct);
        var open = await _db.Opportunities.AsNoTracking().Where(o => o.Stage != OpportunityStage.Won && o.Stage != OpportunityStage.Lost).ToListAsync(ct);
        var won = await _db.Opportunities.AsNoTracking().Where(o => o.Stage == OpportunityStage.Won && o.ClosedAtUtc >= monthStart).ToListAsync(ct);
        var overdue = await _db.Activities.CountAsync(a => a.CompletedAtUtc == null && a.DueAtUtc < now, ct);
        var today = await _db.Activities.CountAsync(a => a.CompletedAtUtc == null && a.DueAtUtc >= dayStart && a.DueAtUtc < dayEnd, ct);
        var mine = me is null ? 0 : await _db.Activities.CountAsync(a => a.CompletedAtUtc == null && a.DueAtUtc != null && a.OwnerUserId == me, ct);

        return new CrmSummaryResponse(openLeads, newLeads, open.Count, Totals(open, o => o.Amount), Totals(open, o => o.WeightedAmount), won.Count, Totals(won, o => o.Amount), overdue, today, mine);
    }

    public async Task<ClientOverviewResponse> ClientOverviewAsync(Guid clientId, CancellationToken ct)
    {
        var client = (await _clients.GetSummariesAsync([clientId], ct)).SingleOrDefault() ?? throw new NotFoundException("Client", clientId);
        var contacts = await ContactsAsync(clientId, ct);

        var opportunities = await _db.Opportunities.AsNoTracking().Where(o => o.ClientId == clientId).OrderByDescending(o => o.CreatedAtUtc).ToListAsync(ct);
        var names = await NamesAsync(opportunities, ct);

        // History = done or plain log entries; planned follow-ups are listed separately.
        var recent = await _db.Activities.AsNoTracking().Where(a => a.ClientId == clientId && (a.CompletedAtUtc != null || a.DueAtUtc == null))
            .OrderByDescending(a => a.CompletedAtUtc ?? a.DueAtUtc ?? a.CreatedAtUtc).Take(20).ToListAsync(ct);
        var openActivities = await _db.Activities.AsNoTracking().Where(a => a.ClientId == clientId && a.CompletedAtUtc == null && a.DueAtUtc != null)
            .OrderBy(a => a.DueAtUtc).Take(20).ToListAsync(ct);

        var projects = await _projects.ListForClientAsync(clientId, ct);
        var projectIds = projects.Select(p => p.Id).ToHashSet();
        var websites = (await _websites.GetSummariesAsync(null, ct)).Where(w => projectIds.Contains(w.ProjectId)).ToList();
        var siteIds = websites.Select(w => w.Id).ToHashSet();
        var actions = (await _actions.ListOpenAsync(500, ct)).Where(a => siteIds.Contains(a.WebsiteId)).ToList();

        var projectInfos = projects.Select(p => new ClientProjectInfo(p.Id, p.Name, p.Status,
            websites.Where(w => w.ProjectId == p.Id).Select(w => new ClientWebsiteInfo(w.Id, w.Name, w.Url,
                actions.Count(a => a.WebsiteId == w.Id),
                actions.Count(a => a.WebsiteId == w.Id && a.Severity is FindingSeverity.Critical or FindingSeverity.High))).ToList())).ToList();

        var openOpportunities = opportunities.Where(o => !o.IsClosed).ToList();
        return new ClientOverviewResponse(
            client.Id, client.Name, client.ContactName, client.ContactEmail, client.Notes, client.IsActive, client.CreatedAtUtc,
            contacts,
            opportunities.Select(o => ToResponse(o, names)).ToList(),
            await ToResponsesAsync(recent, ct),
            await ToResponsesAsync(openActivities, ct),
            projectInfos,
            Totals(openOpportunities, o => o.Amount),
            Totals(opportunities.Where(o => o.Stage == OpportunityStage.Won).ToList(), o => o.Amount));
    }

    public async Task<IReadOnlyList<AssignableUser>> AssignableUsersAsync(CancellationToken ct) =>
        (await _members.GetActiveMembersAsync(ct)).Where(m => m.Role != AgencyRole.Viewer).Select(m => new AssignableUser(m.UserId, m.DisplayName)).ToList();

    // ---- Helpers ---------------------------------------------------------------------------------

    private static PageRequest Paging(int? page, int? pageSize) => new() { Page = page ?? 1, PageSize = pageSize ?? PageRequest.DefaultPageSize };

    private static LeadValues ToValues(LeadRequest r) => new(r.Name, r.Company, r.Email, r.Phone, r.Source, r.Status, r.OwnerUserId, r.EstimatedValue, r.Notes);

    internal static IReadOnlyList<MoneyTotal> Totals(IEnumerable<Opportunity> items, Func<Opportunity, decimal> amount) =>
        items.GroupBy(o => o.Currency).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new MoneyTotal(g.Key, g.Sum(amount))).ToList();

    internal static string StageLabel(OpportunityStage stage) => stage switch
    {
        OpportunityStage.Discovery => "İlk görüşme",
        OpportunityStage.NeedsAnalysis => "İhtiyaç analizi",
        OpportunityStage.Proposal => "Teklif",
        OpportunityStage.Negotiation => "Pazarlık",
        OpportunityStage.Won => "Kazanıldı",
        _ => "Kaybedildi",
    };

    /// <summary>Domain invariants surface as 422 instead of 500.</summary>
    private static void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (InvalidOperationException ex)
        {
            throw new BusinessRuleException(ex.Message);
        }
    }

    private async Task<Lead> FindLeadAsync(Guid id, bool tracking, CancellationToken ct) =>
        await (tracking ? _db.Leads : _db.Leads.AsNoTracking()).SingleOrDefaultAsync(l => l.Id == id, ct) ?? throw new NotFoundException("Lead", id);

    private async Task<Opportunity> FindOpportunityAsync(Guid id, bool tracking, CancellationToken ct) =>
        await (tracking ? _db.Opportunities : _db.Opportunities.AsNoTracking()).SingleOrDefaultAsync(o => o.Id == id, ct) ?? throw new NotFoundException("Opportunity", id);

    private async Task EnsureClientAsync(Guid clientId, CancellationToken ct)
    {
        if (!await _clients.ExistsAsync(clientId, ct))
        {
            throw new NotFoundException("Client", clientId);
        }
    }

    private async Task EnsureAssignableAsync(Guid? userId, CancellationToken ct)
    {
        if (userId is { } id && (await AssignableUsersAsync(ct)).All(u => u.UserId != id))
        {
            throw new BusinessRuleException("The owner must be an active member of the agency who may edit (not a viewer).");
        }
    }

    private async Task ClearPrimaryAsync(Guid clientId, Guid? except, CancellationToken ct)
    {
        foreach (var other in await _db.Contacts.Where(c => c.ClientId == clientId && c.IsPrimary && c.Id != except).ToListAsync(ct))
        {
            other.ClearPrimary();
        }
    }

    /// <summary>Validates every link inside the tenant; an opportunity implies its client, a lead stays a lead.</summary>
    private async Task<(Guid? ClientId, Guid? OpportunityId, Guid? LeadId, Guid? ContactId)> ResolveActivityLinksAsync(ActivityRequest request, CancellationToken ct)
    {
        Guid? clientId = request.ClientId;
        if (request.OpportunityId is { } oid)
        {
            var opportunity = await FindOpportunityAsync(oid, tracking: false, ct);
            if (clientId is { } c && c != opportunity.ClientId)
            {
                throw new BusinessRuleException("The opportunity belongs to another client.");
            }

            clientId = opportunity.ClientId;
        }
        else if (clientId is { } cid)
        {
            await EnsureClientAsync(cid, ct);
        }

        if (request.LeadId is { } lid)
        {
            var lead = await FindLeadAsync(lid, tracking: false, ct);
            clientId ??= lead.ConvertedClientId;
        }

        if (request.ContactId is { } contactId)
        {
            var contact = await _db.Contacts.AsNoTracking().SingleOrDefaultAsync(c => c.Id == contactId, ct) ?? throw new NotFoundException("Contact", contactId);
            if (contact.ClientId != clientId)
            {
                throw new BusinessRuleException("The contact belongs to another client.");
            }
        }

        return (clientId, request.OpportunityId, request.LeadId, request.ContactId);
    }

    private async Task<Dictionary<Guid, string>> MemberNamesAsync(CancellationToken ct) =>
        (await _members.GetActiveMembersAsync(ct)).ToDictionary(m => m.UserId, m => m.DisplayName);

    private sealed record Names(Dictionary<Guid, string> Members, Dictionary<Guid, string> Clients);

    private async Task<Names> NamesAsync(IReadOnlyCollection<Opportunity> opportunities, CancellationToken ct)
    {
        var clientIds = opportunities.Select(o => o.ClientId).Distinct().ToList();
        var clients = (await _clients.GetSummariesAsync(clientIds, ct)).ToDictionary(c => c.Id, c => c.Name);
        return new Names(await MemberNamesAsync(ct), clients);
    }

    private OpportunityResponse ToResponse(Opportunity o, Names names) => new(
        o.Id, o.ClientId, names.Clients.GetValueOrDefault(o.ClientId), o.Title, o.Stage, o.Amount, o.Currency, o.Probability, o.WeightedAmount,
        o.ExpectedCloseDate, !o.IsClosed && o.ExpectedCloseDate is { } d && d < DateOnly.FromDateTime(Now.UtcDateTime),
        o.OwnerUserId, o.OwnerUserId is { } owner ? names.Members.GetValueOrDefault(owner) : null,
        o.Notes, o.LostReason, o.SourceLeadId, o.CreatedAtUtc, o.ClosedAtUtc);

    private static LeadResponse ToResponse(Lead l, Dictionary<Guid, string> members) => new(
        l.Id, l.Name, l.Company, l.Email, l.Phone, l.Source, l.Status, l.OwnerUserId, l.OwnerUserId is { } o ? members.GetValueOrDefault(o) : null,
        l.EstimatedValue, l.Notes, l.LostReason, l.ConvertedClientId, l.ConvertedOpportunityId, l.CreatedAtUtc, l.ClosedAtUtc);

    private static ContactResponse ToResponse(Contact c) => new(c.Id, c.ClientId, c.FullName, c.Title, c.Email, c.Phone, c.IsPrimary, c.Notes);

    private async Task<IReadOnlyList<ActivityResponse>> ToResponsesAsync(IReadOnlyCollection<Activity> activities, CancellationToken ct)
    {
        if (activities.Count == 0)
        {
            return [];
        }

        var members = await MemberNamesAsync(ct);
        var leadIds = activities.Where(a => a.LeadId.HasValue).Select(a => a.LeadId!.Value).Distinct().ToList();
        var opportunityIds = activities.Where(a => a.OpportunityId.HasValue).Select(a => a.OpportunityId!.Value).Distinct().ToList();
        var contactIds = activities.Where(a => a.ContactId.HasValue).Select(a => a.ContactId!.Value).Distinct().ToList();
        var clientIds = activities.Where(a => a.ClientId.HasValue).Select(a => a.ClientId!.Value).Distinct().ToList();

        var leads = await _db.Leads.AsNoTracking().Where(l => leadIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Company ?? l.Name, ct);
        var opportunities = await _db.Opportunities.AsNoTracking().Where(o => opportunityIds.Contains(o.Id)).ToDictionaryAsync(o => o.Id, o => o.Title, ct);
        var contacts = await _db.Contacts.AsNoTracking().Where(c => contactIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.FullName, ct);
        var clients = (await _clients.GetSummariesAsync(clientIds, ct)).ToDictionary(c => c.Id, c => c.Name);
        var now = Now;

        return activities.Select(a => new ActivityResponse(
            a.Id, a.Type, a.Subject, a.Body, a.DueAtUtc, a.CompletedAtUtc, a.IsOverdue(now),
            a.OwnerUserId, a.OwnerUserId is { } o ? members.GetValueOrDefault(o) : null,
            a.LeadId, a.LeadId is { } l ? leads.GetValueOrDefault(l) : null,
            a.OpportunityId, a.OpportunityId is { } op ? opportunities.GetValueOrDefault(op) : null,
            a.ClientId, a.ClientId is { } c ? clients.GetValueOrDefault(c) : null,
            a.ContactId, a.ContactId is { } ci ? contacts.GetValueOrDefault(ci) : null,
            a.CreatedAtUtc)).ToList();
    }
}

/// <summary>Blocks deleting a client that still has CRM data (contacts, opportunities, activities).</summary>
internal sealed class CrmClientReferenceCheck : IClientReferenceCheck
{
    private readonly CrmModuleDbContext _db;

    public CrmClientReferenceCheck(CrmModuleDbContext db)
    {
        _db = db;
    }

    public async Task<string?> FindBlockingReferenceAsync(Guid clientId, CancellationToken cancellationToken)
    {
        if (await _db.Opportunities.AnyAsync(o => o.ClientId == clientId, cancellationToken))
        {
            return "The client has CRM opportunities. Archive the client instead of deleting it.";
        }

        if (await _db.Contacts.AnyAsync(c => c.ClientId == clientId, cancellationToken) || await _db.Activities.AnyAsync(a => a.ClientId == clientId, cancellationToken))
        {
            return "The client has CRM contacts or activities. Archive the client instead of deleting it.";
        }

        return null;
    }
}
