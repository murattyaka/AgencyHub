using System.Globalization;
using System.Text.Json.Serialization;
using AgencyHub.Api.ErrorHandling;
using AgencyHub.Api.Security;
using AgencyHub.Infrastructure;
using AgencyHub.Modules.Actions;
using AgencyHub.Modules.Automation;
using AgencyHub.Modules.Customization;
using AgencyHub.Modules.Settings;
using AgencyHub.Modules.Agency;
using AgencyHub.Modules.Monitoring;
using AgencyHub.Modules.Performance;
using AgencyHub.Modules.Security;
using AgencyHub.Modules.Seo;
using AgencyHub.Modules.Client;
using AgencyHub.Modules.Crm;
using AgencyHub.Modules.Domains;
using AgencyHub.Modules.Finance;
using AgencyHub.Modules.Identity;
using AgencyHub.Modules.Insights;
using AgencyHub.Modules.Integrations;
using AgencyHub.Modules.Project;
using AgencyHub.Modules.Sales;
using AgencyHub.Modules.Traffic;
using AgencyHub.Modules.Website;
using AgencyHub.Modules.Work;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.SharedKernel.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;

// Minimal console logger so failures during startup are still visible.
Log.Logger = new LoggerConfiguration().WriteTo.Console(formatProvider: CultureInfo.InvariantCulture).CreateLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);

    // ---- Logging & tracing ------------------------------------------------------------
    // preserveStaticLogger: each host owns its logger instead of overwriting the process-wide Log.Logger.
    builder.Services.AddSerilog(
        (services, logger) => logger
            .ReadFrom.Configuration(services.GetRequiredService<IConfiguration>())
            .ReadFrom.Services(services)
            .Enrich.FromLogContext(),
        preserveStaticLogger: true);

    var otlpEndpoint = builder.Configuration["OpenTelemetry:OtlpEndpoint"];
    builder.Services.AddOpenTelemetry()
        .ConfigureResource(resource => resource.AddService("AgencyHub.Api"))
        .WithTracing(tracing =>
        {
            tracing.AddAspNetCoreInstrumentation(o => o.Filter = ctx => !ctx.Request.Path.StartsWithSegments("/health"));
            tracing.AddHttpClientInstrumentation();
            if (!string.IsNullOrWhiteSpace(otlpEndpoint))
            {
                tracing.AddOtlpExporter(o => o.Endpoint = new Uri(otlpEndpoint));
            }
        });

    // ---- Error handling ---------------------------------------------------------------
    builder.Services.AddProblemDetails();
    builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

    // ---- Cross-cutting infrastructure -------------------------------------------------
    builder.Services.AddHttpContextAccessor();
    builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();
    builder.Services.AddPersistenceCore();
    builder.Services.AddApiRateLimiting();
    builder.Services.AddEmail(); // invitation e-mails
    builder.Services.AddFileStorage(); // form attachments and the agency logo (server disk)

    // Data Protection encrypts TOTP secrets, MFA challenges and (later) integration tokens. API and Worker share
    // one key ring: same application name and, in production, the same key directory (DEPLOYMENT_GUIDE §3).
    var dataProtection = builder.Services.AddDataProtection().SetApplicationName("AgencyHub");
    var keysDirectory = builder.Configuration["DataProtection:KeysDirectory"];
    if (!string.IsNullOrWhiteSpace(keysDirectory))
    {
        dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keysDirectory));
        if (OperatingSystem.IsWindows())
        {
            dataProtection.ProtectKeysWithDpapi(protectToLocalMachine: true);
        }
    }
    builder.Services.AddHealthChecks();
    builder.Services.AddOpenApi();

    // Enums travel as strings ("Active"), never as numbers.
    builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

    // ---- Modules ------------------------------------------------------------------------
    builder.Services.AddIdentityModule();
    builder.Services.AddIdentityAuthentication();
    builder.Services.AddAgencyModule();
    builder.Services.AddClientModule();
    builder.Services.AddProjectModule();
    builder.Services.AddWebsiteModule();
    builder.Services.AddActionsModule();
    builder.Services.AddAutomationModule(); // workflows run in the Worker
