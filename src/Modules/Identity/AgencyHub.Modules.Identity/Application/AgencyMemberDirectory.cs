using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Identity.Application;

internal sealed class AgencyMemberDirectory : IAgencyMemberDirectory
{
    private static readonly AgencyRole[] AdministratorRoles = [AgencyRole.Owner, AgencyRole.Admin];

    private readonly IdentityModuleDbContext _db;

    public AgencyMemberDirectory(IdentityModuleDbContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<AgencyMemberContact>> GetAdministratorsAsync(CancellationToken cancellationToken)
    {
        // Memberships are tenant-filtered: only the current agency's members are returned.
        return await _db.Memberships.AsNoTracking()
            .Where(m => m.IsActive && AdministratorRoles.Contains(m.Role))
            .Join(_db.Users.AsNoTracking().Where(u => u.IsActive), m => m.UserId, u => u.Id,
                (m, u) => new AgencyMemberContact(u.Id, u.Email, u.DisplayName, m.Role))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<AgencyMemberContact>> GetActiveMembersAsync(CancellationToken cancellationToken) =>
        await _db.Memberships.AsNoTracking()
            .Where(m => m.IsActive)
            .Join(_db.Users.AsNoTracking().Where(u => u.IsActive), m => m.UserId, u => u.Id, (m, u) => new { m.Role, u.Id, u.Email, u.DisplayName })
            .OrderBy(x => x.DisplayName)
            .Select(x => new AgencyMemberContact(x.Id, x.Email, x.DisplayName, x.Role))
            .ToListAsync(cancellationToken);
}
