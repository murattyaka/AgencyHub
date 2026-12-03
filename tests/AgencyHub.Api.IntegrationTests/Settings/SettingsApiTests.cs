using System.Net;
using System.Text;
using AgencyHub.Api.IntegrationTests.Auth;
using AgencyHub.Api.IntegrationTests.Infrastructure;
using AgencyHub.Infrastructure.Email;
using AgencyHub.Modules.Automation;
using AgencyHub.Modules.Automation.Application;
using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Automation.Domain;
using AgencyHub.Modules.Customization.Application;
using AgencyHub.Modules.Customization.Contracts;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Settings.Application;
using AgencyHub.Modules.Settings.Contracts;
using AgencyHub.SharedKernel.Pagination;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace AgencyHub.Api.IntegrationTests.Settings;

/// <summary>Ayarlar (ADR-048) end to end: agency values, platform defaults and bounds, and their effect on forms and workflows.</summary>
public sealed class SettingsApiTests : IDisposable
{
    private const string Settings = "/api/v1/settings";
    private const string Platform = "/api/v1/platform/settings";

    /// <summary>Filled with the first user's e-mail once it exists (options hold this array by reference).</summary>
    private readonly string[] _platformAdmins = new string[1];

    private readonly ApiFactory _factory;

    public SettingsApiTests(SqlServerTestDatabase database)
    {
        _factory = new ApiFactory(
            database.ConnectionString,
            settings: new Dictionary<string, string?>
            {
                ["Automation:MaxRunsPerWorkflowPerHour"] = "3", // appsettings fallback; settings must win over it
                ["Customization:MaxSubmissionsPerFormPerHour"] = "4",
            },
            configureTestServices: services =>
            {
                services.Replace(ServiceDescriptor.Singleton<IEmailSender>(new CapturingEmailSender()));
                services.Configure<PlatformOptions>(o => o.AdminEmails = _platformAdmins);
                var before = services.Where(d => d.ServiceType == typeof(IHostedService)).ToList();
                services.AddAutomationEngine();
                foreach (var added in services.Where(d => d.ServiceType == typeof(IHostedService) && !before.Contains(d)).ToList())
                {
                    services.Remove(added);
                }
            });
    }

    public void Dispose() => _factory.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Agency_admins_change_their_own_values_and_everyone_reads_the_appearance()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        using var member = await _factory.CreateAgencyUserClientAsync(AgencyRole.Member, owner.User.AgencyId);
        using var other = await _factory.CreateAgencyUserClientAsync();

        var initial = await (await owner.Http.GetPathAsync(Settings)).ReadAsync<SettingsResponse>();
        using var memberReads = await member.Http.GetPathAsync(Settings);
        using var memberWrites = await member.Http.PutJsonAsync(Settings, new UpdateSettingsRequest(new Dictionary<string, string?> { [SettingKeys.FinanceRunHour] = "9" }));

        using var outOfRange = await owner.Http.PutJsonAsync(Settings, new UpdateSettingsRequest(new Dictionary<string, string?> { [SettingKeys.FinanceRunHour] = "30", [SettingKeys.AccentColor] = "mavi" }));
        var problem = await outOfRange.Content.ReadAsStringAsync(Ct);
        using var platformKey = await owner.Http.PutJsonAsync(Settings, new UpdateSettingsRequest(new Dictionary<string, string?> { [SettingKeys.AutomationRunRetentionDays] = "10" }));
        using var unknownKey = await owner.Http.PutJsonAsync(Settings, new UpdateSettingsRequest(new Dictionary<string, string?> { ["nope"] = "1" }));

        var saved = await (await owner.Http.PutJsonAsync(Settings, new UpdateSettingsRequest(new Dictionary<string, string?>
        {
            [SettingKeys.FinanceRunHour] = "10",
            [SettingKeys.AccentColor] = "#0f766e",
            [SettingKeys.DefaultTheme] = "light",
        }))).ReadAsync<SettingsResponse>();
        var memberAppearance = await (await member.Http.GetPathAsync($"{Settings}/appearance")).ReadAsync<AppearanceResponse>();
        var otherAppearance = await (await other.Http.GetPathAsync($"{Settings}/appearance")).ReadAsync<AppearanceResponse>();
        var otherView = await (await other.Http.GetPathAsync(Settings)).ReadAsync<SettingsResponse>();

