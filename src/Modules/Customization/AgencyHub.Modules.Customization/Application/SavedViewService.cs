using System.Text.Json;
using AgencyHub.Modules.Customization.Domain;
using AgencyHub.Modules.Customization.Infrastructure;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.SharedKernel.Errors;
using AgencyHub.SharedKernel.Security;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Customization.Application;

internal sealed record SavedViewQuery(string? Page);

/// <param name="Page">List page key, e.g. "tasks".</param>
/// <param name="Name">View name (1–60).</param>
/// <param name="State">The page's filter object (JSON object, at most 2000 characters).</param>
/// <param name="IsShared">Visible to the whole agency (Owner/Admin only).</param>
internal sealed record SavedViewRequest(string Page, string Name, JsonElement State, bool IsShared);

internal sealed record SavedViewResponse(Guid Id, string Page, string Name, JsonElement State, bool IsShared, bool IsMine, bool CanDelete, DateTimeOffset CreatedAtUtc);

/// <summary>Kayıtlı görünümler (ADR-046): named filter sets of list pages; the page itself applies them.</summary>
internal sealed class SavedViewService
{
    public static readonly IReadOnlyList<string> Pages = ["tasks", "clients", "leads"];
    public const int MaxPerUserAndPage = 30;

    private readonly CustomizationModuleDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IAgencyMemberDirectory _members;
    private readonly TimeProvider _timeProvider;

    public SavedViewService(CustomizationModuleDbContext db, ICurrentUser currentUser, IAgencyMemberDirectory members, TimeProvider timeProvider)
    {
        _db = db;
        _currentUser = currentUser;
        _members = members;
        _timeProvider = timeProvider;
    }

    public async Task<IReadOnlyList<SavedViewResponse>> ListAsync(SavedViewQuery query, CancellationToken ct)
    {
        var page = PageOrThrow(query.Page);
        var (me, isAdmin) = await WhoAmIAsync(ct);
        var views = await _db.Views.AsNoTracking()
            .Where(v => v.Page == page && (v.OwnerUserId == me || v.IsShared))
            .OrderBy(v => v.Name).ThenBy(v => v.Id)
            .ToListAsync(ct);
        return views.Select(v => ToResponse(v, me, isAdmin)).ToList();
    }

    public async Task<SavedViewResponse> CreateAsync(SavedViewRequest request, CancellationToken ct)
    {
        var page = PageOrThrow(request.Page);
        var (me, isAdmin) = await WhoAmIAsync(ct);
        var name = request.Name?.Trim() ?? string.Empty;
        var errors = new List<ValidationFailure>();
        if (name.Length is 0 or > SavedView.NameMaxLength)
        {
            errors.Add(new ValidationFailure("name", $"Görünüm adı 1–{SavedView.NameMaxLength} karakter olmalı."));
        }

        var state = request.State.ValueKind == JsonValueKind.Object ? request.State.GetRawText() : null;
        if (state is null || state.Length > SavedView.StateMaxLength)
        {
            errors.Add(new ValidationFailure("state", "Filtreler geçersiz ya da çok uzun."));
        }

        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }

        if (request.IsShared && !isAdmin)
        {
            throw new ForbiddenAccessException("Only owners and admins can share a view with the agency.");
        }

        if (await _db.Views.CountAsync(v => v.Page == page && v.OwnerUserId == me, ct) >= MaxPerUserAndPage)
        {
            throw new BusinessRuleException($"Bu sayfa için en fazla {MaxPerUserAndPage} görünüm kaydedebilirsiniz.");
        }

        var view = new SavedView(me, page, name, state!, request.IsShared, _timeProvider.GetUtcNow());
        _db.Views.Add(view);
        await _db.SaveChangesAsync(ct);
        return ToResponse(view, me, isAdmin);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var (me, isAdmin) = await WhoAmIAsync(ct);
        var view = await _db.Views.SingleOrDefaultAsync(v => v.Id == id && (v.OwnerUserId == me || v.IsShared), ct) ?? throw new NotFoundException("SavedView", id);
        if (view.OwnerUserId != me && !isAdmin)
        {
            throw new ForbiddenAccessException("Only the owner or an admin can delete this view.");
        }

        _db.Views.Remove(view);
        await _db.SaveChangesAsync(ct);
    }

    private static string PageOrThrow(string? page) =>
        Pages.FirstOrDefault(p => string.Equals(p, page, StringComparison.OrdinalIgnoreCase))
        ?? throw new ValidationException([new ValidationFailure("page", "Bilinmeyen sayfa.")]);

    private async Task<(Guid Me, bool IsAdmin)> WhoAmIAsync(CancellationToken ct)
    {
        var me = _currentUser.UserId ?? throw new ForbiddenAccessException();
        var role = (await _members.GetActiveMembersAsync(ct)).FirstOrDefault(m => m.UserId == me)?.Role;
        return (me, role is AgencyRole.Owner or AgencyRole.Admin);
    }

    private static SavedViewResponse ToResponse(SavedView v, Guid me, bool isAdmin)
    {
        using var document = JsonDocument.Parse(v.StateJson);
        return new SavedViewResponse(v.Id, v.Page, v.Name, document.RootElement.Clone(), v.IsShared, v.OwnerUserId == me, v.OwnerUserId == me || isAdmin, v.CreatedAtUtc);
    }
}
