using System.Net;
using AgencyHub.Infrastructure;
using AgencyHub.Infrastructure.Email;
using AgencyHub.Modules.Automation.Domain;
using AgencyHub.Modules.Automation.Infrastructure;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.SharedKernel;
using AgencyHub.SharedKernel.Errors;
using AgencyHub.SharedKernel.Security;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AgencyHub.Modules.Automation.Application;

internal sealed record ApprovalListQuery(string? Status);

internal sealed record ApprovalDecisionRequest(string? Comment);

internal sealed record ApprovalItem(
    Guid Id,
    Guid WorkflowId,
    string WorkflowName,
    string Title,
    string? Message,
    ApprovalStatus Status,
    string ApproverName,
    bool CanDecide,
    DateTimeOffset RequestedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    string? DecidedByName,
    DateTimeOffset? DecidedAtUtc,
    string? Comment);

internal sealed record PendingCount(int Count);

internal sealed class DecisionRequestValidator : AbstractValidator<ApprovalDecisionRequest>
{
    public DecisionRequestValidator()
    {
        RuleFor(x => x.Comment).MaximumLength(ApprovalRequest.CommentMaxLength);
    }
}

/// <summary>
/// "Onaylarım": approval requests of paused workflow runs. Every member sees the requests addressed to them;
/// Owner/Admins also see (and decide) the ones addressed to "Yöneticiler". Viewers never decide.
/// </summary>
internal sealed class ApprovalService
{
    private const int ListLimit = 100;

    private readonly AutomationModuleDbContext _db;
    private readonly IAgencyMemberDirectory _members;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _timeProvider;
    private readonly IValidator<ApprovalDecisionRequest> _validator;

    public ApprovalService(AutomationModuleDbContext db, IAgencyMemberDirectory members, ICurrentUser currentUser, TimeProvider timeProvider, IValidator<ApprovalDecisionRequest> validator)
    {
        _db = db;
        _members = members;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
        _validator = validator;
    }

    public async Task<IReadOnlyList<ApprovalItem>> ListAsync(ApprovalListQuery query, CancellationToken ct)
    {
        var (me, isAdmin, members) = await WhoAmIAsync(ct);
        var approvals = _db.Approvals.AsNoTracking();
        if (!isAdmin)
        {
            approvals = approvals.Where(a => a.ApproverUserId == me);
        }

        var pendingOnly = !string.Equals(query.Status, "all", StringComparison.OrdinalIgnoreCase);
        if (pendingOnly)
        {
            approvals = approvals.Where(a => a.Status == ApprovalStatus.Pending);
        }

        var rows = await approvals.OrderByDescending(a => a.RequestedAtUtc).ThenBy(a => a.Id).Take(ListLimit).ToListAsync(ct);
        var now = _timeProvider.GetUtcNow();
        return rows.Select(a => ToItem(a, me, isAdmin, members, now)).ToList();
    }

    public async Task<PendingCount> PendingCountAsync(CancellationToken ct)
    {
        var (me, isAdmin, _) = await WhoAmIAsync(ct);
        var now = _timeProvider.GetUtcNow();
        var count = await _db.Approvals.CountAsync(
            a => a.Status == ApprovalStatus.Pending && a.ExpiresAtUtc > now && (a.ApproverUserId == me || (isAdmin && a.ApproverUserId == null)),
            ct);
        return new PendingCount(count);
    }

    public async Task<ApprovalItem> DecideAsync(Guid id, bool approve, ApprovalDecisionRequest request, CancellationToken ct)
    {
        await _validator.ValidateAndThrowAsync(request, ct);
        var (me, isAdmin, members) = await WhoAmIAsync(ct);
        var approval = await _db.Approvals.SingleOrDefaultAsync(a => a.Id == id, ct);
        if (approval is null || (!isAdmin && approval.ApproverUserId != me))
        {
            throw new NotFoundException("Approval", id);
        }

        if (!MayDecide(approval, me, isAdmin, members))
        {
            throw new ForbiddenAccessException("Only the selected approver can decide this request.");
        }

        var now = _timeProvider.GetUtcNow();
        var name = members.FirstOrDefault(m => m.UserId == me)?.DisplayName ?? "Bilinmeyen üye";
        try
        {
            approval.Decide(approve, me, name, request.Comment, now);
        }
        catch (InvalidOperationException ex)
        {
            throw new BusinessRuleException(ex.Message);
        }

        var run = await _db.Runs.SingleOrDefaultAsync(r => r.Id == approval.RunId, ct);
        run?.WakeUp(now);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("This approval request was decided by someone else in the meantime.");
        }

