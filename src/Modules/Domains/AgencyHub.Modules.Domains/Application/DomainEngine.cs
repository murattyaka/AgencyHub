using System.Globalization;
using System.Text;
using System.Text.Json;
using AgencyHub.Infrastructure.NameResolution;
using AgencyHub.Infrastructure.Outbound;
using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Domains.Domain;
using AgencyHub.Modules.Domains.Infrastructure;
using AgencyHub.Modules.Settings.Contracts;
using AgencyHub.Modules.Website.Contracts;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgencyHub.Modules.Domains.Application;

internal sealed class DomainOptions
{
    public const string SectionName = "Domains";

    public int CheckIntervalHours { get; set; } = 24;

    public int TickSeconds { get; set; } = 30;

    public int DelayBetweenDomainsMilliseconds { get; set; } = 1000;
}

internal sealed record RdapResult(RdapStatus Status, DateTimeOffset? Expires, DateTimeOffset? Registered, string? Registrar);

internal interface IRdapClient
{
    Task<RdapResult> LookupAsync(string domain, CancellationToken cancellationToken);
}

/// <summary>
/// RDAP (RFC 9082/9083) lookups. The server for a TLD comes from the IANA bootstrap registry (cached for a day);
/// both requests go through the SSRF-safe client, so a malicious bootstrap entry still cannot reach internal hosts.
/// </summary>
internal sealed class RdapClient : IRdapClient, IDisposable
{
    private static readonly Uri Bootstrap = new("https://data.iana.org/rdap/dns.json");

    private readonly SafeHttpClient _http;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private (Dictionary<string, string> Servers, DateTimeOffset LoadedAt)? _bootstrap;

    public RdapClient(SafeHttpClient http, TimeProvider timeProvider)
    {
        _http = http;
        _timeProvider = timeProvider;
    }

