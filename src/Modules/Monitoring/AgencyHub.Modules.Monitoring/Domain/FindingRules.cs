using AgencyHub.Modules.Actions.Contracts;

namespace AgencyHub.Modules.Monitoring.Domain;

internal static class FindingSources
{
    public const string Uptime = "uptime";
    public const string Ssl = "ssl";
    public const string SecurityHeaders = "security-headers";
}

/// <summary>
/// Rule-based findings for the Action Center (V1). Each rule has a stable key so a repeated detection updates
/// the same action and a fixed problem is resolved automatically on the next check.
/// </summary>
internal static class FindingRules
{
    public const int SlowResponseThresholdMs = 3000;

    public static IReadOnlyList<Finding> Uptime(MonitoredSite site, ProbableCause? cause)
    {
        var findings = new List<Finding>();

        if (site.State == SiteState.Down && cause is not null)
        {
            findings.Add(new Finding(
                "uptime.down",
                FindingSeverity.Critical,
                "Site erişilemiyor",
                $"{site.Url} — {cause.Cause}",
                cause.Recommendation,
                "Hemen"));
        }
        else if (site.State == SiteState.Up && site.LastResponseTimeMs is > SlowResponseThresholdMs)
        {
            findings.Add(new Finding(
                "uptime.slow",
                FindingSeverity.Medium,
                "Sunucu yavaş yanıt veriyor",
                $"Son yanıt süresi {site.LastResponseTimeMs} ms (eşik {SlowResponseThresholdMs} ms).",
                "Sunucu kaynaklarını, önbelleklemeyi ve yavaş veritabanı sorgularını inceleyin.",
                "2–4 saat"));
        }

        return findings;
    }

    public static IReadOnlyList<Finding> Ssl(MonitoredSite site, DateTimeOffset now)
    {
        var findings = new List<Finding>();

        if (!site.IsHttps)
        {
            findings.Add(new Finding(
                "ssl.no-https",
                FindingSeverity.High,
                "Site HTTPS kullanmıyor",
                $"{site.Url} şifrelenmemiş HTTP ile yayınlanıyor.",
                "Bir SSL sertifikası (ör. Let's Encrypt) kurun ve tüm trafiği HTTPS'e yönlendirin.",
                "1–2 saat"));
            return findings;
        }

        if (site.SslValid is null)
        {
            return findings; // certificate could not be read (site unreachable): uptime finding covers it
        }

        if (site.SslNotAfterUtc is { } notAfter)
        {
            var daysLeft = (int)Math.Floor((notAfter - now).TotalDays);
            if (daysLeft < 0)
            {
                findings.Add(new Finding("ssl.expired", FindingSeverity.Critical, "SSL sertifikasının süresi dolmuş",
                    $"Sertifika {notAfter:dd.MM.yyyy} tarihinde sona erdi; ziyaretçiler güvenlik uyarısı görüyor.",
                    "Sertifikayı hemen yenileyin ve otomatik yenilemeyi (ACME) etkinleştirin.", "Hemen"));
            }
            else if (daysLeft <= 7)
            {
                findings.Add(new Finding("ssl.expiring", FindingSeverity.Critical, "SSL sertifikası çok yakında sona eriyor",
                    $"Sertifikanın bitmesine {daysLeft} gün kaldı ({notAfter:dd.MM.yyyy}).",
                    "Sertifikayı yenileyin.", "30 dakika"));
            }
            else if (daysLeft <= 30)
            {
                findings.Add(new Finding("ssl.expiring", FindingSeverity.High, "SSL sertifikası yakında sona erecek",
                    $"Sertifikanın bitmesine {daysLeft} gün kaldı ({notAfter:dd.MM.yyyy}).",
                    "Yenilemeyi planlayın; mümkünse otomatik yenilemeyi etkinleştirin.", "30 dakika"));
            }
        }

        if (site.SslValid == false && site.SslNotAfterUtc is { } end && end > now)
        {
            findings.Add(new Finding("ssl.invalid", FindingSeverity.Critical, "SSL sertifikası geçersiz",
                $"Sertifika doğrulanamadı: {site.SslError ?? "bilinmeyen hata"}.",
                "Sertifikanın alan adıyla eşleştiğini ve ara sertifika zincirinin eksiksiz kurulduğunu kontrol edin.", "1 saat"));
        }

        if (site.SslProtocol is "Tls" or "Tls11" or "Ssl3" or "Ssl2")
        {
            findings.Add(new Finding("ssl.old-protocol", FindingSeverity.High, "Eski TLS sürümü kullanılıyor",
                $"Bağlantı {site.SslProtocol} ile kuruldu.",
                "Sunucuda TLS 1.0/1.1'i kapatın; TLS 1.2 ve 1.3'ü etkinleştirin.", "1 saat"));
        }

        return findings;
    }

