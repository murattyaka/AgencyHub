using System.Globalization;
using System.Net;
using AgencyHub.Infrastructure;
using AgencyHub.Infrastructure.Email;
using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Customization.Contracts;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Project.Contracts;
using AgencyHub.Modules.Website.Contracts;
using AgencyHub.Modules.Work.Contracts;
using AgencyHub.Modules.Work.Domain;
using AgencyHub.Modules.Work.Infrastructure;
using AgencyHub.SharedKernel.Errors;
using AgencyHub.SharedKernel.Pagination;
using AgencyHub.SharedKernel.Security;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AgencyHub.SharedKernel;

namespace AgencyHub.Modules.Work.Application;

internal sealed record WorkItemListQuery(
    int? Page,
    int? PageSize,
    WorkItemStatus? Status,
    Guid? AssigneeId,
    Guid? WebsiteId,
    Guid? ProjectId,
    bool? Mine,
    bool? Overdue,
    bool? IncludeClosed,
    string? Search,
    string? FieldKey = null,
    string? FieldValue = null);

internal sealed record WorkItemRequest(
    string Title,
    string? Description,
    WorkItemType Type,
    WorkItemStatus Status,
    WorkItemPriority Priority,
    Guid? AssigneeUserId,
    DateOnly? DueDate,
    Guid? ProjectId,
    Guid? WebsiteId,
    decimal? EstimatedHours,
    decimal? Cost);

internal sealed record CommentRequest(string Text);

internal sealed record LogTimeRequest(decimal Hours, string? Note);

internal sealed record WorkItemResponse(
    Guid Id,
    string Title,
    string? Description,
    WorkItemType Type,
    WorkItemStatus Status,
    WorkItemPriority Priority,
    Guid? AssigneeUserId,
    string? AssigneeName,
    DateOnly? DueDate,
    bool IsOverdue,
    Guid? ProjectId,
    string? ProjectName,
    Guid? WebsiteId,
    string? WebsiteName,
    Guid? SourceActionId,
    decimal? EstimatedHours,
    decimal SpentHours,
    decimal? Cost,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc,
    DateTimeOffset? CompletedAtUtc);

internal sealed record WorkItemEventResponse(
    Guid Id,
    WorkItemEventKind Kind,
    Guid? ActorUserId,
    string? ActorName,
    DateTimeOffset AtUtc,
    string? OldValue,
    string? NewValue,
    string? Comment,
    decimal? Hours);

internal sealed record WorkItemDetailResponse(WorkItemResponse Item, IReadOnlyList<WorkItemEventResponse> History);

internal sealed record ProjectWorkSummary(Guid ProjectId, string ProjectName, int OpenItems, decimal SpentHours, decimal TotalCost);

internal sealed record WorkSummaryResponse(
    int Todo,
    int InProgress,
    int Review,
    int Overdue,
    int AssignedToMeOpen,
    int DueThisWeek,
    IReadOnlyList<ProjectWorkSummary> Projects);

internal sealed record AssigneeResponse(Guid UserId, string DisplayName, AgencyRole Role);

internal sealed class WorkItemRequestValidator : AbstractValidator<WorkItemRequest>
{
    public WorkItemRequestValidator()
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(WorkItem.TitleMaxLength);
        RuleFor(x => x.Description).MaximumLength(WorkItem.DescriptionMaxLength);
        RuleFor(x => x.Type).IsInEnum();
        RuleFor(x => x.Status).IsInEnum();
        RuleFor(x => x.Priority).IsInEnum();
        RuleFor(x => x.EstimatedHours).InclusiveBetween(0, 10_000).When(x => x.EstimatedHours.HasValue);
        RuleFor(x => x.Cost).InclusiveBetween(0, 1_000_000_000).When(x => x.Cost.HasValue);
    }
}

internal sealed class CommentRequestValidator : AbstractValidator<CommentRequest>
{
    public CommentRequestValidator()
    {
        RuleFor(x => x.Text).NotEmpty().MaximumLength(WorkItemEvent.CommentMaxLength);
    }
}

