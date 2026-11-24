namespace AgencyHub.Infrastructure;

/// <summary>
/// Public address of the Angular client, used to build links in e-mails (invitations, task assignments, reports).
/// Always configured, never derived from the incoming request: a forged Host header must not be able to
/// redirect links that the platform sends to users.
/// </summary>
public sealed class WebClientOptions
{
    public const string SectionName = "WebClient";

    public string BaseUrl { get; set; } = "http://localhost:4200";

    public string Link(string relativePath) => $"{BaseUrl.TrimEnd('/')}/{relativePath.TrimStart('/')}";
}
