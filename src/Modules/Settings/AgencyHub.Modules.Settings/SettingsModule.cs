using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Settings.Application;
using AgencyHub.Modules.Settings.Contracts;
using AgencyHub.Modules.Settings.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace AgencyHub.Modules.Settings;

/// <summary>
/// Ayarlar (ADR-048): parametric settings per agency and platform-wide defaults and bounds.
/// API: <see cref="AddSettingsModule"/> + <see cref="MapSettingsEndpoints"/>. Worker: <see cref="AddSettingsReaders"/> only.
/// </summary>
public static class SettingsModule
{
    public static IServiceCollection AddSettingsModule(this IServiceCollection services)
    {
        AddSettingsReaders(services);
        services.AddOptions<PlatformOptions>().BindConfiguration(PlatformOptions.SectionName);
        services.AddScoped<SettingsService>();
        return services;
    }

    public static IServiceCollection AddSettingsReaders(this IServiceCollection services)
    {
        services.AddModuleDbContext<SettingsModuleDbContext>(SettingsModuleDbContext.Schema);
        services.AddScoped<SettingsResolver>();
        services.AddScoped<ISettingsReader, SettingsReader>();
        return services;
    }

    public static IEndpointRouteBuilder MapSettingsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/settings").WithTags("Settings").RequireAuthorization(AuthorizationPolicies.AgencyMember);

        // Appearance and "who am I" are needed by every member (theme, menu); the full list is for Owner/Admin.
        group.MapGet("/appearance", (SettingsService s, CancellationToken ct) => s.AppearanceAsync(ct)).WithName("GetAppearance");
        group.MapGet("/me", (SettingsService s, CancellationToken ct) => s.WhoAmIAsync(ct)).WithName("GetSettingsIdentity");
        group.MapGet("/", (SettingsService s, CancellationToken ct) => s.GetAsync(ct)).RequireAuthorization(AuthorizationPolicies.AgencyAdmin).WithName("GetSettings");
        group.MapPut("/", (UpdateSettingsRequest r, SettingsService s, CancellationToken ct) => s.UpdateAsync(r, ct)).RequireAuthorization(AuthorizationPolicies.AgencyAdmin).WithName("UpdateSettings");

        // Platform: any member may call, the service answers 403 unless the user's e-mail is a configured platform admin.
        var platform = endpoints.MapGroup("/api/v1/platform/settings").WithTags("Settings").RequireAuthorization(AuthorizationPolicies.AgencyAdmin);
        platform.MapGet("/", (SettingsService s, CancellationToken ct) => s.GetPlatformAsync(ct)).WithName("GetPlatformSettings");
        platform.MapPut("/", (UpdatePlatformRequest r, SettingsService s, CancellationToken ct) => s.UpdatePlatformAsync(r, ct)).WithName("UpdatePlatformSettings");
        return endpoints;
    }
}