    public async Task<RdapResult> LookupAsync(string domain, CancellationToken cancellationToken)
    {
        var servers = await LoadBootstrapAsync(cancellationToken);
        if (servers is null)
        {
            return new RdapResult(RdapStatus.Failed, null, null, null);
        }

        var tld = domain[(domain.LastIndexOf('.') + 1)..];
        if (!servers.TryGetValue(tld, out var baseUrl))
        {
            return new RdapResult(RdapStatus.Unsupported, null, null, null);
        }

        var response = await _http.GetProbeAsync(new Uri(new Uri(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/"), $"domain/{domain}"), 256 * 1024, cancellationToken);
        if (!response.Completed || response.StatusCode != 200 || response.Body is null)
        {
            return new RdapResult(RdapStatus.Failed, null, null, null);
        }

        return Parse(Encoding.UTF8.GetString(response.Body));
    }

    public void Dispose() => _lock.Dispose();

    internal static RdapResult Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            DateTimeOffset? expires = null, registered = null;
            if (root.TryGetProperty("events", out var events))
            {
                foreach (var e in events.EnumerateArray())
                {
                    var action = e.TryGetProperty("eventAction", out var a) ? a.GetString() : null;
                    var date = e.TryGetProperty("eventDate", out var d) && DateTimeOffset.TryParse(d.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : (DateTimeOffset?)null;
                    if (action == "expiration")
                    {
                        expires = date;
                    }
                    else if (action == "registration")
                    {
                        registered = date;
                    }
                }
            }

            string? registrar = null;
            if (root.TryGetProperty("entities", out var entities))
            {
                foreach (var entity in entities.EnumerateArray())
                {
                    if (entity.TryGetProperty("roles", out var roles) && roles.EnumerateArray().Any(r => r.GetString() == "registrar"))
                    {
                        registrar = VcardName(entity);
                        break;
                    }
                }
            }

            return new RdapResult(RdapStatus.Ok, expires, registered, registrar);
        }
        catch (JsonException)
        {
            return new RdapResult(RdapStatus.Failed, null, null, null);
        }
    }

    internal static Dictionary<string, string> ParseBootstrap(string json)
    {
        using var document = JsonDocument.Parse(json);
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var service in document.RootElement.GetProperty("services").EnumerateArray())
        {
            var tlds = service[0].EnumerateArray().Select(t => t.GetString()).OfType<string>();
            var url = service[1].EnumerateArray().Select(u => u.GetString()).OfType<string>().FirstOrDefault(u => u.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
            if (url is null)
            {
                continue;
            }

            foreach (var tld in tlds)
            {
                map[tld] = url;
            }
        }

        return map;
    }

    private static string? VcardName(JsonElement entity)
    {
        if (!entity.TryGetProperty("vcardArray", out var vcard) || vcard.GetArrayLength() < 2)
        {
            return null;
        }

        foreach (var property in vcard[1].EnumerateArray())
        {
            if (property.GetArrayLength() >= 4 && property[0].GetString() == "fn")
            {
                return property[3].GetString();
            }
        }

        return null;
    }

    private async Task<Dictionary<string, string>?> LoadBootstrapAsync(CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var now = _timeProvider.GetUtcNow();
            if (_bootstrap is { } cached && now - cached.LoadedAt < TimeSpan.FromDays(1))
            {
                return cached.Servers;
            }

            var response = await _http.GetProbeAsync(Bootstrap, 256 * 1024, cancellationToken);
            if (!response.Completed || response.StatusCode != 200 || response.Body is null)
            {
                return _bootstrap?.Servers;
            }

            try
            {
                var servers = ParseBootstrap(Encoding.UTF8.GetString(response.Body));
                _bootstrap = (servers, now);
                return servers;
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                return _bootstrap?.Servers;
            }
        }
        finally
        {
            _lock.Release();
        }
    }
}

/// <summary>Checks one profile: RDAP, NS, SPF/DMARC/MX; reports findings to the Action Center.</summary>
internal sealed class DomainChecker
{
    private readonly DomainsModuleDbContext _db;
    private readonly IRdapClient _rdap;
    private readonly IDnsRecordResolver _dns;
    private readonly IFindingSink _findings;
    private readonly TimeProvider _timeProvider;
    private readonly IOptions<DomainOptions> _options;
    private readonly IEnumerable<IAutomationEventPublisher> _automation;
    private readonly IEnumerable<ISettingsReader> _settings;

    public DomainChecker(
        DomainsModuleDbContext db,
        IRdapClient rdap,
        IDnsRecordResolver dns,
        IFindingSink findings,
        TimeProvider timeProvider,
        IOptions<DomainOptions> options,
        IEnumerable<IAutomationEventPublisher> automation,
        IEnumerable<ISettingsReader> settings)
    {
        _automation = automation;
        _settings = settings;
        _db = db;
        _rdap = rdap;
        _dns = dns;
        _findings = findings;
        _timeProvider = timeProvider;
        _options = options;
    }

