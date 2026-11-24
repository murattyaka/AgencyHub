using System.Globalization;
using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.SharedKernel.Domain;
using AgencyHub.SharedKernel.Tenancy;

namespace AgencyHub.Modules.Domains.Domain;

internal enum RdapStatus
{
    Unknown = 0,
    Ok = 1,
    /// <summary>The registry of this TLD offers no RDAP service (e.g. some ccTLDs).</summary>
    Unsupported = 2,
    Failed = 3,
}

/// <summary>Registration, DNS delegation and e-mail authentication state of one website's registrable domain.</summary>
internal sealed class DomainProfile : Entity, ITenantOwned
{
    public const int DomainMaxLength = 253;
    public const int TextMaxLength = 1000;

    private DomainProfile()
    {
    }

    public DomainProfile(Guid websiteId, string host)
    {
        WebsiteId = websiteId;
        SetHost(host);
        NextCheckAtUtc = DateTimeOffset.MinValue;
    }

    public Guid AgencyId { get; private set; }

    public Guid WebsiteId { get; private set; }

    public string Host { get; private set; } = string.Empty;

    public string Domain { get; private set; } = string.Empty;

    public bool IsEnabled { get; private set; } = true;

    public RdapStatus RdapStatus { get; private set; }

    public DateTimeOffset? ExpiresAtUtc { get; private set; }

    public DateTimeOffset? RegisteredAtUtc { get; private set; }

    public string? Registrar { get; private set; }

    /// <summary>Space-separated, sorted. Null until the first successful lookup.</summary>
    public string? NameServers { get; private set; }

    public string? PreviousNameServers { get; private set; }

    public DateTimeOffset? NameServersChangedAtUtc { get; private set; }

    public string? SpfRecord { get; private set; }

    public string? DmarcRecord { get; private set; }

    public string? MxHosts { get; private set; }

    public DateTimeOffset? LastCheckedAtUtc { get; private set; }

    public DateTimeOffset NextCheckAtUtc { get; private set; }

    public string? LastError { get; private set; }

    public void SetHost(string host)
    {
        var lower = host.ToLowerInvariant();
        if (lower == Host)
        {
            return;
        }

        Host = lower;
        var domain = RegistrableDomain.From(lower);
        if (domain != Domain)
        {
            Domain = domain;
            NameServers = null;
            PreviousNameServers = null;
            NameServersChangedAtUtc = null;
            NextCheckAtUtc = DateTimeOffset.MinValue;
        }
    }

    public void Enable() => IsEnabled = true;

    public void Disable() => IsEnabled = false;

    public void RecordRegistration(RdapStatus status, DateTimeOffset? expires, DateTimeOffset? registered, string? registrar)
    {
        RdapStatus = status;
        if (status == RdapStatus.Ok)
        {
            ExpiresAtUtc = expires;
            RegisteredAtUtc = registered;
            Registrar = Cut(registrar, 200);
        }
    }

    /// <summary>Remembers the previous set when the delegation changes (possible domain hijack or migration).</summary>
    public void RecordNameServers(IReadOnlyCollection<string> servers, DateTimeOffset now)
    {
        var joined = Cut(string.Join(' ', servers.Order(StringComparer.Ordinal)), TextMaxLength);
        if (NameServers is not null && joined != NameServers)
        {
            PreviousNameServers = NameServers;
            NameServersChangedAtUtc = now;
        }

        NameServers = joined;
    }

    public void RecordEmail(string? spf, string? dmarc, IEnumerable<string> mxHosts)
    {
        SpfRecord = Cut(spf, TextMaxLength);
        DmarcRecord = Cut(dmarc, TextMaxLength);
        MxHosts = Cut(string.Join(' ', mxHosts), TextMaxLength);
    }

    public void Checked(DateTimeOffset now, TimeSpan interval, string? error)
    {
        LastCheckedAtUtc = now;
        NextCheckAtUtc = now.Add(interval);
        LastError = Cut(error, 500);
    }

