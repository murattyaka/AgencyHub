using System.Text.Json;
using AgencyHub.Infrastructure.Outbound;
using Microsoft.Extensions.Options;

namespace AgencyHub.Modules.Customization.Application;

/// <summary>
/// Google reCAPTCHA v2 ("I'm not a robot") for public forms. The keys are platform secrets (user-secrets or
/// environment variables, never appsettings in the repo); without both keys no CAPTCHA is asked for.
/// </summary>
internal sealed class CaptchaOptions
{
    public const string SectionName = "Captcha";

    /// <summary>Public key shown to visitors (rendered in the page).</summary>
    public string? SiteKey { get; set; }

    /// <summary>Private key used only by the server to verify answers.</summary>
    public string? SecretKey { get; set; }
}

internal enum CaptchaResult
{
    Passed = 1,
    Failed = 2,

    /// <summary>The verification service could not be reached: the visitor may try again.</summary>
    Unavailable = 3,
}

internal interface ICaptchaVerifier
{
    /// <summary>Both keys are configured.</summary>
    bool IsConfigured { get; }

    string? SiteKey { get; }

    Task<CaptchaResult> VerifyAsync(string? token, string? clientIp, CancellationToken cancellationToken);
}

/// <summary>Verifies answers at Google's fixed siteverify endpoint through <see cref="TrustedApiClient"/> (host allow-list).</summary>
internal sealed class RecaptchaVerifier : ICaptchaVerifier
{
    private static readonly Uri Endpoint = new("https://www.google.com/recaptcha/api/siteverify");

    private readonly TrustedApiClient _api;
    private readonly IOptions<CaptchaOptions> _options;

    public RecaptchaVerifier(TrustedApiClient api, IOptions<CaptchaOptions> options)
    {
        _api = api;
        _options = options;
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_options.Value.SiteKey) && !string.IsNullOrWhiteSpace(_options.Value.SecretKey);

    public string? SiteKey => IsConfigured ? _options.Value.SiteKey!.Trim() : null;

    public async Task<CaptchaResult> VerifyAsync(string? token, string? clientIp, CancellationToken cancellationToken)
    {
        // Tokens are a few hundred characters; anything else is not worth a request to Google.
        if (string.IsNullOrWhiteSpace(token) || token.Length > 4096)
        {
            return CaptchaResult.Failed;
        }

        var form = new Dictionary<string, string> { ["secret"] = _options.Value.SecretKey!.Trim(), ["response"] = token };
        if (!string.IsNullOrEmpty(clientIp))
        {
            form["remoteip"] = clientIp;
        }

        var response = await _api.PostFormAsync(Endpoint, form, cancellationToken);
        if (response.StatusCode is not 200)
        {
            return CaptchaResult.Unavailable;
        }

        try
        {
            using var document = JsonDocument.Parse(response.Body);
            return document.RootElement.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.True ? CaptchaResult.Passed : CaptchaResult.Failed;
        }
        catch (JsonException)
        {
            return CaptchaResult.Unavailable;
        }
    }
}