    public static IReadOnlyList<Finding> SecurityHeaders(MonitoredSite site, IReadOnlyDictionary<string, string> headers)
    {
        var findings = new List<Finding>();
        string? Header(string name) => headers.TryGetValue(name, out var value) ? value : null;

        if (site.IsHttps && Header("Strict-Transport-Security") is null)
        {
            findings.Add(new Finding("headers.hsts", FindingSeverity.Medium, "HSTS başlığı eksik",
                "Strict-Transport-Security başlığı gönderilmiyor.",
                "Strict-Transport-Security: max-age=31536000; includeSubDomains başlığını ekleyin.", "15 dakika"));
        }

        var csp = Header("Content-Security-Policy");
        if (csp is null)
        {
            findings.Add(new Finding("headers.csp", FindingSeverity.Medium, "Content-Security-Policy eksik",
                "CSP başlığı gönderilmiyor; XSS saldırılarının etkisi sınırlanmıyor.",
                "Sitenin kullandığı kaynaklara göre bir Content-Security-Policy tanımlayın (önce Report-Only ile deneyin).", "2–4 saat"));
        }

        if (!string.Equals(Header("X-Content-Type-Options"), "nosniff", StringComparison.OrdinalIgnoreCase))
        {
            findings.Add(new Finding("headers.nosniff", FindingSeverity.Low, "X-Content-Type-Options eksik",
                "X-Content-Type-Options: nosniff gönderilmiyor.",
                "X-Content-Type-Options: nosniff başlığını ekleyin.", "15 dakika"));
        }

        var framingProtected = Header("X-Frame-Options") is not null
            || (csp?.Contains("frame-ancestors", StringComparison.OrdinalIgnoreCase) ?? false);
        if (!framingProtected)
        {
            findings.Add(new Finding("headers.framing", FindingSeverity.Medium, "Clickjacking koruması yok",
                "X-Frame-Options veya CSP frame-ancestors tanımlı değil.",
                "X-Frame-Options: SAMEORIGIN ya da CSP frame-ancestors 'self' ekleyin.", "15 dakika"));
        }

        if (Header("Referrer-Policy") is null)
        {
            findings.Add(new Finding("headers.referrer", FindingSeverity.Low, "Referrer-Policy eksik",
                "Referrer-Policy başlığı gönderilmiyor.",
                "Referrer-Policy: strict-origin-when-cross-origin başlığını ekleyin.", "15 dakika"));
        }

        var disclosure = new[] { Header("Server"), Header("X-Powered-By") }
            .Where(v => v is not null && v.Any(char.IsDigit))
            .ToArray();
        if (disclosure.Length > 0)
        {
            findings.Add(new Finding("headers.version-disclosure", FindingSeverity.Low, "Sunucu sürüm bilgisi açığa çıkıyor",
                $"Yanıt başlıkları yazılım sürümünü gösteriyor: {string.Join(", ", disclosure)}.",
                "Server ve X-Powered-By başlıklarını kaldırın veya sürüm bilgisini gizleyin.", "15 dakika"));
        }

        return findings;
    }
}
