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
        // Agency logo (shown on public forms): everyone may see it, Owner/Admin change it. PNG/JPEG only, 512 KB.
        group.MapGet("/logo", GetLogoAsync).WithName("GetLogo");
        group.MapPut("/logo", PutLogoAsync).RequireAuthorization(AuthorizationPolicies.AgencyAdmin).DisableAntiforgery().WithName("PutLogo");
        group.MapDelete("/logo", async (SettingsService s, CancellationToken ct) =>
        {
            await s.DeleteLogoAsync(ct);
            return TypedResults.NoContent();
        }).RequireAuthorization(AuthorizationPolicies.AgencyAdmin).WithName("DeleteLogo");
        group.MapGet("/audit", (SettingsService s, CancellationToken ct) => s.AuditAsync(ct)).RequireAuthorization(AuthorizationPolicies.AgencyAdmin).WithName("GetSettingsAudit");

        // Platform: any member may call, the service answers 403 unless the user's e-mail is a configured platform admin.
        var platform = endpoints.MapGroup("/api/v1/platform/settings").WithTags("Settings").RequireAuthorization(AuthorizationPolicies.AgencyAdmin);
        platform.MapGet("/", (SettingsService s, CancellationToken ct) => s.GetPlatformAsync(ct)).WithName("GetPlatformSettings");
        platform.MapPut("/", (UpdatePlatformRequest r, SettingsService s, CancellationToken ct) => s.UpdatePlatformAsync(r, ct)).WithName("UpdatePlatformSettings");
        platform.MapGet("/audit", (SettingsService s, CancellationToken ct) => s.PlatformAuditAsync(ct)).WithName("GetPlatformSettingsAudit");
        return endpoints;
    }

    private static async Task<IResult> GetLogoAsync(SettingsService s, CancellationToken ct) =>
        await s.OpenLogoAsync(ct) is { } logo ? TypedResults.File(logo.Content, logo.Info.ContentType) : TypedResults.NotFound();

    private static async Task<IResult> PutLogoAsync(HttpRequest request, SettingsService s, CancellationToken ct)
    {
        const long envelope = 16 * 1024;
        if (!request.HasFormContentType || request.ContentLength > SettingsService.MaxLogoBytes + envelope)
        {
            return TypedResults.StatusCode(request.HasFormContentType ? StatusCodes.Status413PayloadTooLarge : StatusCodes.Status415UnsupportedMediaType);
        }

        if (request.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = SettingsService.MaxLogoBytes + envelope;
        }

        var files = (await request.ReadFormAsync(ct)).Files;
        if (files.Count == 0)
        {
            return TypedResults.Problem("Bir dosya seçin.", statusCode: StatusCodes.Status400BadRequest);
        }

        await using var stream = files[0].OpenReadStream();
        await s.SaveLogoAsync(stream, files[0].FileName, ct);
        return TypedResults.NoContent();
    }
}