internal sealed class LogTimeRequestValidator : AbstractValidator<LogTimeRequest>
{
    public LogTimeRequestValidator()
    {
        RuleFor(x => x.Hours).GreaterThan(0).LessThanOrEqualTo(24);
        RuleFor(x => x.Note).MaximumLength(WorkItemEvent.CommentMaxLength);
    }
}

internal sealed class WorkItemListQueryValidator : AbstractValidator<WorkItemListQuery>
{
    public WorkItemListQueryValidator()
    {
        RuleFor(x => x.Status).IsInEnum().When(x => x.Status.HasValue);
        RuleFor(x => x.Search).MaximumLength(100);
        RuleFor(x => x.FieldKey).MaximumLength(60);
        RuleFor(x => x.FieldValue).MaximumLength(200);
    }
}

/// <summary>Tasks and improvements (V6): CRUD, assignment, history, comments, time and cost tracking.</summary>
internal sealed partial class WorkService
{
    private readonly WorkModuleDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IAgencyMemberDirectory _members;
    private readonly IWebsiteDirectory _websites;
    private readonly IProjectDirectory _projects;
    private readonly IActionDirectory _actions;
    private readonly IEmailSender _email;
    private readonly IOptions<WebClientOptions> _webClient;
    private readonly TimeProvider _timeProvider;
    private readonly IValidator<WorkItemRequest> _validator;
    private readonly IValidator<CommentRequest> _commentValidator;
    private readonly IValidator<LogTimeRequest> _timeValidator;
    private readonly IValidator<WorkItemListQuery> _listValidator;
    private readonly ILogger<WorkService> _logger;
    private readonly IEnumerable<IAutomationEventPublisher> _automation;
    private readonly IEnumerable<ICustomFieldFinder> _fieldFinders;
    private readonly IEnumerable<ICustomValueCleaner> _valueCleaners;

    public WorkService(
        WorkModuleDbContext db,
        ICurrentUser currentUser,
        IAgencyMemberDirectory members,
        IWebsiteDirectory websites,
        IProjectDirectory projects,
        IActionDirectory actions,
        IEmailSender email,
        IOptions<WebClientOptions> webClient,
        TimeProvider timeProvider,
        IValidator<WorkItemRequest> validator,
        IValidator<CommentRequest> commentValidator,
        IValidator<LogTimeRequest> timeValidator,
        IValidator<WorkItemListQuery> listValidator,
        ILogger<WorkService> logger,
        IEnumerable<IAutomationEventPublisher> automation,
        IEnumerable<ICustomFieldFinder> fieldFinders,
        IEnumerable<ICustomValueCleaner> valueCleaners)
    {
        _valueCleaners = valueCleaners;
        _fieldFinders = fieldFinders;
        _db = db;
        _currentUser = currentUser;
        _members = members;
        _websites = websites;
        _projects = projects;
        _actions = actions;
        _email = email;
        _webClient = webClient;
        _timeProvider = timeProvider;
        _validator = validator;
        _commentValidator = commentValidator;
        _timeValidator = timeValidator;
        _listValidator = listValidator;
        _logger = logger;
        _automation = automation;
    }

    private DateOnly Today => DateOnly.FromDateTime(_timeProvider.GetUtcNow().UtcDateTime);

    // ---- Queries ----------------------------------------------------------------------------------

