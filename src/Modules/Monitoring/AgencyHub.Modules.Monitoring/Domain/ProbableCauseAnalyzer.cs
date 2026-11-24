namespace AgencyHub.Modules.Monitoring.Domain;

internal sealed record ProbableCause(string Cause, string Recommendation);

/// <summary>
/// Rule-based "why is the site down?" analysis (V1). Turns the technical failure into a likely cause
/// and a concrete next step. V5 adds AI on top of these rules; the rules stay as the explainable baseline.
/// </summary>
internal static class ProbableCauseAnalyzer
{
    public static ProbableCause Analyze(CheckFailure failure, int? httpStatus) => failure switch
    {
        CheckFailure.DnsFailure => new(
            "Alan adı çözümlenemiyor (DNS).",
            "Domain süresinin dolup dolmadığını, nameserver ayarlarını ve A/AAAA kayıtlarını kontrol edin."),
        CheckFailure.BlockedAddress => new(
            "Alan adı iç ağ veya ayrılmış bir IP adresine çözümleniyor; güvenlik nedeniyle bağlantı kurulmadı.",
            "DNS kayıtlarının doğru genel IP adresini gösterdiğini doğrulayın."),
        CheckFailure.ConnectionRefused => new(
            "Sunucu bağlantıyı reddetti; web sunucusu (IIS/Nginx/Apache) çalışmıyor veya port kapalı.",
            "Web sunucusu servisini ve 80/443 portlarının açık olduğunu kontrol edin; gerekirse servisi yeniden başlatın."),
        CheckFailure.Unreachable => new(
            "Sunucuya ağ üzerinden ulaşılamıyor.",
            "Sunucunun açık olduğunu, ağ bağlantısını ve güvenlik duvarı kurallarını kontrol edin."),
        CheckFailure.Timeout => new(
            "Sunucu zamanında yanıt vermedi.",
            "Sunucu kaynaklarını (CPU/RAM), uygulama havuzunu ve veritabanı bağlantılarını kontrol edin; aşırı yük veya kilitlenme olabilir."),
        CheckFailure.TlsError => new(
            "SSL/TLS bağlantısı kurulamadı; sertifika süresi dolmuş, alan adıyla uyuşmuyor veya zincir eksik olabilir.",
            "Sertifikanın geçerlilik tarihini, alan adını ve ara sertifika zincirini kontrol edip yenileyin."),
        CheckFailure.TooManyRedirects => new(
            "Sayfa sonsuz veya çok uzun bir yönlendirme döngüsüne giriyor.",
            "HTTP→HTTPS ve www yönlendirme kurallarını inceleyin; çakışan kurallar döngü oluşturuyor olabilir."),
        CheckFailure.RedirectBlocked => new(
            "Site, izin verilmeyen bir adrese (iç ağ, özel port veya farklı protokol) yönlendiriyor.",
            "Yönlendirme hedefinin herkese açık bir http(s) adresi olduğunu doğrulayın."),
        CheckFailure.ProtocolError => new(
            "Sunucu geçersiz bir HTTP yanıtı döndürdü.",
            "Sunucu ve ters vekil (reverse proxy) yapılandırmasını kontrol edin."),
        CheckFailure.HttpError => AnalyzeStatus(httpStatus),
        _ => new("Bilinmeyen hata.", "Sunucu loglarını inceleyin."),
    };

    private static ProbableCause AnalyzeStatus(int? status) => status switch
    {
        401 or 403 => new(
            $"Erişim engelleniyor (HTTP {status}); güvenlik duvarı (WAF) veya erişim kısıtlaması izleme isteklerini engelliyor olabilir.",
            "Sitenin herkese açık olduğundan emin olun; izleme sunucusunun IP adresini WAF/güvenlik duvarında beyaz listeye ekleyin."),
        404 => new(
            "Ana sayfa bulunamıyor (HTTP 404).",
            "Yayınlanan dosyaları, site kök dizinini ve yönlendirme/rewrite kurallarını kontrol edin."),
        429 => new(
            "Sunucu çok fazla istek aldığını bildiriyor (HTTP 429).",
            "Hız sınırı kurallarını gözden geçirin; izleme sunucusunu muaf tutmayı değerlendirin."),
        500 => new(
            "Uygulama hatası (HTTP 500).",
            "Uygulama loglarını inceleyin; son yapılan dağıtım veya yapılandırma değişikliğini kontrol edin."),
        502 or 504 => new(
            $"Ağ geçidi arka uçtan yanıt alamıyor (HTTP {status}).",
            "Ters vekilin arkasındaki uygulamanın çalıştığını ve zaman aşımı ayarlarını kontrol edin."),
        503 => new(
            "Servis kullanılamıyor (HTTP 503); bakım modu, aşırı yük veya durmuş uygulama havuzu olabilir.",
            "IIS uygulama havuzunun çalıştığını ve sunucu kaynaklarını kontrol edin."),
        >= 500 => new($"Sunucu hatası (HTTP {status}).", "Sunucu ve uygulama loglarını inceleyin."),
        >= 400 => new($"İstemci hatası döndü (HTTP {status}).", "Ana sayfa adresinin ve erişim kurallarının doğru olduğunu kontrol edin."),
        _ => new("Beklenmeyen HTTP yanıtı.", "Sunucu loglarını inceleyin."),
    };
}
