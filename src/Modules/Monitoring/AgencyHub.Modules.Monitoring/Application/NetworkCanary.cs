using AgencyHub.Infrastructure.Outbound;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgencyHub.Modules.Monitoring.Application;

/// <summary>
/// Guards against false outage alerts when the Worker itself loses connectivity (risk P-12, single vantage point):
/// before a failed check may count, at least one well-known canary URL must be reachable. Results are cached for
/// a short time so a wave of failing checks costs one canary round, not one per site.
/// </summary>
internal sealed partial class NetworkCanary : IDisposable
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(30);

    private readonly SafeHttpClient _http;
    private readonly IOptions<MonitoringOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<NetworkCanary> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private (bool Healthy, DateTimeOffset At)? _last;

    public NetworkCanary(SafeHttpClient http, IOptions<MonitoringOptions> options, TimeProvider timeProvider, ILogger<NetworkCanary> logger)
    {
        _http = http;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>True when no canary is configured (disabled) or any canary answered with a non-5xx status.</summary>
    public async Task<bool> IsNetworkHealthyAsync(CancellationToken cancellationToken)
    {
        var urls = _options.Value.CanaryUrls;
        if (urls.Length == 0)
        {
            return true;
        }

        await _lock.WaitAsync(cancellationToken);
        try
        {
            var now = _timeProvider.GetUtcNow();
            if (_last is { } cached && now - cached.At < CacheFor)
            {
                return cached.Healthy;
            }

            var healthy = false;
            foreach (var url in urls)
            {
                var response = await _http.GetAsync(new Uri(url), cancellationToken);
                if (response.Completed && response.StatusCode is < 500)
                {
                    healthy = true;
                    break;
                }
            }

            if (!healthy)
            {
                LogNetworkDown(_logger, urls.Length);
            }

            _last = (healthy, now);
            return healthy;
        }
        finally
        {
            _lock.Release();
        }
    }

    public void Dispose() => _lock.Dispose();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Canary check failed for all {Count} canary URLs: the Worker's own network looks down; failed site checks are not counted")]
    private static partial void LogNetworkDown(ILogger logger, int count);
}
