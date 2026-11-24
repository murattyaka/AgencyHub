using System.Net;
using AgencyHub.Api.IntegrationTests.Auth;
using AgencyHub.Api.IntegrationTests.Infrastructure;
using AgencyHub.Infrastructure.Ai;
using AgencyHub.Infrastructure.Email;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Insights;
using AgencyHub.Modules.Insights.Application;
using AgencyHub.Modules.Insights.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgencyHub.Api.IntegrationTests.Insights;

public sealed class InsightsApiTests : IDisposable
{
    private readonly FakeAi _ai = new();
    private readonly CapturingEmailSender _mail = new();
    private readonly ApiFactory _factory;

    public InsightsApiTests(SqlServerTestDatabase database)
    {
        _factory = new ApiFactory(database.ConnectionString, configureTestServices: services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IAiTextGenerator>(_ai));
            services.Replace(ServiceDescriptor.Singleton<IEmailSender>(_mail));
        });
    }

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Report_is_available_as_json_and_excel_and_can_be_sent()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        await owner.Http.CreateAndReadIdAsync("/api/v1/tasks", new { title = "Görev", type = "Task", status = "Todo", priority = "Medium" });

        var report = await (await owner.Http.GetPathAsync("/api/v1/insights/report")).ReadAsync<ReportData>();
        using var excel = await owner.Http.GetPathAsync("/api/v1/insights/report.xlsx");
        var sent = await (await owner.Http.PostJsonAsync("/api/v1/insights/report/send", new { })).ReadAsync<SendReportResponse>();

        Assert.Equal(1, report.AgencyMetrics.Single(m => m.Key == "tasks.open").Value);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", excel.Content.Headers.ContentType?.MediaType);
        Assert.Equal((byte)'P', (await excel.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken))[0]); // ZIP signature "PK"
        Assert.Equal(1, sent.Recipients);
        Assert.Contains(_mail.Sent, m => m.Subject.Contains("Haftalık rapor", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_consent_the_advisor_never_calls_the_ai()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        _ai.Configured = true;

        var run = await (await owner.Http.PostJsonAsync("/api/v1/insights/advisor/runs", new { })).ReadAsync<AdvisorRunResponse>();

        Assert.Equal(AdvisorSource.Rules, run.Source);
        Assert.Contains("kapalı", run.Note, StringComparison.Ordinal);
        Assert.Equal(0, _ai.Calls);
    }

    [Fact]
    public async Task With_consent_the_ai_answer_is_stored_and_a_cooldown_applies()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        _ai.Configured = true;
        (await owner.Http.PutJsonAsync("/api/v1/insights/settings", new { weeklyReportEnabled = true, aiEnabled = true })).EnsureSuccessStatusCode();

        var run = await (await owner.Http.PostJsonAsync("/api/v1/insights/advisor/runs", new { })).ReadAsync<AdvisorRunResponse>();
        using var again = await owner.Http.PostJsonAsync("/api/v1/insights/advisor/runs", new { });
        var history = await (await owner.Http.GetPathAsync("/api/v1/insights/advisor/runs")).ReadAsync<List<AdvisorRunResponse>>();

        Assert.Equal(AdvisorSource.Ai, run.Source);
        Assert.Equal("Yapay zekâ özeti", run.Summary);
        Assert.Equal("high", Assert.Single(run.Items).Confidence);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, again.StatusCode);
        Assert.Single(history);
        Assert.DoesNotContain("@test.local", _ai.LastPrompt, StringComparison.Ordinal); // no member e-mails leave the platform
    }

    [Fact]
    public async Task Ai_failure_falls_back_to_the_rule_based_plan()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        _ai.Configured = true;
        _ai.Fail = true;
        (await owner.Http.PutJsonAsync("/api/v1/insights/settings", new { weeklyReportEnabled = false, aiEnabled = true })).EnsureSuccessStatusCode();

        var run = await (await owner.Http.PostJsonAsync("/api/v1/insights/advisor/runs", new { })).ReadAsync<AdvisorRunResponse>();

        Assert.Equal(AdvisorSource.Rules, run.Source);
        Assert.Contains("rate limit", run.Note, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_admins_change_settings_and_viewers_cannot_run_the_advisor()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        using var member = await _factory.CreateAgencyUserClientAsync(AgencyRole.Member, owner.User.AgencyId);
        using var viewer = await _factory.CreateAgencyUserClientAsync(AgencyRole.Viewer, owner.User.AgencyId);

        using var memberSettings = await member.Http.PutJsonAsync("/api/v1/insights/settings", new { weeklyReportEnabled = true, aiEnabled = true });
        using var viewerRun = await viewer.Http.PostJsonAsync("/api/v1/insights/advisor/runs", new { });
        using var viewerReport = await viewer.Http.GetPathAsync("/api/v1/insights/report");

        Assert.Equal(HttpStatusCode.Forbidden, memberSettings.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, viewerRun.StatusCode);
        Assert.Equal(HttpStatusCode.OK, viewerReport.StatusCode);
    }

    private sealed class FakeAi : IAiTextGenerator
    {
        public bool Configured { get; set; }

        public bool Fail { get; set; }

        public int Calls { get; private set; }

        public string LastPrompt { get; private set; } = string.Empty;

        public bool IsConfigured => Configured;

        public Task<AiResult> GenerateJsonAsync(AiRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            LastPrompt = request.Prompt;
            return Task.FromResult(Fail
                ? new AiResult(false, null, "Anthropic rate limit reached; try again later.", "claude-opus-5-5", 0, 0)
                : new AiResult(true, """{"summary":"Yapay zekâ özeti","items":[{"priority":1,"title":"SSL","website":"Site","why":"w","evidence":"e","recommendation":"r","effort":"1 sa","confidence":"high"}]}""", null, "claude-opus-5-5", 1200, 300));
        }
    }
}