    public async Task<PagedResult<WorkItemResponse>> ListAsync(WorkItemListQuery query, CancellationToken cancellationToken)
    {
        await _listValidator.ValidateAndThrowAsync(query, cancellationToken);
        var today = Today;
        var items = _db.Items.AsNoTracking();

        if (query.Status is { } status)
        {
            items = items.Where(i => i.Status == status);
        }
        else if (query.IncludeClosed != true)
        {
            items = items.Where(i => i.Status != WorkItemStatus.Done && i.Status != WorkItemStatus.Cancelled);
        }

        if (query.Mine == true && _currentUser.UserId is { } me)
        {
            items = items.Where(i => i.AssigneeUserId == me);
        }
        else if (query.AssigneeId is { } assignee)
        {
            items = items.Where(i => i.AssigneeUserId == assignee);
        }

        if (query.WebsiteId is { } websiteId)
        {
            items = items.Where(i => i.WebsiteId == websiteId);
        }

        if (query.ProjectId is { } projectId)
        {
            items = items.Where(i => i.ProjectId == projectId);
        }

        if (query.Overdue == true)
        {
            items = items.Where(i => i.DueDate < today && i.Status != WorkItemStatus.Done && i.Status != WorkItemStatus.Cancelled);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            items = items.Where(i => i.Title.Contains(term) || (i.Description != null && i.Description.Contains(term)));
        }

        if (!string.IsNullOrWhiteSpace(query.FieldKey) && !string.IsNullOrWhiteSpace(query.FieldValue))
        {
            var finder = _fieldFinders.FirstOrDefault();
            var ids = finder is null
                ? new List<Guid>()
                : (await finder.FindAsync(CustomEntityTypes.Task, query.FieldKey.Trim(), query.FieldValue, cancellationToken)).ToList();
            items = items.Where(i => ids.Contains(i.Id));
        }

        // Most urgent first; priority is stored as text, so its rank is spelled out.
        var page = await items
            .OrderBy(i => i.Priority == WorkItemPriority.Urgent ? 1 : i.Priority == WorkItemPriority.High ? 2 : i.Priority == WorkItemPriority.Medium ? 3 : 4)
            .ThenBy(i => i.DueDate == null)
            .ThenBy(i => i.DueDate)
            .ThenByDescending(i => i.CreatedAtUtc)
            .ThenBy(i => i.Id)
            .ToPagedResultAsync(new PageRequest { Page = query.Page ?? 1, PageSize = query.PageSize ?? PageRequest.DefaultPageSize }, cancellationToken);

        var names = await LoadNamesAsync(page.Items, cancellationToken);
        return new PagedResult<WorkItemResponse>(page.Items.Select(i => ToResponse(i, names, today)).ToList(), page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<WorkItemDetailResponse> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var item = await _db.Items.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, cancellationToken)
            ?? throw new NotFoundException("Task", id);
        var events = await _db.Events.AsNoTracking()
            .Where(e => e.WorkItemId == id)
            .OrderBy(e => e.AtUtc).ThenBy(e => e.Id)
            .ToListAsync(cancellationToken);

        var names = await LoadNamesAsync([item], cancellationToken);
        var history = events.Select(e => new WorkItemEventResponse(
            e.Id,
            e.Kind,
            e.ActorUserId,
            e.ActorUserId is { } actor && names.Members.TryGetValue(actor, out var actorName) ? actorName : null,
            e.AtUtc,
            e.OldValue,
            e.NewValue,
            e.Comment,
            e.Hours)).ToList();

        return new WorkItemDetailResponse(ToResponse(item, names, Today), history);
    }

    public async Task<WorkSummaryResponse> SummaryAsync(CancellationToken cancellationToken)
    {
        var today = Today;
        var weekEnd = today.AddDays(7);
        var me = _currentUser.UserId;

        var open = await _db.Items.AsNoTracking()
            .Where(i => i.Status != WorkItemStatus.Done && i.Status != WorkItemStatus.Cancelled)
            .Select(i => new { i.Status, i.DueDate, i.AssigneeUserId })
            .ToListAsync(cancellationToken);

        var perProject = await _db.Items.AsNoTracking()
            .Where(i => i.ProjectId != null)
            .GroupBy(i => i.ProjectId!.Value)
            .Select(g => new
            {
                ProjectId = g.Key,
                Open = g.Count(i => i.Status != WorkItemStatus.Done && i.Status != WorkItemStatus.Cancelled),
                Spent = g.Sum(i => i.SpentHours),
                Cost = g.Sum(i => i.Cost ?? 0),
            })
            .ToListAsync(cancellationToken);

        var projectNames = await _projects.GetNamesAsync(perProject.Select(p => p.ProjectId).ToList(), cancellationToken);

        return new WorkSummaryResponse(
            open.Count(i => i.Status == WorkItemStatus.Todo),
            open.Count(i => i.Status == WorkItemStatus.InProgress),
            open.Count(i => i.Status == WorkItemStatus.Review),
            open.Count(i => i.DueDate is { } due && due < today),
            me is null ? 0 : open.Count(i => i.AssigneeUserId == me),
            open.Count(i => i.DueDate is { } due && due >= today && due <= weekEnd),
            perProject
                .Where(p => projectNames.ContainsKey(p.ProjectId))
                .Select(p => new ProjectWorkSummary(p.ProjectId, projectNames[p.ProjectId], p.Open, p.Spent, p.Cost))
                .OrderByDescending(p => p.OpenItems).ThenBy(p => p.ProjectName, StringComparer.CurrentCulture)
                .ToList());
    }