        return ToItem(approval, me, isAdmin, members, now);
    }

    private async Task<(Guid Me, bool IsAdmin, IReadOnlyList<AgencyMemberContact> Members)> WhoAmIAsync(CancellationToken ct)
    {
        var me = _currentUser.UserId ?? throw new ForbiddenAccessException();
        var members = await _members.GetActiveMembersAsync(ct);
        var role = members.FirstOrDefault(m => m.UserId == me)?.Role;
        return (me, role is AgencyRole.Owner or AgencyRole.Admin, members);
    }

    private static bool MayDecide(ApprovalRequest approval, Guid me, bool isAdmin, IReadOnlyList<AgencyMemberContact> members)
    {
        var role = members.FirstOrDefault(m => m.UserId == me)?.Role;
        if (role is null or AgencyRole.Viewer)
        {
            return false;
        }

        return approval.ApproverUserId is { } approver ? approver == me : isAdmin;
    }

    private static ApprovalItem ToItem(ApprovalRequest a, Guid me, bool isAdmin, IReadOnlyList<AgencyMemberContact> members, DateTimeOffset now)
    {
        var approverName = a.ApproverUserId is { } uid
            ? members.FirstOrDefault(m => m.UserId == uid)?.DisplayName ?? "(ajanstan ayrılmış üye)"
            : "Yöneticiler";
        var canDecide = a.Status == ApprovalStatus.Pending && a.ExpiresAtUtc > now && MayDecide(a, me, isAdmin, members);
        return new ApprovalItem(a.Id, a.WorkflowId, a.WorkflowName, a.Title, a.Message, a.Status, approverName, canDecide,
            a.RequestedAtUtc, a.ExpiresAtUtc, a.DecidedByName, a.DecidedAtUtc, a.Comment);
    }
}

/// <summary>Worker: e-mails the approvers of a new request. Best effort; the request is visible in the app anyway.</summary>
internal sealed class ApprovalNotifier
{
    private readonly IAgencyMemberDirectory _members;
    private readonly IEmailSender _email;
    private readonly IOptions<WebClientOptions> _web;

    public ApprovalNotifier(IAgencyMemberDirectory members, IEmailSender email, IOptions<WebClientOptions> web)
    {
        _members = members;
        _email = email;
        _web = web;
    }

    /// <returns>Number of approvers e-mailed.</returns>
    public async Task<int> NotifyAsync(ApprovalRequest approval, TimeZoneInfo zone, CancellationToken ct)
    {
        IReadOnlyList<AgencyMemberContact> recipients = approval.ApproverUserId is { } userId
            ? (await _members.GetActiveMembersAsync(ct)).Where(m => m.UserId == userId && m.Role != AgencyRole.Viewer).ToList()
            : await _members.GetAdministratorsAsync(ct);
        var addresses = recipients.Select(m => m.Email).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (addresses.Length == 0)
        {
            return 0;
        }

        var link = _web.Value.Link("/approvals");
        var deadline = Settings.Contracts.AgencyTimeZone.Format(approval.ExpiresAtUtc, zone);
        var message = approval.Message ?? string.Empty;
        var html = $"""
            <div style="font-family:Segoe UI,Arial,sans-serif;font-size:14px;color:#1b2333">
              <p><strong>{WebUtility.HtmlEncode(approval.Title)}</strong></p>
              <p>{WebUtility.HtmlEncode(message).Replace("\n", "<br>", StringComparison.Ordinal)}</p>
              <p>"{WebUtility.HtmlEncode(approval.WorkflowName)}" akışı onayınızı bekliyor. Son karar zamanı: {deadline}.</p>
              <p><a href="{WebUtility.HtmlEncode(link)}">Onaylarım sayfasını aç</a></p>
            </div>
            """;
        var text = $"{approval.Title}{Environment.NewLine}{message}{Environment.NewLine}{Environment.NewLine}\"{approval.WorkflowName}\" akışı onayınızı bekliyor. Son karar zamanı: {deadline}.{Environment.NewLine}{link}";
        await _email.SendAsync(new EmailMessage(addresses, $"[{ProductInfo.Name}] Onay bekleniyor: {approval.Title}", html, text), ct);
        return addresses.Length;
    }
}
