using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.Modules.Actions.Domain;
using AgencyHub.Modules.Actions.Infrastructure;
using AgencyHub.SharedKernel.Errors;
using AgencyHub.SharedKernel.Pagination;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Actions.Application;

internal sealed record ActionListQuery(int? Page, int? PageSize, ActionStatus? Status, FindingSeverity? Severity, Guid? WebsiteId, bool? OnlyOpen);

internal sealed record ActionItemResponse(
    Guid Id,
    Guid WebsiteId,
    string Source,
    string RuleKey,
    FindingSeverity Severity,
    string Title,
    string Evidence,
    string Recommendation,
    string? EstimatedEffort,
    ActionStatus Status,
    bool ResolvedAutomatically,
    DateTimeOffset FirstDetectedAtUtc,
    DateTimeOffset LastDetectedAtUtc,
    DateTimeOffset? ResolvedAtUtc);

internal sealed record ActionSummaryResponse(int Open, int Critical, int High, int Medium, int Low);

internal sealed record ChangeActionStatusRequest(ActionStatus Status);

internal sealed class ActionListQueryValidator : AbstractValidator<ActionListQuery>
{
    public ActionListQueryValidator()
    {
        RuleFor(x => x.Status).IsInEnum().When(x => x.Status.HasValue);
        RuleFor(x => x.Severity).IsInEnum().When(x => x.Severity.HasValue);
    }
}

internal sealed class ChangeActionStatusRequestValidator : AbstractValidator<ChangeActionStatusRequest>
{
    public ChangeActionStatusRequestValidator()
    {
        RuleFor(x => x.Status).IsInEnum();
    }
}

internal sealed class ActionService
{
    private static readonly ActionStatus[] OpenStatuses = [ActionStatus.Open, ActionStatus.InProgress];

    private readonly ActionsModuleDbContext _db;
    private readonly TimeProvider _timeProvider;
    private readonly IValidator<ActionListQuery> _listValidator;
    private readonly IValidator<ChangeActionStatusRequest> _statusValidator;

    public ActionService(
        ActionsModuleDbContext db,
        TimeProvider timeProvider,
        IValidator<ActionListQuery> listValidator,
        IValidator<ChangeActionStatusRequest> statusValidator)
    {
        _db = db;
        _timeProvider = timeProvider;
        _listValidator = listValidator;
        _statusValidator = statusValidator;
    }

    public async Task<PagedResult<ActionItemResponse>> ListAsync(ActionListQuery query, CancellationToken cancellationToken)
    {
        await _listValidator.ValidateAndThrowAsync(query, cancellationToken);

        var actions = _db.Actions.AsNoTracking();
        if (query.OnlyOpen == true)
        {
            actions = actions.Where(a => OpenStatuses.Contains(a.Status));
        }

        if (query.Status is { } status)
        {
            actions = actions.Where(a => a.Status == status);
        }

        if (query.Severity is { } severity)
        {
            actions = actions.Where(a => a.Severity == severity);
        }

        if (query.WebsiteId is { } websiteId)
        {
            actions = actions.Where(a => a.WebsiteId == websiteId);
        }

        // Open work first, most severe first, newest detection first. Severity is stored as text, so its rank is
        // spelled out: ordering the column directly would sort alphabetically (Critical, High, Low, Medium).
        return await actions
            .OrderBy(a => a.Status == ActionStatus.Resolved || a.Status == ActionStatus.Dismissed)
            .ThenBy(a => a.Severity == FindingSeverity.Critical ? 1
                : a.Severity == FindingSeverity.High ? 2
                : a.Severity == FindingSeverity.Medium ? 3
                : 4)
            .ThenByDescending(a => a.LastDetectedAtUtc)
            .ThenBy(a => a.Id)
            .Select(a => new ActionItemResponse(
                a.Id, a.WebsiteId, a.Source, a.RuleKey, a.Severity, a.Title, a.Evidence, a.Recommendation, a.EstimatedEffort,
                a.Status, a.ResolvedAutomatically, a.FirstDetectedAtUtc, a.LastDetectedAtUtc, a.ResolvedAtUtc))
            .ToPagedResultAsync(new PageRequest { Page = query.Page ?? 1, PageSize = query.PageSize ?? PageRequest.DefaultPageSize }, cancellationToken);
    }

    public async Task<ActionSummaryResponse> SummaryAsync(CancellationToken cancellationToken)
    {
        var counts = await _db.Actions.AsNoTracking()
            .Where(a => OpenStatuses.Contains(a.Status))
            .GroupBy(a => a.Severity)
            .Select(g => new { Severity = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        int Count(FindingSeverity severity) => counts.FirstOrDefault(c => c.Severity == severity)?.Count ?? 0;
        return new ActionSummaryResponse(counts.Sum(c => c.Count), Count(FindingSeverity.Critical), Count(FindingSeverity.High), Count(FindingSeverity.Medium), Count(FindingSeverity.Low));
    }

    public async Task ChangeStatusAsync(Guid id, ChangeActionStatusRequest request, CancellationToken cancellationToken)
    {
        await _statusValidator.ValidateAndThrowAsync(request, cancellationToken);
        var action = await _db.Actions.SingleOrDefaultAsync(a => a.Id == id, cancellationToken)
            ?? throw new NotFoundException("Action", id);
        action.ChangeStatus(request.Status, _timeProvider.GetUtcNow());
        await _db.SaveChangesAsync(cancellationToken);
    }
}