    public async Task CheckAsync(Guid profileId, CancellationToken cancellationToken)
    {
        var profile = await _db.Profiles.SingleOrDefaultAsync(p => p.Id == profileId, cancellationToken);
        if (profile is null || !profile.IsEnabled)
        {
            return;
        }

        var errors = new List<string>();
        var rdap = await _rdap.LookupAsync(profile.Domain, cancellationToken);
        profile.RecordRegistration(rdap.Status, rdap.Expires, rdap.Registered, rdap.Registrar);
        if (rdap.Status == RdapStatus.Failed)
        {
            errors.Add("Kayıt bilgisi (RDAP) alınamadı.");
        }

        var now = _timeProvider.GetUtcNow();
        var ns = await _dns.GetNsAsync(profile.Domain, cancellationToken);
        if (ns.Status == DnsQueryStatus.Ok)
        {
            profile.RecordNameServers(ns.Records, now);
        }
        else if (ns.Status == DnsQueryStatus.Failed)
        {
            errors.Add("Nameserver sorgusu başarısız.");
        }

        await _findings.SyncAsync(profile.WebsiteId, DomainRules.DomainSource, DomainRules.DomainFindings(profile, now), cancellationToken);

        var txt = await _dns.GetTxtAsync(profile.Domain, cancellationToken);
        var dmarc = await _dns.GetTxtAsync("_dmarc." + profile.Domain, cancellationToken);
        var (mxStatus, mx) = await _dns.GetMxAsync(profile.Domain, cancellationToken);
        if (txt.Status == DnsQueryStatus.Failed || dmarc.Status == DnsQueryStatus.Failed || mxStatus == DnsQueryStatus.Failed)
        {
            // Unknown is not "missing": keep the previous e-mail findings instead of resolving or inventing them.
            errors.Add("E-posta DNS kayıtları okunamadı.");
        }
        else
        {
            var spf = txt.Records.Where(r => r.StartsWith("v=spf1", StringComparison.OrdinalIgnoreCase)).ToList();
            var dmarcRecords = dmarc.Records.Where(r => r.StartsWith("v=DMARC1", StringComparison.OrdinalIgnoreCase)).ToList();
            profile.RecordEmail(spf.FirstOrDefault(), dmarcRecords.FirstOrDefault(), mx.Select(m => m.Exchange));
            await _findings.SyncAsync(profile.WebsiteId, DomainRules.EmailSource, DomainRules.EmailFindings(spf, dmarcRecords, mx.Count > 0, profile.Domain), cancellationToken);
        }

        profile.Checked(_timeProvider.GetUtcNow(), TimeSpan.FromHours(_options.Value.CheckIntervalHours), errors.Count == 0 ? null : string.Join(" ", errors));
        await _db.SaveChangesAsync(cancellationToken);
        await PublishExpiryAsync(profile, now, cancellationToken);
    }

    /// <summary>"Alan adı bitiyor" for workflows (the agency's own threshold); keyed by expiry date, so each date is stored once.</summary>
    private async Task PublishExpiryAsync(DomainProfile profile, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var days = _settings.FirstOrDefault() is { } reader
            ? (await reader.GetAsync(cancellationToken)).GetInt(SettingKeys.DomainsExpiryWarningDays, DomainExpiryEvent.WarningDays)
            : DomainExpiryEvent.WarningDays;
        if (DomainExpiryEvent.Build(profile, now, days) is not { } expiring)
        {
            return;
        }

        foreach (var publisher in _automation)
        {
            await publisher.PublishAsync(expiring, cancellationToken);
        }
    }
}

/// <summary>Worker-only daily scheduler: sync profiles with websites, then check due domains one by one.</summary>
internal sealed partial class DomainScheduler : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _timeProvider;
    private readonly IOptions<DomainOptions> _options;
    private readonly ILogger<DomainScheduler> _logger;