        var reset = await (await owner.Http.PutJsonAsync(Settings, new UpdateSettingsRequest(new Dictionary<string, string?> { [SettingKeys.FinanceRunHour] = null, [SettingKeys.AccentColor] = "" }))).ReadAsync<SettingsResponse>();

        Assert.Equal(14, initial.Items.Count); // platform-only keys are not offered to agencies
        Assert.DoesNotContain(initial.Items, i => i.Key == SettingKeys.AutomationRunRetentionDays);
        Assert.All(initial.Items, i => Assert.False(i.IsCustom));
        Assert.Equal(HttpStatusCode.Forbidden, memberReads.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, memberWrites.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, outOfRange.StatusCode);
        Assert.Contains("values.finance.runHour", problem, StringComparison.Ordinal);
        Assert.Contains("values.appearance.accentColor", problem, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, platformKey.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknownKey.StatusCode);
        var runHour = saved.Items.Single(i => i.Key == SettingKeys.FinanceRunHour);
        Assert.Equal(("10", "8", true), (runHour.Value, runHour.Default, runHour.IsCustom));
        Assert.Equal(("#0F766E", "light"), (memberAppearance.AccentColor, memberAppearance.DefaultTheme));
        Assert.Equal((null, "dark"), (otherAppearance.AccentColor, otherAppearance.DefaultTheme)); // other agency untouched
        Assert.All(otherView.Items, i => Assert.False(i.IsCustom));
        Assert.All(reset.Items.Where(i => i.Key is SettingKeys.FinanceRunHour or SettingKeys.AccentColor), i => Assert.False(i.IsCustom));
        Assert.Contains(reset.Items, i => i.Key == SettingKeys.DefaultTheme && i.IsCustom);
    }

    [Fact]
    public async Task Only_configured_platform_admins_set_defaults_and_bounds()
    {
        using var admin = await _factory.CreateAgencyUserClientAsync();
        using var agencyOwner = await _factory.CreateAgencyUserClientAsync();
        _platformAdmins[0] = admin.User.Email.ToUpperInvariant(); // case-insensitive

        var adminIdentity = await (await admin.Http.GetPathAsync($"{Settings}/me")).ReadAsync<WhoAmIResponse>();
        var ownerIdentity = await (await agencyOwner.Http.GetPathAsync($"{Settings}/me")).ReadAsync<WhoAmIResponse>();
        using var ownerReads = await agencyOwner.Http.GetPathAsync(Platform);
        using var ownerWrites = await agencyOwner.Http.PutJsonAsync(Platform, new UpdatePlatformRequest([new PlatformChange(SettingKeys.AutomationMaxRunsPerHour, "50", null, null)]));

        using var crossed = await admin.Http.PutJsonAsync(Platform, new UpdatePlatformRequest([new PlatformChange(SettingKeys.FormSubmissionRetentionDays, null, 400, 90)]));
        using var outsideCode = await admin.Http.PutJsonAsync(Platform, new UpdatePlatformRequest([new PlatformChange(SettingKeys.FormSubmissionRetentionDays, null, 1, null)]));
        using var defaultOutside = await admin.Http.PutJsonAsync(Platform, new UpdatePlatformRequest([new PlatformChange(SettingKeys.FormSubmissionRetentionDays, "700", 90, 365)]));
        using var boundsOnPlatformKey = await admin.Http.PutJsonAsync(Platform, new UpdatePlatformRequest([new PlatformChange(SettingKeys.AutomationRunRetentionDays, null, 10, 100)]));

        var all = await (await admin.Http.GetPathAsync(Platform)).ReadAsync<PlatformSettingsResponse>();
        var updated = await (await admin.Http.PutJsonAsync(Platform, new UpdatePlatformRequest(
        [
            new PlatformChange(SettingKeys.AutomationMaxRunsPerHour, "50", null, 200),
            new PlatformChange(SettingKeys.FormSubmissionRetentionDays, "180", 90, 365),
            new PlatformChange(SettingKeys.AutomationRunRetentionDays, "120", null, null),
        ]))).ReadAsync<PlatformSettingsResponse>();

        // The agency sees the platform's default and the tighter bounds, and cannot leave them.
        var view = await (await agencyOwner.Http.GetPathAsync(Settings)).ReadAsync<SettingsResponse>();
        using var beyondBounds = await agencyOwner.Http.PutJsonAsync(Settings, new UpdateSettingsRequest(new Dictionary<string, string?> { [SettingKeys.FormSubmissionRetentionDays] = "700", [SettingKeys.AutomationMaxRunsPerHour] = "201" }));
        var problem = await beyondBounds.Content.ReadAsStringAsync(Ct);

        var cleared = await (await admin.Http.PutJsonAsync(Platform, new UpdatePlatformRequest([new PlatformChange(SettingKeys.FormSubmissionRetentionDays, null, null, null)]))).ReadAsync<PlatformSettingsResponse>();

        // Platform changes have their own history (platform administrators only); a change back to nothing is recorded too.
        var history = await (await admin.Http.GetPathAsync($"{Platform}/audit")).ReadAsync<List<SettingAuditItem>>();
        using var ownerHistory = await agencyOwner.Http.GetPathAsync($"{Platform}/audit");
        var retentionChanges = history.Where(h => h.Key == SettingKeys.FormSubmissionRetentionDays).ToList();
        Assert.Equal(HttpStatusCode.Forbidden, ownerHistory.StatusCode);
        Assert.Equal((null, "varsayılan 180 · alt 90 · üst 365"), (retentionChanges[1].OldValue, retentionChanges[1].NewValue));
        Assert.Equal(("varsayılan 180 · alt 90 · üst 365", null), (retentionChanges[0].OldValue, retentionChanges[0].NewValue)); // newest first: the clearing
        Assert.Contains(history, h => h.Key == SettingKeys.AutomationMaxRunsPerHour && h.NewValue == "varsayılan 50 · üst 200");
        Assert.All(history, h => Assert.False(string.IsNullOrEmpty(h.ChangedBy)));

        Assert.True(adminIdentity.IsPlatformAdmin);
        Assert.False(ownerIdentity.IsPlatformAdmin);
        Assert.Equal(HttpStatusCode.Forbidden, ownerReads.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, ownerWrites.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, crossed.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, outsideCode.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, defaultOutside.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, boundsOnPlatformKey.StatusCode);
        Assert.Equal(16, all.Items.Count);
        Assert.Equal("180", updated.Items.Single(i => i.Key == SettingKeys.FormSubmissionRetentionDays).DefaultOverride);
        var retention = view.Items.Single(i => i.Key == SettingKeys.FormSubmissionRetentionDays);
        Assert.Equal(("180", "180", 90, 365, false), (retention.Value, retention.Default, retention.Min, retention.Max, retention.IsCustom));
        var maxRuns = view.Items.Single(i => i.Key == SettingKeys.AutomationMaxRunsPerHour);
        Assert.Equal(("50", 200), (maxRuns.Value, maxRuns.Max));
        Assert.Contains("values.forms.submissionRetentionDays", problem, StringComparison.Ordinal);
        Assert.Contains("values.automation.maxRunsPerHour", problem, StringComparison.Ordinal);
        Assert.Null(cleared.Items.Single(i => i.Key == SettingKeys.FormSubmissionRetentionDays).DefaultOverride);
    }

    [Fact]
    public async Task Settings_change_how_forms_and_workflows_behave()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var agencyId = owner.User.AgencyId;
        using var anonymous = _factory.CreateClient();

        // Forms: the appsettings cap is 4 per hour; the agency lowers it to 2.
        var form = await (await owner.Http.PostJsonAsync("/api/v1/forms", new FormRequest(
            "Hızlı form", null, [new FormFieldDefinition("ad", "Ad", CustomFieldTypes.Text, true, null, null)], null, false, null, true))).ReadAsync<FormResponse>();
        (await owner.Http.PutJsonAsync(Settings, new UpdateSettingsRequest(new Dictionary<string, string?> { [SettingKeys.FormMaxSubmissionsPerHour] = "2" }))).EnsureSuccessStatusCode();
        var path = $"/api/v1/public/forms/{form.PublicToken}";
        using var first = await PostAsync(anonymous, path, """{"values":{"ad":"A"}}""");
        using var second = await PostAsync(anonymous, path, """{"values":{"ad":"B"}}""");
        using var third = await PostAsync(anonymous, path, """{"values":{"ad":"C"}}""");

        // Workflows: the appsettings cap is 3 runs per hour; the agency raises it to 5.
        (await owner.Http.PutJsonAsync(Settings, new UpdateSettingsRequest(new Dictionary<string, string?> { [SettingKeys.AutomationMaxRunsPerHour] = "5" }))).EnsureSuccessStatusCode();
        var definition = new WorkflowDefinition(
            new TriggerDefinition(TriggerKind.Manual, null, null), null,
            [new ActionDefinition(AutomationCatalog.EmailAction, new Dictionary<string, string?> { ["recipients"] = "Admins", ["subject"] = "Çalıştı", ["body"] = "x" })]);
        var created = await (await owner.Http.PostJsonAsync("/api/v1/automation/workflows", new WorkflowRequest("Sınır", null, definition))).ReadAsync<WorkflowDetail>();
        (await owner.Http.PostJsonAsync($"/api/v1/automation/workflows/{created.Id}/publish", new { })).EnsureSuccessStatusCode();
        for (var i = 0; i < 6; i++)
        {
            (await owner.Http.PostJsonAsync($"/api/v1/automation/workflows/{created.Id}/run", new { })).EnsureSuccessStatusCode();
        }

        using (var scope = _factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
            await scope.ServiceProvider.GetRequiredService<WorkflowEngine>().RunPendingAsync(Ct);
        }

        var runs = (await (await owner.Http.GetPathAsync($"/api/v1/automation/workflows/{created.Id}/runs?pageSize=20")).ReadAsync<PagedResult<RunResponse>>()).Items;

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal((HttpStatusCode)429, third.StatusCode);
        Assert.Equal(5, runs.Count(r => r.Status == RunStatus.Succeeded));
        var limited = Assert.Single(runs, r => r.Status == RunStatus.RateLimited);
        Assert.Contains("(5)", limited.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_time_zone_setting_moves_scheduled_workflows_and_republishing_follows_it()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var agencyId = owner.User.AgencyId;
        var newYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var istanbul = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");

        using var unknown = await owner.Http.PutJsonAsync(Settings, new UpdateSettingsRequest(new Dictionary<string, string?> { [SettingKeys.TimeZone] = "Mars/Olympus" }));
        (await owner.Http.PutJsonAsync(Settings, new UpdateSettingsRequest(new Dictionary<string, string?> { [SettingKeys.TimeZone] = "America/New_York" }))).EnsureSuccessStatusCode();

        var daily = new WorkflowDefinition(
            new TriggerDefinition(TriggerKind.Schedule, null, new ScheduleDefinition(ScheduleFrequency.Daily, 9, 0, null, null)), null,
            [new ActionDefinition(AutomationCatalog.EmailAction, new Dictionary<string, string?> { ["recipients"] = "Admins", ["subject"] = "Günaydın", ["body"] = "x" })]);
        var created = await (await owner.Http.PostJsonAsync("/api/v1/automation/workflows", new WorkflowRequest("Sabah", null, daily))).ReadAsync<WorkflowDetail>();
        var published = await (await owner.Http.PostJsonAsync($"/api/v1/automation/workflows/{created.Id}/publish", new { })).ReadAsync<WorkflowDetail>();

        // Changing the zone re-plans the next run on the next engine pass: same clock time, different instant.
        (await owner.Http.PutJsonAsync(Settings, new UpdateSettingsRequest(new Dictionary<string, string?> { [SettingKeys.TimeZone] = "Europe/Istanbul" }))).EnsureSuccessStatusCode();
        using (var scope = _factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
            await scope.ServiceProvider.GetRequiredService<WorkflowEngine>().RunPendingAsync(Ct);
        }

        var replanned = await (await owner.Http.GetPathAsync($"/api/v1/automation/workflows/{created.Id}")).ReadAsync<WorkflowDetail>();

        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        var inNewYork = TimeZoneInfo.ConvertTime(published.NextRunAtUtc!.Value, newYork);
        Assert.Equal((9, 0), (inNewYork.Hour, inNewYork.Minute));
        var inIstanbul = TimeZoneInfo.ConvertTime(replanned.NextRunAtUtc!.Value, istanbul);
        Assert.Equal((9, 0), (inIstanbul.Hour, inIstanbul.Minute));
        Assert.NotEqual(published.NextRunAtUtc, replanned.NextRunAtUtc);
        Assert.True(replanned.NextRunAtUtc > DateTimeOffset.UtcNow);
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient http, string path, string json) =>
        await http.PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"), Ct);
}