builder.Services.AddSettingsModule(); // parametric settings (ADR-048)
builder.Services.AddCustomizationModule(); // custom fields, public forms, saved views
    builder.Services.AddMonitoringModule(); // read side only; checks run in the Worker
    builder.Services.AddSeoModule();
    builder.Services.AddPerformanceModule();
    builder.Services.AddWorkModule();
    builder.Services.AddSecurityModule();
    builder.Services.AddIntegrationsModule();
    builder.Services.AddDomainsModule();
    builder.Services.AddInsightsModule();
    builder.Services.AddTrafficModule();
    builder.Services.AddCrmModule();
    builder.Services.AddSalesModule();
    builder.Services.AddFinanceModule(); // read side of TCMB rates; the Worker fetches them

    // Secure by default: every endpoint requires an agency-bound user unless it explicitly opts out
    // with AllowAnonymous (the allow-list is verified by EndpointSecurityTests).
    builder.Services.AddAuthorizationBuilder()
        .SetFallbackPolicy(new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireClaim(IdentityClaimTypes.AgencyId)
            .Build());

    // Credentials are allowed for the refresh-token cookie; origins must therefore be explicit (never "*").
    var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
    builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
        .WithOrigins(allowedOrigins)
        .AllowAnyHeader()
        .AllowAnyMethod()
        .AllowCredentials()));

    builder.Services.AddHsts(options =>
    {
        options.MaxAge = TimeSpan.FromDays(365);
        options.IncludeSubDomains = true;
    });

    var app = builder.Build();

    // ---- Pipeline (order matters) -------------------------------------------------------
    // Request logging is outermost so it records the final status code (after exception handling),
    // and handled exceptions such as 401/404 are not logged as server errors.
    app.UseSerilogRequestLogging();
    app.UseExceptionHandler();
    app.UseStatusCodePages();
    app.UseMiddleware<SecurityHeadersMiddleware>();

    if (!app.Environment.IsDevelopment())
    {
        app.UseHsts();
    }

    app.UseHttpsRedirection();
    app.UseCors();
    app.UseRateLimiter();

    // TenantResolutionMiddleware must run directly after authentication and before authorization.
    app.UseAuthentication();
    app.UseMiddleware<TenantResolutionMiddleware>();
    app.UseAuthorization();

    if (app.Environment.IsDevelopment())
    {
        app.MapOpenApi().AllowAnonymous();
    }

    // Liveness: process is up (no dependency checks). Readiness: dependencies tagged "ready" are healthy.
    app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
    app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") }).AllowAnonymous();

    app.MapIdentityEndpoints();
    app.MapAgencyEndpoints(registrationRateLimitPolicy: RateLimitPolicies.Authentication);
    app.MapClientEndpoints();
    app.MapProjectEndpoints();
    app.MapWebsiteEndpoints();
    app.MapActionsEndpoints();
    app.MapAutomationEndpoints();
app.MapCustomizationEndpoints();
app.MapSettingsEndpoints();
    app.MapMonitoringEndpoints();
    app.MapSeoEndpoints();
    app.MapPerformanceEndpoints();
    app.MapWorkEndpoints();
    app.MapSecurityEndpoints();
    app.MapIntegrationsEndpoints();
    app.MapDomainsEndpoints();
    app.MapInsightsEndpoints();
    app.MapTrafficEndpoints();
    app.MapCrmEndpoints();
    app.MapSalesEndpoints();
    app.MapFinanceEndpoints();

    await app.RunAsync();
    return 0;
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    Log.Fatal(ex, "AgencyHub.Api terminated unexpectedly");
    return 1;
}
finally
{
    await Log.CloseAndFlushAsync();
}

/// <summary>Entry point; partial declaration exposes it to WebApplicationFactory in integration tests.</summary>
public partial class Program;
