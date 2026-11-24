using System.Buffers.Binary;
using System.Text;
using AgencyHub.Infrastructure.NameResolution;
using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.Modules.Security.Application;
using AgencyHub.Modules.Security.Domain;

namespace AgencyHub.UnitTests.Security;

public sealed class SecurityRulesTests
{
    private const string SoftNotFound = "<!doctype html><html><head><title>Bulunamadı</title></head><body>ref: refs/heads [core] DB_PASSWORD PHP Version Index of</body></html>";

    private static Finding? Probe(string path, string body, int status = 200) => SecurityRules.EvaluateProbe(new ProbeResult(path, status, body, null));

    [Theory]
    [InlineData("/.git/HEAD", "ref: refs/heads/main\n", "security.git-exposed")]
    [InlineData("/.git/HEAD", "3f786850e387550fdab836ed7e6dc881de23001b\n", "security.git-exposed")]
    [InlineData("/.git/config", "[core]\n\trepositoryformatversion = 0\n", "security.git-exposed")]
    [InlineData("/.env", "APP_ENV=production\nDB_PASSWORD=x\n", "security.env-exposed")]
    [InlineData("/wp-config.php.bak", "<?php\ndefine( 'DB_PASSWORD', 'x' );", "security.config-backup")]
    [InlineData("/.htpasswd", "admin:$apr1$abc$def\n", "security.htpasswd")]
    [InlineData("/phpinfo.php", "<title>phpinfo()</title> PHP Version 8.1.2", "security.phpinfo")]
    [InlineData("/server-status", "<h1>Apache Server Status for example</h1>", "security.server-status")]
    [InlineData("/debug.log", "[01-Jan-2026] PHP Warning: Undefined variable", "security.debug-log")]
    [InlineData("/uploads/", "<html><head><title>Index of /uploads</title>", "security.directory-listing")]
    [InlineData("/images/", "<pre>[To Parent Directory]</pre>", "security.directory-listing")]
    [InlineData("/wp-json/wp/v2/users", "[{\"id\":1,\"slug\":\"admin\"}]", "security.wp-user-enum")]
    [InlineData("/xmlrpc.php", "XML-RPC server accepts POST requests only.", "security.xmlrpc")]
    public void Real_exposures_are_detected_by_their_signature(string path, string body, string rule)
    {
        Assert.Equal(rule, Probe(path, body)?.RuleKey);
    }

    [Theory]
    [InlineData("/.git/HEAD")]
    [InlineData("/.git/config")]
    [InlineData("/.env")]
    [InlineData("/wp-config.php.bak")]
    [InlineData("/.htpasswd")]
    [InlineData("/phpinfo.php")]
    [InlineData("/uploads/")]
    [InlineData("/wp-json/wp/v2/users")]
    public void Soft_404_pages_never_produce_findings(string path)
    {
        Assert.Null(Probe(path, SoftNotFound));
    }

    [Fact]
    public void DS_Store_is_recognised_by_its_magic_bytes()
    {
        var body = Encoding.Latin1.GetString([0, 0, 0, 1, (byte)'B', (byte)'u', (byte)'d', (byte)'1', 0, 0]);

        Assert.Equal("security.ds-store", Probe("/.DS_Store", body)?.RuleKey);
    }

    [Theory]
    [InlineData("PHP/7.4.3", FindingSeverity.High)]   // support ended 2022
    [InlineData("PHP/8.2.10", FindingSeverity.Low)]   // ends 2026-12-31: within 90 days of the scan date
    [InlineData("PHP/8.3.1", null)]
    public void Php_end_of_life_follows_the_support_calendar(string poweredBy, FindingSeverity? expected)
    {
        var findings = SecurityRules.Evaluate(Observations(new() { ["X-Powered-By"] = poweredBy }));

        Assert.Equal(expected, findings.SingleOrDefault(f => f.RuleKey == "security.php-eol")?.Severity);
    }

    [Theory]
    [InlineData("Apache/2.4.29 (Ubuntu)", true)]
    [InlineData("nginx/1.18.0", true)]
    [InlineData("nginx", false)]
    [InlineData("cloudflare", false)]
    public void Server_version_disclosure_needs_a_version_number(string server, bool expected)
    {
        var findings = SecurityRules.Evaluate(Observations(new() { ["Server"] = server }));

        Assert.Equal(expected, findings.Any(f => f.RuleKey == "security.server-version"));
    }