    public async Task<IReadOnlyList<AssigneeResponse>> AssigneesAsync(CancellationToken cancellationToken) =>
        (await _members.GetActiveMembersAsync(cancellationToken))
            .Where(m => m.Role != AgencyRole.Viewer) // viewers cannot work on tasks
            .Select(m => new AssigneeResponse(m.UserId, m.DisplayName, m.Role))
            .ToList();

    // ---- Commands ---------------------------------------------------------------------------------

    public async Task<WorkItemResponse> CreateAsync(WorkItemRequest request, CancellationToken cancellationToken)
    {
        await _validator.ValidateAndThrowAsync(request, cancellationToken);
        var (projectId, websiteId) = await ResolveLinksAsync(request.ProjectId, request.WebsiteId, cancellationToken);
        var assignee = await ResolveAssigneeAsync(request.AssigneeUserId, cancellationToken);

        var now = _timeProvider.GetUtcNow();
        var item = new WorkItem(request.Title, request.Type, request.Priority);
        item.SetLinks(projectId, websiteId);
        item.Apply(ToValues(request), now);
        _db.Items.Add(item);
        _db.Events.Add(new WorkItemEvent(item.Id, WorkItemEventKind.Created, _currentUser.UserId, now));
        if (assignee is not null)
        {
            _db.Events.Add(new WorkItemEvent(item.Id, WorkItemEventKind.Assigned, _currentUser.UserId, now, null, assignee.UserId.ToString()));
        }

        await _db.SaveChangesAsync(cancellationToken);
        await NotifyAssigneeAsync(item, assignee, cancellationToken);
        return await GetResponseAsync(item, cancellationToken);
    }

    /// <summary>Turns an Action Center item into a task (one open task per action); the action becomes "in progress".</summary>
    public async Task<WorkItemResponse> CreateFromActionAsync(Guid actionId, CancellationToken cancellationToken)
    {
        var action = await _actions.FindAsync(actionId, cancellationToken) ?? throw new NotFoundException("Action", actionId);

        var existing = await _db.Items.AsNoTracking()
            .AnyAsync(i => i.SourceActionId == actionId && i.Status != WorkItemStatus.Done && i.Status != WorkItemStatus.Cancelled, cancellationToken);
        if (existing)
        {
            throw new ConflictException("An open task already exists for this action.");
        }

        var description = $"{action.Evidence}\n\nÖneri: {action.Recommendation}";
        if (action.EstimatedEffort is not null)
        {
            description += $"\nTahmini iş: {action.EstimatedEffort}";
        }

        var request = new WorkItemRequest(
            Truncate(action.Title, WorkItem.TitleMaxLength),
            Truncate(description, WorkItem.DescriptionMaxLength),
            WorkItemType.Improvement,
            WorkItemStatus.Todo,
            action.Severity switch
            {
                FindingSeverity.Critical => WorkItemPriority.Urgent,
                FindingSeverity.High => WorkItemPriority.High,
                FindingSeverity.Medium => WorkItemPriority.Medium,
                _ => WorkItemPriority.Low,
            },
            AssigneeUserId: null,
            DueDate: null,
            ProjectId: null,
            WebsiteId: action.WebsiteId,
            EstimatedHours: null,
            Cost: null);

        var (projectId, websiteId) = await ResolveLinksAsync(null, action.WebsiteId, cancellationToken, tolerateMissingWebsite: true);
        var now = _timeProvider.GetUtcNow();
        var item = new WorkItem(request.Title, request.Type, request.Priority);
        item.SetLinks(projectId, websiteId);
        item.LinkToAction(actionId);
        item.Apply(ToValues(request), now);
        _db.Items.Add(item);
        _db.Events.Add(new WorkItemEvent(item.Id, WorkItemEventKind.Created, _currentUser.UserId, now, comment: "Aksiyon Merkezi'nden oluşturuldu."));
        await _db.SaveChangesAsync(cancellationToken);

        await _actions.MarkInProgressAsync(actionId, cancellationToken);
        return await GetResponseAsync(item, cancellationToken);
    }

