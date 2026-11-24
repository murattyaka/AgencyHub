using AgencyHub.Infrastructure;
using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Insights.Application;
using AgencyHub.Modules.Insights.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace AgencyHub.Modules.Insights;

/// <summary>Executive reports (JSON/Excel/e-mail/chat) and the AI advisor (V5).</summary>
public static class InsightsModule
{
    /// <summary>Both hosts. Requires AddEmail() and the Identity, Website and Actions modules.</summary>
    public static IServiceCollection AddInsightsModule(this IServiceCollection services)
    {
        services.AddModuleDbContext<InsightsModuleDbContext>(InsightsModuleDbContext.Schema);
        services.AddOptions<WebClientOptions>().BindConfiguration(WebClientOptions.SectionName);
        services.AddAi();
        services.AddScoped<ReportBuilder>();
        services.AddScoped<ReportDelivery>();
        services.AddScoped<AdvisorService>();
        return services;
    }

    /// <summary>Worker only: weekly report delivery.</summary>
    public static IServiceCollection AddInsightsEngine(this IServiceCollection services)
    {
        services.AddHostedService<WeeklyReportScheduler>();
        return services;
    }

    public static IEndpointRouteBuilder MapInsightsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/insights").WithTags("Insights").RequireAuthorization(AuthorizationPolicies.AgencyMember);

        group.MapGet("/report", async (ReportBuilder b, CancellationToken ct) => TypedResults.Ok(await b.BuildAsync(ct))).WithName("ExecutiveReport");
        group.MapGet("/report.xlsx", ExcelAsync).WithName("ExecutiveReportExcel");
        group.MapPost("/report/send", SendAsync).RequireAuthorization(AuthorizationPolicies.AgencyAdmin).WithName("SendExecutiveReport");

        group.MapGet("/settings", async (AdvisorService s, CancellationToken ct) => TypedResults.Ok(await s.GetSettingsAsync(ct))).WithName("InsightSettings");
        group.MapPut("/settings", async (InsightSettingsRequest r, AdvisorService s, CancellationToken ct) => TypedResults.Ok(await s.UpdateSettingsAsync(r, ct)))
            .RequireAuthorization(AuthorizationPolicies.AgencyAdmin).WithName("UpdateInsightSettings");

        group.MapGet("/advisor/status", async (AdvisorService s, CancellationToken ct) => TypedResults.Ok(await s.StatusAsync(ct))).WithName("AdvisorStatus");
        group.MapGet("/advisor/runs", async (AdvisorService s, CancellationToken ct) => TypedResults.Ok(await s.ListAsync(ct))).WithName("AdvisorRuns");
        group.MapPost("/advisor/runs", async (AdvisorService s, CancellationToken ct) => TypedResults.Ok(await s.RunAsync(ct)))
            .RequireAuthorization(AuthorizationPolicies.AgencyEditor).WithName("RunAdvisor");

        return endpoints;
    }

    private static async Task<FileContentHttpResult> ExcelAsync(ReportBuilder builder, CancellationToken ct)
    {
        var report = await builder.BuildAsync(ct);
        var name = $"yaka-yazilim-rapor-{report.GeneratedAtUtc:yyyy-MM-dd}.xlsx";
        return TypedResults.File(ReportDelivery.ToExcel(report), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name);
    }

    private static async Task<Ok<SendReportResponse>> SendAsync(ReportBuilder builder, ReportDelivery delivery, CancellationToken ct)
    {
        var recipients = await delivery.SendAsync(await builder.BuildAsync(ct), ct);
        return TypedResults.Ok(new SendReportResponse(recipients));
    }
}

internal sealed record SendReportResponse(int Recipients);
