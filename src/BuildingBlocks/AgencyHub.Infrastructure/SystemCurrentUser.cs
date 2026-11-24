using AgencyHub.SharedKernel.Security;

namespace AgencyHub.Infrastructure;

/// <summary>Current user for background work: no user (audit columns record <c>null</c> = system).</summary>
public sealed class SystemCurrentUser : ICurrentUser
{
    public Guid? UserId => null;
}