    [Fact]
    public void Outdated_wordpress_is_reported_only_when_the_latest_version_is_known()
    {
        const string html = "<html><head><meta name=\"generator\" content=\"WordPress 6.4.2\"></head></html>";

        var known = SecurityRules.Evaluate(Observations([], html, latestWordPress: "6.8.1"));
        var unknown = SecurityRules.Evaluate(Observations([], html, latestWordPress: null));
        var current = SecurityRules.Evaluate(Observations([], html, latestWordPress: "6.4.5"));

        Assert.Contains(known, f => f.RuleKey == "security.wordpress-outdated");
        Assert.DoesNotContain(unknown, f => f.RuleKey == "security.wordpress-outdated");
        Assert.DoesNotContain(current, f => f.RuleKey == "security.wordpress-outdated"); // patch releases only
        Assert.Contains(known, f => f.RuleKey == "security.cms-version");
    }

    [Fact]
    public void Cms_is_detected_from_generator_or_paths()
    {
        Assert.Equal(new CmsInfo("WordPress", null), SecurityRules.DetectCms("<link href='/wp-content/themes/x.css'>", new Dictionary<string, string>()));
        Assert.Equal(new CmsInfo("Joomla", null), SecurityRules.DetectCms("<meta name=\"generator\" content=\"Joomla! - Open Source Content Management\">", new Dictionary<string, string>()));
        Assert.Null(SecurityRules.DetectCms("<html></html>", new Dictionary<string, string>()));
    }

    [Fact]
    public void Risk_score_is_100_minus_transparent_weights()
    {
        Assert.Equal(100, RiskScore.Calculate([]));
        Assert.Equal(48, RiskScore.Calculate([FindingSeverity.Critical, FindingSeverity.High, FindingSeverity.Medium]));
        Assert.Equal(0, RiskScore.Calculate([FindingSeverity.Critical, FindingSeverity.Critical, FindingSeverity.Critical, FindingSeverity.Critical]));
    }

    private static ScanObservations Observations(Dictionary<string, string> headers, string html = "<html></html>", string? latestWordPress = null) =>
        new(headers, html, [], latestWordPress, new DateOnly(2026, 11, 13));
}

public sealed class ChangeMonitoringTests
{
    [Fact]
    public void Script_hosts_are_external_only_and_text_ignores_scripts()
    {
        const string html = """
            <html><head><title> Mağaza </title>
            <script src="/local.js"></script>
            <script src="https://cdn.example.com/a.js"></script>
            <script src="//Stats.Example.org/t.js"></script>
            <script>var hidden = 1;</script></head>
            <body><p>Merhaba   dünya</p></body></html>
            """;

        var (title, text, hosts) = SecurityScanner.Fingerprint(html, new Uri("https://shop.example.com/"));

        Assert.Equal("Mağaza", title);
        Assert.Equal(["cdn.example.com", "stats.example.org"], hosts);
        Assert.Equal("Merhaba dünya", text);
    }

    [Fact]
    public void First_scan_sets_the_baseline_and_new_hosts_are_reported_until_approved()
    {
        var site = new SecuritySite(Guid.NewGuid(), "Site", "https://shop.example.com/");
        Assert.Null(ChangeDetector.UnapprovedScripts(site, ["cdn.example.com"])); // no baseline yet

        site.ApproveScriptHosts(["cdn.example.com"]);
        var finding = ChangeDetector.UnapprovedScripts(site, ["cdn.example.com", "evil.example.net"]);
        Assert.Equal(FindingSeverity.High, finding?.Severity);
        Assert.Contains("evil.example.net", finding!.Evidence, StringComparison.Ordinal);

        site.ApproveScriptHosts(site.ApprovedHosts().Append("evil.example.net"));
        Assert.Null(ChangeDetector.UnapprovedScripts(site, ["cdn.example.com", "evil.example.net"]));
    }

