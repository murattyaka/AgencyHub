using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using AgencyHub.Infrastructure.Outbound;
using AgencyHub.Modules.Finance.Domain;
using AgencyHub.Modules.Finance.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgencyHub.Modules.Finance.Application;

internal sealed class FinanceOptions
{
    public const string SectionName = "Finance";

    public bool ExchangeRatesEnabled { get; set; } = true;

    /// <summary>TCMB publishes once per business day (~15:30 Turkey time); hourly polling catches it the same afternoon.</summary>
    public int ExchangeRateRefreshMinutes { get; set; } = 60;

    /// <summary>Fixed public source; the host must also be in TrustedApis:AllowedHosts.</summary>
    public Uri ExchangeRateSource { get; set; } = new("https://www.tcmb.gov.tr/kurlar/today.xml");

    public string[] Currencies { get; set; } = ["USD", "EUR", "GBP", "CHF"];
}

internal sealed record ParsedRate(string Currency, decimal ForexBuying, decimal ForexSelling);

internal sealed record RateBulletin(DateOnly Date, IReadOnlyList<ParsedRate> Rates);

/// <summary>Parses the TCMB "today.xml" bulletin. DTDs are prohibited (no XXE); rates are per 1 unit.</summary>
internal static class TcmbParser
{
    public static RateBulletin? Parse(string xml, IReadOnlyCollection<string> currencies)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var root = XDocument.Load(reader).Root;
            var dateText = root?.Attribute("Date")?.Value;
            if (root is null || !DateOnly.TryParseExact(dateText, "MM/dd/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                return null;
            }

            var rates = new List<ParsedRate>();
            foreach (var element in root.Elements("Currency"))
            {
                var code = element.Attribute("CurrencyCode")?.Value ?? element.Attribute("Kod")?.Value;
                if (code is null || !currencies.Contains(code, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                var unit = Number(element.Element("Unit")?.Value) ?? 1m;
                if (Number(element.Element("ForexBuying")?.Value) is { } buying && Number(element.Element("ForexSelling")?.Value) is { } selling && unit > 0)
                {
                    rates.Add(new ParsedRate(code.ToUpperInvariant(), Math.Round(buying / unit, 4), Math.Round(selling / unit, 4)));
                }
            }

            return new RateBulletin(date, rates);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static decimal? Number(string? value) =>
        decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;
}

/// <summary>Fetches the current TCMB bulletin and upserts it into the platform rate table.</summary>
internal sealed partial class ExchangeRateUpdater
{
    private readonly FinanceModuleDbContext _db;
    private readonly TrustedApiClient _http;
    private readonly IOptions<FinanceOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ExchangeRateUpdater> _logger;

    public ExchangeRateUpdater(FinanceModuleDbContext db, TrustedApiClient http, IOptions<FinanceOptions> options, TimeProvider timeProvider, ILogger<ExchangeRateUpdater> logger)
    {
        _db = db;
        _http = http;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <returns>Number of rates stored, or null when the bulletin could not be read.</returns>
    public async Task<int?> UpdateAsync(CancellationToken cancellationToken)
    {
        var response = await _http.GetAsync(_options.Value.ExchangeRateSource, null, cancellationToken);
        var bulletin = response.StatusCode == 200 ? TcmbParser.Parse(response.Body, _options.Value.Currencies) : null;
        if (bulletin is null)
        {
            LogFetchFailed(_logger, response.StatusCode, response.Error);
            return null;
        }

        return await StoreAsync(bulletin, cancellationToken);
    }

    internal async Task<int> StoreAsync(RateBulletin bulletin, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var existing = await _db.ExchangeRates.Where(r => r.Date == bulletin.Date).ToDictionaryAsync(r => r.Currency, cancellationToken);
        foreach (var rate in bulletin.Rates)
        {
            if (existing.TryGetValue(rate.Currency, out var row))
            {
                row.Update(rate.ForexBuying, rate.ForexSelling, now);
            }
            else
            {
                _db.ExchangeRates.Add(new ExchangeRate(bulletin.Date, rate.Currency, rate.ForexBuying, rate.ForexSelling, now));
            }
        }

        await _db.SaveChangesAsync(cancellationToken);
        return bulletin.Rates.Count;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "TCMB exchange rates could not be read (status {StatusCode}, error {Error})")]
    private static partial void LogFetchFailed(ILogger logger, int? statusCode, string? error);
}

/// <summary>Worker-only: refreshes TCMB rates periodically. Rates are platform data, so no tenant context is needed.</summary>
internal sealed partial class ExchangeRateScheduler : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IOptions<FinanceOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ExchangeRateScheduler> _logger;

    public ExchangeRateScheduler(IServiceScopeFactory scopes, IOptions<FinanceOptions> options, TimeProvider timeProvider, ILogger<ExchangeRateScheduler> logger)
    {
        _scopes = scopes;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Value.ExchangeRatesEnabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(5, _options.Value.ExchangeRateRefreshMinutes)), _timeProvider);
        do
        {
            try
            {
                using var scope = _scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<ExchangeRateUpdater>().UpdateAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogTickFailed(_logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Exchange rate refresh failed")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);
}