    private static string? Cut(string? value, int max) => value is null ? null : value.Length <= max ? value : value[..max];
}

/// <summary>
/// Registrable domain ("eTLD+1") without the full Public Suffix List: the last two labels, or three when the
/// last two are a known second-level public suffix (com.tr, co.uk …). Good enough for agency sites; see tech debt.
/// </summary>
internal static class RegistrableDomain
{
    private static readonly HashSet<string> SecondLevelSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "com.tr", "net.tr", "org.tr", "gen.tr", "web.tr", "biz.tr", "info.tr", "av.tr", "dr.tr", "bel.tr", "pol.tr",
        "edu.tr", "gov.tr", "k12.tr", "tsk.tr", "name.tr", "tv.tr", "bbs.tr", "tel.tr",
        "co.uk", "org.uk", "ac.uk", "gov.uk", "com.au", "net.au", "org.au", "co.nz", "com.br", "co.jp", "com.cn",
        "com.de", "co.za", "com.mx", "com.ar", "com.sa", "com.eg", "com.cy", "co.il",
    };

    public static string From(string host)
    {
        var labels = host.Trim('.').ToLowerInvariant().Split('.');
        if (labels.Length <= 2)
        {
            return string.Join('.', labels);
        }

        var lastTwo = $"{labels[^2]}.{labels[^1]}";
        return SecondLevelSuffixes.Contains(lastTwo) ? $"{labels[^3]}.{lastTwo}" : lastTwo;
    }
}

/// <summary>Rules for domain registration/delegation (source "domain") and e-mail authentication (source "email").</summary>
internal static class DomainRules
{
    public const string DomainSource = "domain";
    public const string EmailSource = "email";
    public static readonly TimeSpan NameServerChangeWindow = TimeSpan.FromDays(7);

    public static IReadOnlyList<Finding> DomainFindings(DomainProfile p, DateTimeOffset now)
    {
        var findings = new List<Finding>();
        if (p.ExpiresAtUtc is { } expires)
        {
            var days = (int)Math.Floor((expires - now).TotalDays);
            var date = expires.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
            if (days < 0)
            {
                findings.Add(new Finding("domain.expired", FindingSeverity.Critical, "Alan adının süresi dolmuş",
                    $"{p.Domain} için kayıt bitişi {date}. Site ve e-postalar her an durabilir, alan adı başkasına geçebilir.",
                    $"Kayıt firmasından ({p.Registrar ?? "registrar"}) alan adını hemen yenileyin.", "15 dk"));
            }
            else if (days <= 7)
            {
                findings.Add(new Finding("domain.expiring", FindingSeverity.Critical, $"Alan adı {days} gün içinde bitiyor",
                    $"{p.Domain} kaydı {date} tarihinde bitiyor.", "Alan adını yenileyin ve otomatik yenilemeyi açın.", "15 dk"));
            }
            else if (days <= 30)
            {
                findings.Add(new Finding("domain.expiring", FindingSeverity.High, $"Alan adı {days} gün içinde bitiyor",
                    $"{p.Domain} kaydı {date} tarihinde bitiyor.", "Alan adını yenileyin ve otomatik yenilemeyi açın.", "15 dk"));
            }
        }

        if (p.NameServersChangedAtUtc is { } changed && now - changed < NameServerChangeWindow)
        {
            findings.Add(new Finding("domain.nameservers-changed", FindingSeverity.Medium, "Nameserver kayıtları değişti",
                $"{changed.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)}: {p.PreviousNameServers} → {p.NameServers}.",
                "Bu değişikliği siz veya barındırma firmanız yapmadıysanız alan adı hesabınızı hemen kontrol edin (ele geçirme belirtisi olabilir). Bu uyarı 7 gün sonra kendiliğinden kapanır.",
                "15 dk"));
        }

        return findings;
    }

