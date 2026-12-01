using AgencyHub.Infrastructure.Outbound;
using AgencyHub.Modules.Customization.Application;
using Microsoft.Extensions.Options;

namespace AgencyHub.UnitTests.Customization;

public sealed class RecaptchaVerifierTests
{
    private static RecaptchaVerifier Verifier(string? site, string? secret) =>
        new(new TrustedApiClient(Options.Create(new TrustedApiOptions())), Options.Create(new CaptchaOptions { SiteKey = site, SecretKey = secret }));

    [Theory]
    [InlineData(null, null, false)]
    [InlineData("site", null, false)]
    [InlineData(null, "secret", false)]
    [InlineData(" ", "secret", false)]
    [InlineData("site", "secret", true)]
    public void It_is_configured_only_when_both_keys_are_set(string? site, string? secret, bool configured)
    {
        var verifier = Verifier(site, secret);

        Assert.Equal(configured, verifier.IsConfigured);
        Assert.Equal(configured ? site : null, verifier.SiteKey);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_missing_answer_fails_without_calling_google(string? token) =>
        Assert.Equal(CaptchaResult.Failed, await Verifier("site", "secret").VerifyAsync(token, "203.0.113.5", TestContext.Current.CancellationToken));

    [Fact]
    public async Task An_oversized_answer_fails_without_calling_google() =>
        Assert.Equal(CaptchaResult.Failed, await Verifier("site", "secret").VerifyAsync(new string('x', 5000), null, TestContext.Current.CancellationToken));

    [Fact]
    public void Google_is_an_allowed_trusted_host_so_the_check_can_run()
    {
        Assert.Contains("www.google.com", new TrustedApiOptions().AllowedHosts);
    }
}