    [Fact]
    public void Change_summary_names_title_and_script_changes()
    {
        var previous = new SiteSnapshot(Guid.NewGuid(), DateTimeOffset.UtcNow, "Eski", "AAA", ["cdn.example.com"], null);

        Assert.Null(ChangeDetector.Summarize(previous, "Eski", "AAA", ["cdn.example.com"]));
        Assert.Equal("Sayfa içeriği değişti.", ChangeDetector.Summarize(previous, "Eski", "BBB", ["cdn.example.com"]));
        var summary = ChangeDetector.Summarize(previous, "Yeni", "AAA", ["x.example.net"]);
        Assert.Contains("Başlık değişti", summary, StringComparison.Ordinal);
        Assert.Contains("Yeni script kaynağı: x.example.net", summary, StringComparison.Ordinal);
        Assert.Contains("Kaldırılan script kaynağı: cdn.example.com", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Changing_the_host_voids_verification_and_baseline()
    {
        var site = new SecuritySite(Guid.NewGuid(), "Site", "https://a.example.com/");
        var token = site.VerificationToken;
        site.MarkVerified(VerificationMethod.File, DateTimeOffset.UtcNow);
        site.ApproveScriptHosts(["cdn.example.com"]);

        site.UpdateTarget("Site", "https://a.example.com/yeni-yol"); // same host: nothing changes
        Assert.True(site.IsVerified);

        site.UpdateTarget("Site", "https://b.example.com/");
        Assert.False(site.IsVerified);
        Assert.NotEqual(token, site.VerificationToken);
        Assert.False(site.HasBaseline);
    }

    [Fact]
    public void Losing_the_proof_stops_scanning()
    {
        var now = DateTimeOffset.UtcNow;
        var site = new SecuritySite(Guid.NewGuid(), "Site", "https://a.example.com/");
        site.MarkVerified(VerificationMethod.DnsTxt, now);
        Assert.True(site.IsScanDue(now));

        site.MarkVerificationFailed("kayıt yok", now);
        Assert.False(site.IsScanDue(now));
        Assert.False(site.IsScanDue(now.AddDays(30)));
    }
}

public sealed class DnsMessageTests
{
    [Fact]
    public void Query_encodes_labels_type_and_recursion()
    {
        var query = DnsMessage.BuildQuery(0x1234, "_agencyhub-verification.example.com", DnsRecordResolver.TypeTxt);

        Assert.Equal(0x1234, BinaryPrimitives.ReadUInt16BigEndian(query));
        Assert.Equal(0x0100, BinaryPrimitives.ReadUInt16BigEndian(query.AsSpan(2)));
        Assert.Equal("_agencyhub-verification".Length, query[12]); // first label length
        Assert.Equal(16, BinaryPrimitives.ReadUInt16BigEndian(query.AsSpan(query.Length - 4)));
    }

    [Fact]
    public void Txt_answers_with_name_compression_and_split_strings_are_parsed()
    {
        var response = Response(0x0042, rcode: 0, "example.com", DnsRecordResolver.TypeTxt,
            Txt("agencyhub-verification=", "abc123"), Txt("v=spf1 -all"));

        var (status, answers, _) = DnsMessage.Parse(response, 0x0042, DnsRecordResolver.TypeTxt);

        Assert.Equal(DnsQueryStatus.Ok, status);
        Assert.Equal(["agencyhub-verification=abc123", "v=spf1 -all"], answers.Select(a => DnsMessage.ReadTxt(a.Message, a.Offset, a.Length)));
    }

    [Fact]
    public void Nxdomain_and_wrong_ids_are_distinguished()
    {
        var nx = Response(7, rcode: 3, "nope.example", DnsRecordResolver.TypeTxt);

        Assert.Equal(DnsQueryStatus.NotFound, DnsMessage.Parse(nx, 7, DnsRecordResolver.TypeTxt).Status);
        Assert.Equal(DnsQueryStatus.Failed, DnsMessage.Parse(nx, 8, DnsRecordResolver.TypeTxt).Status);
    }

    [Fact]
    public void Compression_loops_are_rejected()
    {
        var message = new byte[] { 0xC0, 0x00 };
        var offset = 0;

        Assert.Throws<FormatException>(() => DnsMessage.ReadName(message, ref offset));
    }

    [Theory]
    [InlineData("example.com", true)]
    [InlineData("_agencyhub-verification.www.example.com", true)]
    [InlineData("bad name.com", false)]
    [InlineData("", false)]
    public void Only_hostname_shaped_names_are_queried(string name, bool valid)
    {
        Assert.Equal(valid, DnsMessage.IsValidName(name));
    }

    private static byte[] Txt(params string[] parts)
    {
        var bytes = new List<byte>();
        foreach (var part in parts)
        {
            bytes.Add((byte)part.Length);
            bytes.AddRange(Encoding.ASCII.GetBytes(part));
        }

        return [.. bytes];
    }

    /// <summary>Builds a response whose answers use a compression pointer to the question name (offset 12).</summary>
    private static byte[] Response(ushort id, int rcode, string name, ushort type, params byte[][] rdatas)
    {
        var question = DnsMessage.BuildQuery(id, name, type);
        var message = new List<byte>(question);
        message[2] = 0x81;
        message[3] = (byte)(0x80 | rcode);
        message[6] = 0;
        message[7] = (byte)rdatas.Length;
        foreach (var rdata in rdatas)
        {
            message.AddRange([0xC0, 12]);                    // name: pointer to the question
            message.AddRange([(byte)(type >> 8), (byte)type]);
            message.AddRange([0, 1, 0, 0, 0, 60]);           // class IN, TTL 60
            message.AddRange([(byte)(rdata.Length >> 8), (byte)rdata.Length]);
            message.AddRange(rdata);
        }

        return [.. message];
    }
}
