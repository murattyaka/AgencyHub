using System.Net;
using System.Text;
using AgencyHub.Api.IntegrationTests.Infrastructure;
using AgencyHub.Modules.Customization.Application;
using AgencyHub.Modules.Customization.Contracts;
using AgencyHub.Modules.Settings.Application;
using AgencyHub.Modules.Settings.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgencyHub.Api.IntegrationTests.Customization;

/// <summary>Google reCAPTCHA on public forms: the server asks for and checks the answer; the answer itself is judged by a fake verifier here.</summary>
public sealed class PublicFormCaptchaTests : IDisposable
{
    private readonly ApiFactory _factory;

    public PublicFormCaptchaTests(SqlServerTestDatabase database)
    {
        _factory = new ApiFactory(
            database.ConnectionString,
            configureTestServices: services => services.Replace(ServiceDescriptor.Scoped<ICaptchaVerifier, FakeCaptcha>()));
    }

    public void Dispose() => _factory.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_configured_captcha_is_shown_required_and_can_be_switched_off_per_agency()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        using var anonymous = _factory.CreateClient();
        var form = await (await owner.Http.PostJsonAsync("/api/v1/forms", new FormRequest(
            "Doğrulamalı form", null, [new FormFieldDefinition("ad", "Ad", CustomFieldTypes.Text, true, null, null)], null, false, null, true))).ReadAsync<FormResponse>();
        var path = $"/api/v1/public/forms/{form.PublicToken}";

        var shown = await (await anonymous.GetAsync(path, Ct)).ReadAsync<PublicFormResponse>();
        using var noToken = await PostAsync(anonymous, path, """{"values":{"ad":"A"}}""");
        using var wrong = await PostAsync(anonymous, path, """{"values":{"ad":"A"},"captchaToken":"bad"}""");
        using var down = await PostAsync(anonymous, path, """{"values":{"ad":"A"},"captchaToken":"down"}""");
        using var good = await PostAsync(anonymous, path, """{"values":{"ad":"A"},"captchaToken":"good"}""");
        using var botWithoutToken = await PostAsync(anonymous, path, """{"values":{"ad":"A"},"hp":"x"}"""); // honeypot answers before any check

        var submissions = await (await owner.Http.GetPathAsync($"/api/v1/forms/{form.Id}/submissions")).ReadAsync<AgencyHub.SharedKernel.Pagination.PagedResult<SubmissionResponse>>();

        // The agency switches the CAPTCHA off: the key disappears and no answer is needed.
        (await owner.Http.PutJsonAsync("/api/v1/settings", new UpdateSettingsRequest(new Dictionary<string, string?> { [SettingKeys.FormCaptcha] = "off" }))).EnsureSuccessStatusCode();
        var shownOff = await (await anonymous.GetAsync(path, Ct)).ReadAsync<PublicFormResponse>();
        using var withoutCaptcha = await PostAsync(anonymous, path, """{"values":{"ad":"B"}}""");

        Assert.Equal("test-site-key", shown.CaptchaSiteKey);
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, down.StatusCode);
        Assert.Equal(HttpStatusCode.OK, good.StatusCode);
        Assert.Equal(HttpStatusCode.OK, botWithoutToken.StatusCode);
        Assert.Single(submissions.Items); // only the verified answer was stored
        Assert.Null(shownOff.CaptchaSiteKey);
        Assert.Equal(HttpStatusCode.OK, withoutCaptcha.StatusCode);
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient http, string path, string json) =>
        await http.PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"), Ct);

    private sealed class FakeCaptcha : ICaptchaVerifier
    {
        public bool IsConfigured => true;

        public string? SiteKey => "test-site-key";

        public Task<CaptchaResult> VerifyAsync(string? token, string? clientIp, CancellationToken cancellationToken) =>
            Task.FromResult(token switch { "good" => CaptchaResult.Passed, "down" => CaptchaResult.Unavailable, _ => CaptchaResult.Failed });
    }
}