    public DomainScheduler(IServiceScopeFactory scopes, TimeProvider timeProvider, IOptions<DomainOptions> options, ILogger<DomainScheduler> logger)
    {
        _scopes = scopes;
        _timeProvider = timeProvider;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_options.Value.TickSeconds), _timeProvider);
        do
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogTickFailed(_logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task TickAsync(CancellationToken cancellationToken)
    {
        await SynchronizeAsync(cancellationToken);

        var now = _timeProvider.GetUtcNow();
        List<(Guid Id, Guid AgencyId)> due;
        using (var scope = _scopes.CreateScope())
        {
            // SECURITY REVIEWED: platform scheduler reads ids/timing across tenants; checks run per tenant.
            due = await scope.ServiceProvider.GetRequiredService<DomainsModuleDbContext>().Profiles
                .IgnoreQueryFilters([TenantAwareDbContext.TenantFilterName]).AsNoTracking()
                .Where(p => p.IsEnabled && p.NextCheckAtUtc <= now)
                .OrderBy(p => p.NextCheckAtUtc)
                .Take(20)
                .Select(p => new ValueTuple<Guid, Guid>(p.Id, p.AgencyId))
                .ToListAsync(cancellationToken);
        }

        foreach (var (id, agencyId) in due)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
                await scope.ServiceProvider.GetRequiredService<DomainChecker>().CheckAsync(id, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogCheckFailed(_logger, ex, id);
            }

            if (_options.Value.DelayBetweenDomainsMilliseconds > 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(_options.Value.DelayBetweenDomainsMilliseconds), _timeProvider, cancellationToken);
            }
        }
    }

    private async Task SynchronizeAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<MonitoringTarget> targets;
        List<Guid> knownAgencies;
        using (var scope = _scopes.CreateScope())
        {
            targets = await scope.ServiceProvider.GetRequiredService<IWebsiteMonitoringTargets>().ListActiveAsync(cancellationToken);
            knownAgencies = await scope.ServiceProvider.GetRequiredService<DomainsModuleDbContext>().Profiles
                .IgnoreQueryFilters([TenantAwareDbContext.TenantFilterName]).AsNoTracking()
                .Select(p => p.AgencyId).Distinct().ToListAsync(cancellationToken);
        }

        foreach (var agencyId in targets.Select(t => t.AgencyId).Concat(knownAgencies).Distinct())
        {
            using var scope = _scopes.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
            var db = scope.ServiceProvider.GetRequiredService<DomainsModuleDbContext>();
            var agencyTargets = targets.Where(t => t.AgencyId == agencyId).ToDictionary(t => t.WebsiteId);
            foreach (var profile in await db.Profiles.ToListAsync(cancellationToken))
            {
                if (agencyTargets.Remove(profile.WebsiteId, out var target))
                {
                    profile.SetHost(target.Host);
                    profile.Enable();
                }
                else
                {
                    profile.Disable();
                }
            }

            foreach (var target in agencyTargets.Values)
            {
                db.Profiles.Add(new DomainProfile(target.WebsiteId, target.Host));
            }

            await db.SaveChangesAsync(cancellationToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Domain scheduler tick failed")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Domain check {ProfileId} failed")]
    private static partial void LogCheckFailed(ILogger logger, Exception exception, Guid profileId);
}

internal sealed record DomainProfileResponse(
    Guid WebsiteId,
    string Host,
    string Domain,
    RdapStatus RdapStatus,
    DateTimeOffset? ExpiresAtUtc,
    int? DaysToExpiry,
    string? Registrar,
    IReadOnlyList<string> NameServers,
    string? PreviousNameServers,
    DateTimeOffset? NameServersChangedAtUtc,
    string? SpfRecord,
    string? DmarcRecord,
    IReadOnlyList<string> MxHosts,
    DateTimeOffset? LastCheckedAtUtc,
    string? LastError);

internal sealed class DomainQueries
{
    private readonly DomainsModuleDbContext _db;
    private readonly TimeProvider _timeProvider;

    public DomainQueries(DomainsModuleDbContext db, TimeProvider timeProvider)
    {
        _db = db;
        _timeProvider = timeProvider;
    }

    public async Task<IReadOnlyList<DomainProfileResponse>> ListAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var profiles = await _db.Profiles.AsNoTracking().Where(p => p.IsEnabled).OrderBy(p => p.Domain).ToListAsync(cancellationToken);
        return profiles.Select(p => new DomainProfileResponse(
            p.WebsiteId,
            p.Host,
            p.Domain,
            p.RdapStatus,
            p.ExpiresAtUtc,
            p.ExpiresAtUtc is { } e ? (int)Math.Floor((e - now).TotalDays) : null,
            p.Registrar,
            Split(p.NameServers),
            p.PreviousNameServers,
            p.NameServersChangedAtUtc,
            p.SpfRecord,
            p.DmarcRecord,
            Split(p.MxHosts),
            p.LastCheckedAtUtc,
            p.LastError)).ToList();
    }

    private static string[] Split(string? value) => (value ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
}
