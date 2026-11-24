using System.Text.Json;
using AgencyHub.Modules.Traffic.Application;

namespace AgencyHub.UnitTests.Traffic;

public sealed class TrafficParsersTests
{
    [Fact]
    public void Ga4_batch_response_is_summarised()
    {
        const string json = """
            {"reports":[
              {"rows":[{"metricValues":[{"value":"1234"},{"value":"987"},{"value":"0.61234"},{"value":"95.44"}]}]},
              {"rows":[{"dimensionValues":[{"value":"Turkey"}],"metricValues":[{"value":"1000"}]},{"dimensionValues":[{"value":"Germany"}],"metricValues":[{"value":"120"}]}]},
              {"rows":[{"dimensionValues":[{"value":"mobile"}],"metricValues":[{"value":"800"}]}]},
              {},
              {"rows":[{"dimensionValues":[{"value":"/"}],"metricValues":[{"value":"2000"}]}]}
            ]}
            """;

        var summary = TrafficParsers.Ga4(json);

        Assert.Equal((1234d, 987d, 0.6123, 95.4), (summary.Sessions, summary.ActiveUsers, summary.EngagementRate, summary.AverageSessionSeconds));
        Assert.Equal(["Turkey", "Germany"], summary.Countries.Select(c => c.Name));
        Assert.Equal("mobile", Assert.Single(summary.Devices).Name);
        Assert.Empty(summary.Channels); // a report without rows (no data) is not an error
        Assert.Equal(2000, Assert.Single(summary.TopPages).Value);
    }

    [Fact]
    public void Ga4_batch_request_asks_for_totals_and_four_breakdowns()
    {
        using var doc = JsonDocument.Parse(TrafficParsers.Ga4BatchRequest());
        var requests = doc.RootElement.GetProperty("requests");

        Assert.Equal(5, requests.GetArrayLength());
        Assert.False(requests[0].TryGetProperty("dimensions", out _));
        Assert.Equal("pagePath", requests[4].GetProperty("dimensions")[0].GetProperty("name").GetString());
    }

    [Fact]
    public void Search_console_totals_and_queries()
    {
        var summary = TrafficParsers.SearchConsole(
            """{"rows":[{"clicks":320,"impressions":15000,"ctr":0.021333,"position":12.345}]}""",
            """{"rows":[{"keys":["ajans yazılım"],"clicks":40,"impressions":900,"ctr":0.04,"position":3.21}]}""");

        Assert.Equal((320d, 15000d, 0.0213, 12.3), (summary.Clicks, summary.Impressions, summary.Ctr, summary.Position));
        Assert.Equal("ajans yazılım", Assert.Single(summary.TopQueries).Query);
        Assert.Equal(0, TrafficParsers.SearchConsole("{}", null).Clicks); // no data yet
    }

    [Fact]
    public void Clarity_live_insights_are_read_defensively()
    {
        const string json = """
            [{"metricName":"Traffic","information":[{"totalSessionCount":"452","totalBotSessionCount":"3"}]},
             {"metricName":"ScrollDepth","information":[{"averageScrollDepth":58.3}]},
             {"metricName":"RageClickCount","information":[{"sessionsCount":"9","sessionsWithMetricPercentage":2.1}]},
             {"metricName":"Unknown","information":[]}]
            """;

        var summary = TrafficParsers.Clarity(json);

        Assert.Equal(452, summary.Sessions);
        Assert.Equal(58.3, summary.AverageScrollDepth);
        Assert.Equal(2.1, summary.RageClickPercent);
        Assert.Null(summary.DeadClickPercent);
        Assert.Null(TrafficParsers.Clarity("{}").Sessions);
    }

    [Fact]
    public void Property_lists_and_ids()
    {
        var properties = TrafficParsers.Ga4Properties("""{"accountSummaries":[{"displayName":"Ajans","propertySummaries":[{"property":"properties/123","displayName":"Site"}]}]}""");
        var sites = TrafficParsers.SearchConsoleSites("""{"siteEntry":[{"siteUrl":"sc-domain:ornek.com","permissionLevel":"siteOwner"},{"siteUrl":"https://x.com/","permissionLevel":"siteUnverifiedUser"}]}""");

        Assert.Equal(new GoogleProperty("properties/123", "Site (Ajans)"), Assert.Single(properties));
        Assert.Equal("sc-domain:ornek.com", Assert.Single(sites).Id);
        Assert.True(TrafficParsers.IsGa4PropertyId("properties/123456"));
        Assert.False(TrafficParsers.IsGa4PropertyId("properties/../../admin"));
        Assert.False(TrafficParsers.IsGa4PropertyId("123456"));
    }
}