    public async Task<WorkItemResponse> UpdateAsync(Guid id, WorkItemRequest request, CancellationToken cancellationToken)
    {
        await _validator.ValidateAndThrowAsync(request, cancellationToken);
        var item = await _db.Items.SingleOrDefaultAsync(i => i.Id == id, cancellationToken) ?? throw new NotFoundException("Task", id);
        var (projectId, websiteId) = await ResolveLinksAsync(request.ProjectId, request.WebsiteId, cancellationToken);
        var assigneeChanged = request.AssigneeUserId != item.AssigneeUserId;
        var assignee = assigneeChanged ? await ResolveAssigneeAsync(request.AssigneeUserId, cancellationToken) : null;

        var now = _timeProvider.GetUtcNow();
        var linksChanged = projectId != item.ProjectId || websiteId != item.WebsiteId;
        item.SetLinks(projectId, websiteId);
        var changes = item.Apply(ToValues(request), now).ToList();
        if (linksChanged && changes.All(c => c.Kind != WorkItemEventKind.Edited))
        {
            changes.Add(new WorkItemChange(WorkItemEventKind.Edited, null, null));
        }

        foreach (var change in changes)
        {
            _db.Events.Add(new WorkItemEvent(item.Id, change.Kind, _currentUser.UserId, now, change.OldValue, change.NewValue));
        }

        await _db.SaveChangesAsync(cancellationToken);
        if (assigneeChanged)
        {
            await NotifyAssigneeAsync(item, assignee, cancellationToken);
        }

        var response = await GetResponseAsync(item, cancellationToken);
        if (changes.Any(c => c.Kind == WorkItemEventKind.StatusChanged) && item.Status == WorkItemStatus.Done)
        {
            await PublishCompletedAsync(response, now, cancellationToken);
        }

        return response;
    }

    /// <summary>Creates a task for another module (Automation); same link and assignee rules as the API.</summary>
    public async Task<Guid> CreateAutomatedAsync(AutomatedTask task, CancellationToken cancellationToken)
    {
        var title = Truncate(task.Title.Trim(), WorkItem.TitleMaxLength);
        if (title.Length == 0)
        {
            throw new BusinessRuleException("The task title is empty.");
        }

        var (projectId, websiteId) = await ResolveLinksAsync(null, task.WebsiteId, cancellationToken, tolerateMissingWebsite: true);
        var assignee = await ResolveAssigneeAsync(task.AssigneeUserId, cancellationToken);
        var description = string.IsNullOrWhiteSpace(task.Description) ? null : Truncate(task.Description.Trim(), WorkItem.DescriptionMaxLength);
        var priority = (WorkItemPriority)(int)task.Priority;

        var now = _timeProvider.GetUtcNow();
        var item = new WorkItem(title, WorkItemType.Task, priority);
        item.SetLinks(projectId, websiteId);
        item.Apply(new WorkItemValues(title, description, WorkItemType.Task, WorkItemStatus.Todo, priority, assignee?.UserId, task.DueDate, null, null), now);
        _db.Items.Add(item);
        _db.Events.Add(new WorkItemEvent(item.Id, WorkItemEventKind.Created, _currentUser.UserId, now, comment: Truncate(task.Origin, WorkItemEvent.CommentMaxLength)));
        if (assignee is not null)
        {
            _db.Events.Add(new WorkItemEvent(item.Id, WorkItemEventKind.Assigned, _currentUser.UserId, now, null, assignee.UserId.ToString()));
        }

        await _db.SaveChangesAsync(cancellationToken);
        await NotifyAssigneeAsync(item, assignee, cancellationToken);
        return item.Id;
    }

