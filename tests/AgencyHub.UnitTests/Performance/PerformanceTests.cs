using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.Modules.Performance.Application;
using AgencyHub.Modules.Performance.Domain;

namespace AgencyHub.UnitTests.Performance;

public sealed class PageSpeedParsingTests
{
    /// <summary>Trimmed PageSpeed Insights v5 response with the fields the parser reads.</summary>
    private const string Response = """
        {
          "loadingExperience": {
            "metrics": {
              "LARGEST_CONTENTFUL_PAINT_MS": { "percentile": 3100, "category": "AVERAGE" },
              "INTERACTION_TO_NEXT_PAINT": { "percentile": 180, "category": "FAST" },
              "CUMULATIVE_LAYOUT_SHIFT_SCORE": { "percentile": 12, "category": "AVERAGE" }
            },
            "overall_category": "AVERAGE"
          },
          "lighthouseResult": {
            "categories": { "performance": { "score": 0.634 } },
            "audits": {
              "largest-contentful-paint": { "numericValue": 4123.4 },
              "cumulative-layout-shift": { "numericValue": 0.031 },
              "total-blocking-time": { "numericValue": 410 },
              "first-contentful-paint": { "numericValue": 1800 },
              "speed-index": { "numericValue": 3900 },
              "server-response-time": { "numericValue": 950 },
              "uses-optimized-images": { "title": "Görselleri verimli şekilde kodlayın", "details": { "type": "opportunity", "overallSavingsMs": 1200 } },
              "render-blocking-resources": { "title": "Oluşturmayı engelleyen kaynakları kaldırın", "details": { "type": "opportunity", "overallSavingsMs": 2400 } },
              "tiny": { "title": "Önemsiz", "details": { "type": "opportunity", "overallSavingsMs": 20 } },
              "diagnostic": { "title": "Tanı", "details": { "type": "table" } }
            }
          }
        }
        """;

    [Fact]
    public void Parses_score_lab_field_metrics_and_opportunities()
    {
        var m = PageSpeedClient.Parse(Response);

        Assert.NotNull(m);
        Assert.Equal(63, m.Score);
        Assert.Equal(4123.4, m.LcpMs);
        Assert.Equal(0.031, m.Cls);
        Assert.Equal(410, m.TbtMs);
        Assert.Equal(950, m.TtfbMs);
        Assert.Equal(3100, m.FieldLcpMs);
        Assert.Equal(180, m.FieldInpMs);
        Assert.Equal(0.12, m.FieldCls);
        Assert.Equal("AVERAGE", m.FieldCategory);
        Assert.Equal(["render-blocking-resources", "uses-optimized-images"], m.Opportunities.Select(o => o.Id)); // by savings, tiny ones dropped
    }

    [Fact]
    public void Missing_performance_score_returns_null()
    {
        Assert.Null(PageSpeedClient.Parse("""{ "lighthouseResult": { "categories": {} } }"""));
        Assert.Null(PageSpeedClient.Parse("""{ "lighthouseResult": { "categories": { "performance": { "score": null } } } }"""));
    }

    [Fact]
    public void Missing_field_data_leaves_field_metrics_empty()
    {
        var m = PageSpeedClient.Parse("""{ "lighthouseResult": { "categories": { "performance": { "score": 1 } }, "audits": {} } }""");

        Assert.NotNull(m);
        Assert.Equal(100, m.Score);
        Assert.Null(m.FieldLcpMs);
        Assert.Null(m.FieldCls);
        Assert.Empty(m.Opportunities);
    }
}

public sealed class PerformanceSiteTests
{
    [Fact]
    public void Errors_are_kept_until_a_successful_run_and_failures_retry_sooner()
    {
        var now = DateTimeOffset.UtcNow;
        var site = new PerformanceSite(Guid.NewGuid(), "a", "https://a.com", now);

        site.RecordError("kota doldu", now);
        Assert.Equal("kota doldu", site.LastError);
        Assert.Equal(now, site.NextRunAtUtc); // quota: still due

        site.RunFinished(now, TimeSpan.FromHours(3), "site yanıt vermedi");
        Assert.Equal("site yanıt vermedi", site.LastError);
        Assert.Equal(now.AddHours(3), site.NextRunAtUtc);

        site.RunFinished(now, TimeSpan.FromHours(24), null);
        Assert.Null(site.LastError);
        Assert.Null(site.LastErrorAtUtc);
        Assert.Equal(now.AddHours(24), site.NextRunAtUtc);
    }
}

public sealed class PerformanceRulesTests
{
    private static readonly PsiMeasurement Fast = new(97, 1200, 0.01, 50, 800, 1500, 200, null, null, null, null, []);

    [Fact]
    public void Fast_site_has_no_findings() => Assert.Empty(PerformanceRules.Evaluate("https://a.com", Fast, Fast));

    [Fact]
    public void Slow_mobile_site_produces_findings_with_opportunities()
    {
        var slow = Fast with
        {
            Score = 35,
            LcpMs = 6000,
            Cls = 0.3,
            TbtMs = 700,
            TtfbMs = 2000,
            Opportunities = [new Opportunity("render-blocking-resources", "Engelleyen kaynakları kaldırın", 2000)],
        };

        var findings = PerformanceRules.Evaluate("https://a.com", slow, Fast with { Score = 40 }).ToDictionary(f => f.RuleKey);

        Assert.Equal(FindingSeverity.High, findings["perf.mobile-score"].Severity);
        Assert.Contains("Engelleyen kaynakları kaldırın", findings["perf.mobile-score"].Recommendation, StringComparison.Ordinal);
        Assert.Equal(FindingSeverity.Medium, findings["perf.desktop-score"].Severity);
        Assert.Equal(FindingSeverity.High, findings["cwv.lcp"].Severity);
        Assert.Contains("6,0 sn", findings["cwv.lcp"].Evidence, StringComparison.Ordinal);
        Assert.Equal(FindingSeverity.High, findings["cwv.cls"].Severity);
        Assert.Equal(FindingSeverity.High, findings["cwv.tbt"].Severity);
        Assert.Equal(FindingSeverity.High, findings["perf.ttfb"].Severity);
    }

    [Fact]
    public void Field_data_wins_over_lab_data()
    {
        // Lab says LCP is poor, real users say it is good: no LCP finding. Field INP replaces the TBT proxy.
        var m = Fast with { LcpMs = 5000, FieldLcpMs = 2000, TbtMs = 900, FieldInpMs = 350 };

        var findings = PerformanceRules.Evaluate("https://a.com", m, null).ToDictionary(f => f.RuleKey);

        Assert.DoesNotContain("cwv.lcp", findings.Keys);
        Assert.DoesNotContain("cwv.tbt", findings.Keys);
        Assert.Equal(FindingSeverity.Medium, findings["cwv.inp"].Severity);
    }

    [Theory]
    [InlineData(89, FindingSeverity.Medium)]
    [InlineData(49, FindingSeverity.High)]
    public void Mobile_score_thresholds(int score, FindingSeverity expected) =>
        Assert.Equal(expected, Assert.Single(PerformanceRules.Evaluate("https://a.com", Fast with { Score = score }, null)).Severity);

    [Theory]
    [InlineData(null, null)]
    [InlineData(2500.0, 1)]
    [InlineData(2501.0, 2)]
    [InlineData(4000.0, 2)]
    [InlineData(4001.0, 3)]
    public void Vital_rating_uses_web_vitals_thresholds(double? lcp, int? expected) =>
        Assert.Equal((VitalRating?)expected, PerformanceQueries.Rate(lcp, PerformanceRules.LcpGood, PerformanceRules.LcpPoor));
}