    /// <param name="spfRecords">All TXT records of the domain starting with "v=spf1".</param>
    /// <param name="dmarcRecords">TXT records of _dmarc.domain starting with "v=DMARC1".</param>
    /// <param name="hasMx">Whether the domain receives e-mail.</param>
    /// <param name="domain">Domain shown in texts.</param>
    public static IReadOnlyList<Finding> EmailFindings(IReadOnlyList<string> spfRecords, IReadOnlyList<string> dmarcRecords, bool hasMx, string domain)
    {
        var findings = new List<Finding>();

        if (spfRecords.Count == 0)
        {
            findings.Add(new Finding("email.spf-missing", hasMx ? FindingSeverity.Medium : FindingSeverity.Low, "SPF kaydı yok",
                $"{domain} adına hangi sunucuların e-posta gönderebileceği tanımlı değil; sahte e-postalar (spoofing) daha kolay kabul görür.",
                hasMx
                    ? "E-posta sağlayıcınızın önerdiği SPF kaydını ekleyin (ör. v=spf1 include:spf.protection.outlook.com -all)."
                    : "Alan adı e-posta kullanmıyorsa \"v=spf1 -all\" TXT kaydı ekleyin.",
                "15 dk"));
        }
        else if (spfRecords.Count > 1)
        {
            findings.Add(new Finding("email.spf-invalid", FindingSeverity.High, "Birden fazla SPF kaydı",
                $"{domain} için {spfRecords.Count} SPF kaydı var; RFC 7208'e göre bu durumda SPF tamamen geçersiz sayılır.",
                "Kayıtları tek bir v=spf1 kaydında birleştirin.", "15 dk"));
        }
        else
        {
            var spf = spfRecords[0];
            var terms = spf.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (terms.Any(t => t.Equals("+all", StringComparison.OrdinalIgnoreCase) || t.Equals("all", StringComparison.OrdinalIgnoreCase)))
            {
                findings.Add(new Finding("email.spf-permissive", FindingSeverity.High, "SPF herkese izin veriyor (+all)",
                    $"SPF kaydı: \"{spf}\". Dünyadaki her sunucu {domain} adına e-posta gönderebilir.",
                    "Sonu -all (veya geçiş döneminde ~all) olacak şekilde düzeltin.", "15 dk"));
            }
            else if (!terms.Any(t => t.EndsWith("all", StringComparison.OrdinalIgnoreCase) || t.StartsWith("redirect=", StringComparison.OrdinalIgnoreCase)))
            {
                findings.Add(new Finding("email.spf-weak", FindingSeverity.Low, "SPF kaydında son kural yok",
                    $"SPF kaydı: \"{spf}\" bir \"all\" mekanizmasıyla bitmiyor.", "Kaydın sonuna -all veya ~all ekleyin.", "5 dk"));
            }
        }

        if (dmarcRecords.Count == 0)
        {
            findings.Add(new Finding("email.dmarc-missing", hasMx ? FindingSeverity.Medium : FindingSeverity.Low, "DMARC kaydı yok",
                $"_dmarc.{domain} TXT kaydı yok; alıcı sunucular sahte e-postalara ne yapacaklarını bilmez ve size rapor gelmez.",
                $"Önce izleme için \"v=DMARC1; p=none; rua=mailto:dmarc@{domain}\" ekleyin, raporlar temizse p=quarantine/reject'e geçin.",
                "30 dk"));
        }
        else if (dmarcRecords[0].Replace(" ", string.Empty, StringComparison.Ordinal).Contains("p=none", StringComparison.OrdinalIgnoreCase))
        {
            findings.Add(new Finding("email.dmarc-monitoring", FindingSeverity.Low, "DMARC yalnızca izleme modunda",
                "DMARC politikası p=none: sahte e-postalar engellenmiyor, yalnızca raporlanıyor.",
                "DMARC raporlarını inceledikten sonra p=quarantine, ardından p=reject politikasına geçin.", "30 dk"));
        }

        return findings;
    }
}