    private async Task PublishCompletedAsync(WorkItemResponse task, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var data = new Dictionary<string, string?>
        {
            ["taskId"] = task.Id.ToString(),
            ["taskTitle"] = task.Title,
            ["priority"] = task.Priority.ToString(),
            ["assigneeName"] = task.AssigneeName,
            ["projectName"] = task.ProjectName,
            ["websiteName"] = task.WebsiteName,
            ["websiteId"] = task.WebsiteId?.ToString(),
            ["taskStatus"] = task.Status.ToString(),
        };
        var key = $"task-done:{task.Id}:{now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}";
        foreach (var publisher in _automation)
        {
            await publisher.PublishAsync(new AutomationEvent(AutomationEventTypes.TaskCompleted, key, data), cancellationToken);
        }
    }

    public async Task CommentAsync(Guid id, CommentRequest request, CancellationToken cancellationToken)
    {
        await _commentValidator.ValidateAndThrowAsync(request, cancellationToken);
        await EnsureExistsAsync(id, cancellationToken);
        _db.Events.Add(new WorkItemEvent(id, WorkItemEventKind.Comment, _currentUser.UserId, _timeProvider.GetUtcNow(), comment: request.Text.Trim()));
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task LogTimeAsync(Guid id, LogTimeRequest request, CancellationToken cancellationToken)
    {
        await _timeValidator.ValidateAndThrowAsync(request, cancellationToken);
        var item = await _db.Items.SingleOrDefaultAsync(i => i.Id == id, cancellationToken) ?? throw new NotFoundException("Task", id);
        item.LogTime(request.Hours);
        _db.Events.Add(new WorkItemEvent(id, WorkItemEventKind.TimeLogged, _currentUser.UserId, _timeProvider.GetUtcNow(), comment: string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(), hours: request.Hours));
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var item = await _db.Items.SingleOrDefaultAsync(i => i.Id == id, cancellationToken) ?? throw new NotFoundException("Task", id);
        _db.Items.Remove(item); // history is removed by cascade
        await _db.SaveChangesAsync(cancellationToken);
        foreach (var cleaner in _valueCleaners)
        {
            await cleaner.RemoveAsync(CustomEntityTypes.Task, id, cancellationToken);
        }

        LogDeleted(_logger, id, _currentUser.UserId);
    }

    // ---- Helpers ----------------------------------------------------------------------------------

    private static WorkItemValues ToValues(WorkItemRequest r) =>
        new(r.Title, r.Description, r.Type, r.Status, r.Priority, r.AssigneeUserId, r.DueDate, r.EstimatedHours, r.Cost);

    private async Task EnsureExistsAsync(Guid id, CancellationToken cancellationToken)
    {
        if (!await _db.Items.AnyAsync(i => i.Id == id, cancellationToken))
        {
            throw new NotFoundException("Task", id);
        }
    }

    /// <summary>
    /// Validates references through the owning modules (tenant-scoped: other agencies' ids look unknown).
    /// A website determines the project; a project given together with a website must match it.
    /// </summary>
    private async Task<(Guid? ProjectId, Guid? WebsiteId)> ResolveLinksAsync(Guid? projectId, Guid? websiteId, CancellationToken cancellationToken, bool tolerateMissingWebsite = false)
    {
        if (websiteId is { } wid)
        {
            var website = (await _websites.GetSummariesAsync([wid], cancellationToken)).SingleOrDefault();
            if (website is null)
            {
                if (tolerateMissingWebsite)
                {
                    return (projectId, null);
                }

                throw new BusinessRuleException("The website does not exist.");
            }

            if (projectId is { } pid && pid != website.ProjectId)
            {
                throw new BusinessRuleException("The website does not belong to the selected project.");
            }

            return (website.ProjectId, wid);
        }

        if (projectId is { } onlyProject && !await _projects.ExistsAsync(onlyProject, cancellationToken))
        {
            throw new BusinessRuleException("The project does not exist.");
        }

        return (projectId, null);
    }

    private async Task<AgencyMemberContact?> ResolveAssigneeAsync(Guid? userId, CancellationToken cancellationToken)
    {
        if (userId is not { } id)
        {
            return null;
        }

        var member = (await _members.GetActiveMembersAsync(cancellationToken)).SingleOrDefault(m => m.UserId == id);
        if (member is null || member.Role == AgencyRole.Viewer)
        {
            throw new BusinessRuleException("Tasks can only be assigned to active members who may edit (not viewers).");
        }

        return member;
    }

    private async Task NotifyAssigneeAsync(WorkItem item, AgencyMemberContact? assignee, CancellationToken cancellationToken)
    {
        if (assignee is null || assignee.UserId == _currentUser.UserId)
        {
            return; // nobody to notify, or the user assigned the task to themselves
        }

        var link = _webClient.Value.Link($"tasks?open={item.Id}");
        var due = item.DueDate?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "—";
        var title = WebUtility.HtmlEncode(item.Title);
        var html = $"""
            <div style="font-family:Segoe UI,Arial,sans-serif;font-size:14px;color:#1b2333">
              <h2 style="margin:0 0 12px">Size bir görev atandı</h2>
              <p><strong>{title}</strong></p>
              <p>Son tarih: {due}</p>
              <p><a href="{WebUtility.HtmlEncode(link)}">Görevi aç</a></p>
            </div>
            """;
        var text = $"Size bir görev atandı: {item.Title}{Environment.NewLine}Son tarih: {due}{Environment.NewLine}{link}";

        try
        {
            await _email.SendAsync(new EmailMessage([assignee.Email], $"[{ProductInfo.Name}] Görev: {item.Title}", html, text), cancellationToken);
        }
        catch (Exception ex) when (EmailFailure.IsDeliveryFailure(ex))
        {
            // The task is saved; a mail problem must not fail the request.
            LogNotificationFailed(_logger, ex, item.Id);
        }
    }

    private sealed record Names(IReadOnlyDictionary<Guid, string> Members, IReadOnlyDictionary<Guid, string> Websites, IReadOnlyDictionary<Guid, string> Projects);

    private async Task<Names> LoadNamesAsync(IReadOnlyCollection<WorkItem> items, CancellationToken cancellationToken)
    {
        var members = (await _members.GetActiveMembersAsync(cancellationToken)).ToDictionary(m => m.UserId, m => m.DisplayName);
        var websiteIds = items.Where(i => i.WebsiteId.HasValue).Select(i => i.WebsiteId!.Value).Distinct().ToList();
        var projectIds = items.Where(i => i.ProjectId.HasValue).Select(i => i.ProjectId!.Value).Distinct().ToList();
        var websites = (await _websites.GetSummariesAsync(websiteIds, cancellationToken)).ToDictionary(w => w.Id, w => w.Name);
        var projects = await _projects.GetNamesAsync(projectIds, cancellationToken);
        return new Names(members, websites, projects);
    }

    private async Task<WorkItemResponse> GetResponseAsync(WorkItem item, CancellationToken cancellationToken) =>
        ToResponse(item, await LoadNamesAsync([item], cancellationToken), Today);

    private static WorkItemResponse ToResponse(WorkItem i, Names names, DateOnly today) =>
        new(
            i.Id,
            i.Title,
            i.Description,
            i.Type,
            i.Status,
            i.Priority,
            i.AssigneeUserId,
            i.AssigneeUserId is { } a && names.Members.TryGetValue(a, out var assignee) ? assignee : null,
            i.DueDate,
            i.IsOverdue(today),
            i.ProjectId,
            i.ProjectId is { } p && names.Projects.TryGetValue(p, out var project) ? project : null,
            i.WebsiteId,
            i.WebsiteId is { } w && names.Websites.TryGetValue(w, out var website) ? website : null,
            i.SourceActionId,
            i.EstimatedHours,
            i.SpentHours,
            i.Cost,
            i.CreatedAtUtc,
            i.UpdatedAtUtc,
            i.CompletedAtUtc);

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    [LoggerMessage(Level = LogLevel.Information, Message = "Task {TaskId} deleted by {UserId}")]
    private static partial void LogDeleted(ILogger logger, Guid taskId, Guid? userId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Assignment e-mail for task {TaskId} could not be sent")]
    private static partial void LogNotificationFailed(ILogger logger, Exception exception, Guid taskId);
}
