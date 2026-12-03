# DECISION_LOG

Her kayıt: bağlam, karar, alternatifler, sonuçlar. Durum: **Kabul** / **Önerildi** (onay bekliyor) / **Bekliyor** (karar verilmedi).

---

## ADR-001 – Modular Monolith + Clean Architecture · Kabul · 2026-11-11
**Bağlam:** 17 modül var, ekip küçük ve hedef ortam tek Windows Server + IIS.
**Karar:** Tek deploy edilen modüler monolit. Her modül kendi `Domain / Application / Infrastructure / Endpoints` katmanlarına ve kendi DbContext + SQL şemasına sahip olacak. Modüller arası iletişim yalnızca public contract'lar ve in-process event'ler üzerinden yapılacak.
**Alternatif:** Mikroservisler. Operasyon maliyeti ve dağıtık transaction karmaşıklığı bu aşamada gerekçesiz.
**Sonuç:** Modül sınırları mimari testlerle zorlanacak. İleride yoğun bir modül (ör. crawler) ayrı servise çıkarılabilir.

## ADR-002 – Tenant = Agency; paylaşımlı veritabanı, satır bazlı izolasyon · Kabul · 2026-11-11
**Karar:**
- Tenant anahtarı `AgencyId`. Tenant'a ait her entity `ITenantOwned` uygular.
- Tenant **yalnızca** doğrulanmış token claim'inden (`agency_id`) çözülür. Header, route, query ve body asla tenant kaynağı değildir.
- Okuma: `TenantAwareDbContext` isimli global query filter uygular. Tenant yoksa hiçbir satır dönmez (fail-closed).
- Yazma: `TenantSaveChangesInterceptor` AgencyId'yi atar ve doğrular.
- Bir scope'ta tenant bir kez set edilir, değiştirilemez.

**Alternatifler:** Tenant başına veritabanı (izolasyonu güçlü ama 10.000 site / çok ajans ölçeğinde migration ve operasyon maliyeti yüksek) veya tenant başına şema.
**Açık öneri:** Derinlemesine savunma için SQL Server Row-Level Security (`SESSION_CONTEXT`) eklenmesi. İlk modül tamamlandıktan sonra ayrıca değerlendirilecek.

## ADR-003 – Arka plan işleri IIS dışında, Windows Service'te · Kabul · 2026-11-11
**Bağlam:** IIS app pool recycle ve idle timeout, uzun süren işleri öldürür.
**Karar:** `AgencyHub.Worker` ayrı bir Windows Service olacak (Hangfire server, uptime scheduler, crawler'lar). API yalnızca kuyruğa iş ekler.
**Sonuç:** İki deploy birimi oluşur (IIS site + Windows Service). Tenant bağlamı job argümanlarıyla taşınacak ve her job kendi scope'unda `SetTenant` çağıracak.

## ADR-004 – API stili: Minimal API endpoint grupları · Önerildi
**Gerekçe:** Modül başına `MapGroup` ile kapsülleme, daha az boilerplate, .NET 10'da yerleşik OpenAPI desteği.
**Alternatif:** Controller'lar. Ekibin alışkanlığı farklıysa tercih edilebilir; performans farkı belirleyici değil.

## ADR-005 – Test altyapısı · Kabul · 2026-11-11
- xUnit v3 + Microsoft.Testing.Platform (`global.json` → `test.runner`). .NET 10 SDK, xUnit v3 için VSTest modunu desteklemiyor.
- BuildingBlocks testleri: SQLite in-memory (hızlı, ilişkisel).
- Modül integration testleri: gerçek SQL Server (yerelde SQLEXPRESS, test başına izole veritabanı). S1-07'de kurulacak.
- Assertion kütüphanesi: yerleşik `Assert` (FluentAssertions v8 ticari lisanslı).

## ADR-006 – Birincil anahtarlar: SQL Server-sıralı GUID · Kabul · 2026-11-11
**Karar:** `Entity.Id` (Guid) uygulama kodunda üretilmez. EF Core SQL Server sağlayıcısı `Add()` sırasında sıralı GUID atar.
**Gerekçe:** `Guid.CreateVersion7()` .NET'te zaman sıralıdır ama SQL Server'ın `uniqueidentifier` sıralamasında değildir. Clustered index fragmentasyonuna yol açar.

## ADR-007 – Kod kalitesi kuralları · Kabul · 2026-11-11
Merkezi paket yönetimi, `TreatWarningsAsErrors`, `AnalysisLevel=latest-recommended`, nullable açık. Paketler .NET 10 hattında tutulur (10.0.x). EF Core 11 / .NET 11 paketleri kullanılmaz.

## ADR-008 – Proje adı `AgencyHub` · Kabul (geçici) · 2026-11-11
Ürün adı belirlenmediği için çalışma adı olarak seçildi. Namespace değişikliği maliyetli olduğundan, kalıcı ad ilk modüller yazılmadan önce netleşmeli.

## ADR-009 – Hafif, özel Identity (ASP.NET Core Identity yerine) · Kabul · 2026-11-11
**Karar:** Kullanıcı, üyelik ve refresh token tabloları modülün kendi DbContext'inde tutulur. Parola hash'i için ASP.NET Core'un `PasswordHasher<T>` (PBKDF2) bileşeni kullanılır; `UserManager` ve `IdentityDbContext` kullanılmaz.
**Gerekçe:** `IdentityDbContext`, `TenantAwareDbContext`'ten türeyemez (mimari kural). Ayrıca cookie tabanlı varsayılanlar ve fazla tablo getirir. İhtiyaç duyulan parçalar (lockout, rotasyon, üyelik) az ve testli.
**Bedel:** MFA (TOTP) Sprint 2'de elle eklenecek (`Microsoft.AspNetCore.Identity` içindeki TOTP yardımcıları kullanılabilir).

## ADR-010 – Modül proje yapısı: Modül + Contracts · Kabul · 2026-11-11
Her modül iki projeden oluşur: `AgencyHub.Modules.X` (tüm tipler `internal`; klasörler Domain/Application/Infrastructure/Endpoints) ve `AgencyHub.Modules.X.Contracts` (diğer modüllerin görebildiği arayüzler ve DTO'lar). Diğer modüller yalnızca Contracts'a referans verebilir; bu kural mimari testlerle zorlanır. 17 modül × 4 katman projesi yerine 34 proje.

## ADR-011 – Refresh token HttpOnly cookie'de · Kabul · 2026-11-11
**Karar:** Access token yanıt gövdesinde döner (SPA bellekte tutar). Refresh token yalnızca `HttpOnly; Secure; SameSite=Strict; Path=/api/v1/auth` cookie'sinde taşınır.
**Gerekçe:** XSS ile refresh token çalınamaz. SameSite=Strict ve dar path, CSRF yüzeyini auth endpoint'leriyle sınırlar.
**Koşul:** Angular ve API aynı site (registrable domain) altında olmalı (ör. `app.ornek.com` + `api.ornek.com`). CORS'ta credentials açık ve origin'ler açıkça listelenmeli (P-5 ile ilişkili).

## ADR-012 – JWT imzası: HS256 (şimdilik) · Kabul · 2026-11-11
Token'ı tek bir uygulama hem üretip hem doğruladığı için simetrik anahtar yeterli. Anahtar ≥32 byte olmalı ve Production'da ortam değişkeninden okunur. Worker veya üçüncü taraflar token doğrulayacaksa RS256/ES256'ya ve anahtar rotasyonuna (`kid`) geçilecek.

## ADR-013 – Modüller arası yazma: telafi adımı (dağıtık transaction yok) · Kabul · 2026-11-11
**Bağlam:** Ajans kaydı iki modüle yazıyor (Agency + Identity), her biri ayrı DbContext'te. `TransactionScope`, EF'in retry stratejisiyle çakışıyor; MSDTC ise istenmiyor.
**Karar:** Önce ajans satırı yazılır, ardından `IIdentityProvisioning` çağrılır. Başarısız olursa ajans satırı silinir (telafi adımı, `CancellationToken.None` ile).
**Bedel:** İki adım arasında süreç çökerse sahipsiz ajans kalabilir. Temizlik job'ı (Sprint 2) ve sonrasında outbox değerlendirilecek.

## ADR-014 – Modüller arası referanslar: FK yok, sözleşme ile doğrulama · Kabul · 2026-11-11
`Project.ClientId` ve `Website.ProjectId` farklı şemalara işaret eder ve veritabanı FK'si yoktur. Varlık kontrolü `IClientDirectory` / `IProjectDirectory` üzerinden yapılır. Bu sorgular tenant filtresinden geçtiği için başka ajansın kaydı "yok" sayılır ve 422 döner. Alt kaydı olan üst kayıt silinemez (409). Bilinen yarış durumu: teknik borç 10.

## ADR-015 – Rol matrisi · Kabul · 2026-11-11
| Rol | Okuma | Oluşturma/Güncelleme | Silme | Ajans ayarları |
|---|---|---|---|---|
| Viewer | ✅ | ❌ | ❌ | ❌ |
| Member | ✅ | ✅ | ❌ | ❌ |
| Admin | ✅ | ✅ | ✅ | ✅ |
| Owner | ✅ | ✅ | ✅ | ✅ |
Policy'ler: `AgencyMember`, `AgencyEditor`, `AgencyAdmin`. Owner ile Admin arasındaki fark (sahiplik devri, ajans silme) kullanıcı yönetimiyle gelecek.

## ADR-016 – Website URL politikası · Kabul · 2026-11-11
Yalnızca alan adı (IP literal yok), http/https, standart port, kimlik bilgisi yok, query yok, iç ağ alan adları yok. URL normalleştirilmiş haliyle saklanır ve ajans içinde tekil olur; farklı ajanslar aynı siteyi izleyebilir. Bu katman, herkese açık bir DNS adının iç IP'ye çözülmesini engelleyemez; o kontrol bağlantı anında `SafeHttpClient` ile yapılacak (Sprint 2).

## ADR-017 – Ajans kaydı geçici modeli (P-7 için ara çözüm) · Önerildi · 2026-11-11
Self-service kayıt endpoint'i var ancak `AgencyRegistration:Enabled` ile kontrol ediliyor: varsayılan **kapalı**, Development'ta açık. Kapalıyken endpoint 404 döner. Nihai model (herkese açık / platform admin / davet) karara bağlanınca bu kayıt güncellenecek.

## ADR-018 – Web arayüzü: Angular 22 + Angular Material, ikon fontu yok · Kabul · 2026-11-11
**Karar:** Angular 22.2 (standalone bileşenler, signals, zoneless), Angular Material 22.2 (M3 tema) ve reaktif formlar. Test aracı Vitest (CLI varsayılanı).
**Gerekçe:** Material resmi, erişilebilir ve Angular ile aynı sürüm döngüsünde. Tablo, dialog ve form bileşenleri hazır.
**Ayrıntılar:**
- Material Symbols ikon fontu kullanılmıyor (Google Fonts'a dış istek olur ve CSP gevşer). Butonlar metin olarak tasarlandı.
- Grafik kütüphanesi (Apache ECharts) izleme modülleriyle birlikte eklenecek.
**Bütçe:** Başlangıç paketi 657 kB (sıkıştırılmış 152 kB). Uyarı sınırı 700 kB'a çekildi; Angular çekirdeği ve router/HTTP/forms paketin çoğunu oluşturuyor, sayfalar tembel yükleniyor.

## ADR-019 – Tarayıcıda token saklama ve API'ye erişim · Kabul · 2026-11-11
- Access token yalnızca bellekte (signal) tutulur; `localStorage`/`sessionStorage` kullanılmaz (testli).
- Refresh token HttpOnly cookie'dedir (ADR-011). Sayfa yenilendiğinde oturum bu cookie ile geri yüklenir.
- Geliştirmede Angular dev server `/api` isteklerini API'ye proxy'ler; tarayıcı tek origin görür.
- Production'da Angular ayrı bir IIS sitesidir (P-5). API ile aynı site (registrable domain) altında olmalı ve CSP'deki `connect-src` API origin'ini içermelidir.
- Arayüzdeki rol kontrolleri yalnızca görünümü belirler; yetki ve tenant kontrolünün tek kaynağı API'dir.

## ADR-020 – Panel tasarımı: koyu tema, gerçek veri, gömülü SVG ikonlar · Kabul · 2026-11-12
- Görsel dil, ürün vizyonundaki "Security and Performance Audit" tasarımını izler: koyu lacivert yüzeyler (varsayılan), açık tema seçeneği, ikonlu ve gruplu yan menü, skor göstergeleri.
- **Panel uydurma veri göstermez.** Analiz motoru henüz yoksa ilgili kart "—" ve "Analiz bekleniyor" gösterir; modül sayfaları "Yakında" yol haritası olarak açılır.
- İkonlar şablona gömülü SVG'dir: ikon fontu veya CDN yok, `innerHTML` ve sanitizer atlatması yok; CSP sıkı kalır.
- Tema tercihi tarayıcıda (`localStorage`) tutulur; bu yalnızca kişisel bir kolaylık ve erişim hatalarına karşı korumalı.

## ADR-021 – Token yenileme için ayrı rate limit · Kabul · 2026-11-12
**Bağlam:** Refresh ve logout, login ile aynı sıkı sınırı (dakikada 5/IP) paylaşıyordu. Birkaç sekme veya aynı ofis IP'sindeki kullanıcılar 429 aldı ve arayüz bunu oturum sonu sayarak kullanıcıyı çıkardı (canlı testte bulundu).
**Karar:**
- `token-refresh` policy'si (varsayılan 30/dk/IP, `RateLimiting:TokenRefreshPermitLimitPerMinute`). Refresh token 256-bit rastgele olduğu için tahmin edilemez. Sıkı sınır, parola denemesi yapılan login ve kayıtta kalır.
- Arayüzde oturum yalnızca 401'de sona erer. 429, 5xx ve ağ hatalarında oturum korunur, arka plan yenilemesi 30 sn sonra tekrar denenir.
**Test:** `Token_refresh_has_its_own_wider_limit_so_tabs_are_not_logged_out` + web birim testleri.

## ADR-022 – İzleme zamanlayıcısı: Worker içinde BackgroundService (P-3 kararı) · Kabul · 2026-11-13
**Karar:** Uptime/SSL kontrolleri Worker'daki `MonitoringScheduler` ile çalışır (15 sn tick, en fazla 10 paralel kontrol, 200'lük parti). Hangfire, V2'deki ağır ve seyrek işlere (Lighthouse, rapor üretimi) kalır.
**Gerekçe:** Dakikalık, binlerce küçük iş için Hangfire'ın iş başına kalıcılık maliyeti gereksiz. Kontrol zamanı ve durum zaten `MonitoredSites` tablosunda.
**Bedel:** Tek Worker varsayımı (teknik borç 20); ölçeklemeden önce dağıtık kilit gerekiyor.
**Tenant:** Zamanlayıcı yalnızca kimlik ve zaman bilgisini platform seviyesinde okur (`SECURITY REVIEWED`). Her kontrol, sitenin `AgencyId`'si ile set edilmiş ayrı bir scope'ta tenant filtresi ve yazma koruması altında çalışır.

## ADR-023 – SSRF katman 2 tasarımı · Kabul · 2026-11-13
- IP doğrulaması `SocketsHttpHandler.ConnectCallback` içinde yapılır: DNS burada çözülür ve **kontrol edilen IP'ye** bağlanılır. "Önce kontrol et, sonra bağlan" arasında DNS değişse bile etkisi olmaz (rebinding).
- Yönlendirmeler otomatik izlenmez; her adımda scheme, port ve kimlik bilgisi tekrar doğrulanır, bağlantıda IP yine kontrol edilir.
- Proxy kapalı: ortam değişkenlerindeki bir proxy korumayı atlatamaz.
- Yalnızca yanıt başlıkları okunur; gövde indirilmez (bant genişliği ve zip bomb riski yok).
- Modüllerin `System.Net.Http` ve `System.Net.Sockets` kullanması mimari testle yasak.
- Testlerde yalnızca 127.0.0.1'e izin veren ayrı bir politika kullanılır; production politikası test dışında değiştirilemez.

## ADR-024 – Aksiyon Merkezi: kaynak bazlı tam senkronizasyon · Kabul · 2026-11-13
Analiz modülleri her çalıştırmada bir kaynağın (`uptime`, `ssl`, `security-headers`…) **tüm güncel bulgularını** bildirir. Bulgular `RuleKey` ile eşlenir: yeni → Açık, mevcut → güncellenir, artık olmayan → otomatik Çözüldü ("yeniden analiz"), çözüldükten sonra geri gelen → yeni aksiyon (geçmiş korunur). Bir sitede, bir kaynak ve kural için en fazla bir açık aksiyon olur. Site çöktüğünde güvenlik başlıkları değerlendirilemeyeceği için o kaynak senkronize edilmez; mevcut aksiyonlar yanlışlıkla kapanmaz.

## ADR-025 – Geliştirmede e-posta: pickup directory · Kabul · 2026-11-13
SMTP ayarı yoksa e-postalar `.eml` dosyası olarak yazılır (geliştirmede `.local/mail`, git dışı). Production'da `Email__SmtpHost`, `Email__UserName` ve `Email__Password` ortam değişkenleri kullanılır. Bildirim hatası izlemeyi durdurmaz; kesinti panelde görünmeye devam eder.

## ADR-026 – SEO tarayıcısı ve şeffaf skor · Kabul · 2026-11-13
- **Tarama:** Worker'da, `SafeHttpClient` üzerinden (SSRF katman 2), yalnızca ana sayfanın son (yönlendirme sonrası) host'unda; BFS, en fazla 50 sayfa, derinlik 3, istekler arası 300 ms, sayfa gövdesi en fazla 2 MB. robots.txt'e uyulur (`agencyhub` grubu, yoksa `*`). Sitemap yalnızca aynı host'tan okunur; XML'de DTD yasak (XXE ve entity bombası yok).
- **Ayrıştırma:** AngleSharp, betik çalıştırmadan. JavaScript ile üretilen içerik görülmez (bilinçli kapsam dışı; tarayıcı tabanlı tarama ileride Playwright ile).
- **Saklama:** Sayfaların HTML'i saklanmaz; yalnızca çıkarılan alanlar. Site başına son 2 taramanın sayfa listesi tutulur; tarama özetleri ve sorunlar kalır.
- **Skor:** `100 − Σ ağırlık × (0,5 + 0,5 × etkilenen sayfa oranı)`, 0–100 aralığına kırpılır. Ağırlıklar: Kritik 20, Yüksek 10, Orta 5, Düşük 2. Site geneli sorunlarda oran 1. SEO ve içerik için ayrı hesaplanır. Formül panelde ve dokümanda açık; "kara kutu" skor yok.
- **Genel sağlık:** mobil performans ve teknik SEO ortalamalarının ortalaması; ölçülmemiş bileşen hesaba katılmaz, hiçbiri yoksa skor gösterilmez.
- **Neden kendi tarayıcımız:** Harici SEO API'leri ücretli ve veri dışarı çıkıyor; temel teknik SEO kontrolleri için yeterli ve test edilebilir.

## ADR-027 – Performans ölçümü: PageSpeed Insights API (yerel Lighthouse yerine, şimdilik) · Kabul · 2026-11-13
- Google PageSpeed Insights v5 hem Lighthouse laboratuvar ölçümünü hem de Chrome UX Report gerçek kullanıcı verisini tek çağrıda verir; sunucuda Chrome çalıştırmaya gerek yoktur (Windows Server'da Chrome havuzu, bellek ve güvenlik yükü yok).
- İstek sabit Google host'una gider (`TrustedApiClient`, izinli host listesi, yalnızca HTTPS). Müşteri URL'si yalnızca sorgu parametresidir; siteyi Google ziyaret eder, SSRF yüzeyi oluşmaz.
- API anahtarı opsiyoneldir; varsa `X-goog-api-key` başlığında gönderilir (URL'de olmadığı için loglara düşmez). Anahtar yalnızca user-secrets / ortam değişkeni ile verilir.
- Kota: anahtarsız kullanım Google'ın paylaşılan kotasına bağlıdır ve tükenebilir (2026-11-13'te tükenmiş durumdaydı). 429'da sonuç kaydedilmez, site vadeli kalır, zamanlayıcı 60 dk bekler, panel nedeni gösterir.
- Sınırlar: kimlik doğrulama gerektiren veya yalnızca iç ağdan erişilen siteler ölçülemez; 10.000 site ölçeğinde kota yetmez → ajans bazlı anahtar veya Playwright + Lighthouse ile yerel ölçüm (teknik borç 28).

---

## ADR-028 – Kullanıcı daveti ve MFA (TOTP) · Kabul · 2026-11-13
**Karar:** Davetler tek kullanımlık, 7 gün geçerli, belirteç SHA-256 ile saklanır ve e-postadaki bağlantının fragment'ında (`#token=`) taşınır (sunucu/proxy loglarına düşmez; sayfa açılınca adres çubuğundan silinir). Davet kabulünde mevcut hesap için parola zorunlu. MFA kendi RFC 6238 TOTP uygulamamızla (HMAC-SHA1, 6 hane, 30 sn, ±1 adım), gizli anahtar Data Protection ile şifreli; son kullanılan adım saklanarak tekrar oynatma engellenir. Parola adımı MFA'lı hesapta token vermez, 5 dk geçerli şifreli bir "challenge" verir; hata sayacı bu adımda sıfırlanmaz. Ajans yöneticisi MFA sıfırlayamaz (kullanıcı başka ajanslara da üye olabilir).
**Gerekçe:** Harici paket gerektirmeyen, test vektörleriyle doğrulanabilir, OWASP ASVS V2 ile uyumlu bir akış.

## ADR-029 – Görevler ayrı modül (`Work`) · Kabul · 2026-11-13
**Karar:** Görevler `Work` modülünde; geçmiş değişmez olay kayıtlarıyla (Created, StatusChanged, Assigned …) tutulur. Proje, web sitesinden türetilir; sorumlu yalnızca ajansın aktif, düzenleme yetkili üyesi olabilir. Aksiyondan görev oluşturulunca aksiyon "üzerinde çalışılıyor" olur; aynı aksiyon için ikinci açık görev açılamaz.

## ADR-030 – Aktif güvenlik taraması yalnızca sahipliği doğrulanmış sitelerde (P-9 kararı) · Kabul · 2026-11-13
**Karar:** Doğrulama DNS TXT (`_agencyhub-verification.<host>` veya host; `agencyhub-verification=<token>`) veya `https://<host>/.well-known/agencyhub-verification.txt` ile. Başka bir alan adına yönlendiren dosya kabul edilmez. Kanıt haftada bir yeniden kontrol edilir; kaldırılmışsa aktif tarama durur. Site adresi başka bir host'a değişirse doğrulama sıfırlanır. Tarama yalnızca sabit listedeki ~20 GET isteğinden oluşur (parametre, yük, form gönderimi, deneme-yanılma yok), istekler arası 500 ms, aynı anda tek tarama. Bulgular içerik imzasıyla eşleşir (durum kodu tek başına yetmez).
**Gerekçe:** Başkasının sitesini taramak hukuken ve etik olarak sorunlu; zararsız ve yavaş tarama müşteri sitelerini etkilemez.

## ADR-031 – Kendi DNS sorgulayıcımız · Kabul · 2026-11-13
**Karar:** .NET'te TXT/MX/NS sorgusu olmadığından RFC 1035 uyumlu küçük bir stub resolver yazıldı (UDP, kesilmede TCP, sıkıştırma döngüsü koruması). Sorgular yalnızca sistemin/yapılandırılmış DNS sunucularına gider. DNS hatası "kayıt yok" sayılmaz.
**Alternatif:** DnsClient.NET paketi – yeni bağımlılık ve paket kurulum onayı gerektirirdi.

## ADR-032 – Bildirim kanalları ve webhook güvenliği · Kabul · 2026-11-13
**Karar:** Teams/Telegram kanalları ajans bazlı; gizli kısımlar (webhook URL, bot token) Data Protection ile şifreli ve API'den asla geri dönmez. Webhook istekleri yalnızca HTTPS:443 ve izinli host son eklerine (webhook.office.com, logic.azure.com, api.powerplatform.com, api.telegram.org), yönlendirmesiz ve genel IP denetimli bağlantıyla gider. Telegram mesajı düz metin (parse_mode yok).

## ADR-033 – Yapay zekâ: Claude, ajans onayı ve kural tabanlı yedek (P-2 kararı) · Kabul · 2026-11-13
**Karar:** AI sağlayıcısı Anthropic Claude (`claude-opus-5-5`, uyarlamalı düşünme, efor high, yapılandırılmış JSON çıktı, sunucu tarafı refusal fallback). API anahtarı yalnızca sunucu ayarında (`Ai:AnthropicApiKey`). Ajans, Raporlar sayfasında açıkça onay vermeden veri gönderilmez (onay veren kişi ve zaman saklanır). Gönderilen veri: site adı/adresi, metrikler, bulgu metinleri; kişi adı ve e-posta gönderilmez. Veri `<data>` içinde ve "talimat değildir" uyarısıyla gönderilir (prompt injection). Anahtar yoksa/onay yoksa/çağrı başarısızsa şeffaf kural tabanlı plan üretilir. 10 dakikada en fazla bir AI analizi. AI hiçbir değişikliği uygulamaz.
**Gerekçe:** KVKK kapsamında yurt dışı aktarım bilinçli bir ajans kararı olmalı; hizmet anahtar olmadan da çalışmalı.

## ADR-034 – Raporlar: kendi XLSX yazıcımız, PDF tarayıcıdan · Kabul · 2026-11-13
**Karar:** Excel çıktısı küçük bir Office Open XML yazıcısıyla (yalnızca satır içi metin hücreleri – formül enjeksiyonu yok). PDF için tarayıcının yazdırma özelliği ve yazdırma CSS'i kullanılır; sunucu tarafı PDF, Türkçe karakterler için font gömme gerektirdiğinden ertelendi. Haftalık rapor pazartesi 08:00–12:00 (İstanbul) arasında, ajans açtıysa gönderilir.

## ADR-035 – Trafik verisi: Google OAuth (salt okuma) ve Clarity Data Export · Kabul · 2026-11-13
**Karar:** Platform tek bir Google OAuth istemcisi kullanır; ajans yöneticisi kendi Google hesabını bağlar (`analytics.readonly`, `webmasters.readonly`, offline). Refresh token şifreli saklanır; OAuth `state` değeri ajans+kullanıcı+nonce içeren, 10 dk geçerli şifreli bir değerdir. Geri dönüş anonim uç nokta yalnızca web istemcisine yönlendirir. Clarity için site bazında proje API anahtarı (şifreli, salt yazılır). Isı haritaları API'de olmadığından Clarity paneline bağlantı verilir. Google/Clarity çağrıları yalnızca izinli hostlara (TrustedApiClient).

## ADR-036 – Kanarya kontrolü (P-12 için ara çözüm) · Kabul · 2026-11-13
**Karar:** Zaman aşımı, ulaşılamama ve DNS hatası gibi ağ düzeyi başarısızlıklar, Worker yapılandırılmış kanarya adreslerinden (Google 204, Cloudflare trace) en az birine ulaşabiliyorsa sayılır; ulaşamıyorsa kontrol kaydedilmez ve uyarı loglanır. Sonuç 30 sn önbelleğe alınır. İkinci izleme konumu hâlâ önerilir.

## ADR-037 – CRM ayrı modül (`Crm`), müşteri kaydı Client modülünde kalır · Kabul · 2026-11-18
**Karar:** Aday, fırsat, aktivite ve ilgili kişi yeni `Crm` modülünde (şema `crm`). Müşteri ana kaydı `Client` modülünde kalır; CRM, müşteriyi `IClientDirectory`/`IClientProvisioning` sözleşmeleriyle okur/oluşturur. Müşteri silinmeden önce `IClientReferenceCheck` uygulamaları (Project eski kontrolüyle birlikte CRM) sorulur; CRM geçmişi olan müşteri silinmez, arşivlenir. Aday dönüştürme tek transaction değildir (ADR-013): önce müşteri oluşturulur, sonra CRM kayıtları yazılır; ikinci adım başarısız olursa boş bir müşteri kalabilir (kullanıcıya görünür, zararsız).
**Para:** Tutarlar decimal(14,2) + ISO 4217 para birimi; toplamlar asla para birimleri arasında toplanmaz (kur dönüşümü F3'te muhasebe kararıyla gelecek).
**Huni:** Aşamalar sabit (İlk görüşme → İhtiyaç analizi → Teklif → Pazarlık → Kazanıldı/Kaybedildi), olasılık aşama varsayılanından gelir ve açık fırsatta elle değiştirilebilir; ağırlıklı tahmin = tutar × olasılık. Aşama değişiklikleri aktivite olarak kaydedilir (satış geçmişi). Kaybedilen için neden zorunlu.
**Gerekçe:** F2–F5 (teklif, fatura, cari, e-Fatura) aynı müşteri kaydına bağlanacak; CRM'i ayrı tutmak Client modülünü sade bırakır ve bağımlılık yönünü (Crm → Client.Contracts) tek yönlü yapar.
**Alternatif:** CRM'i Client modülüne gömmek – daha az proje ama müşteri modülü büyür ve muhasebe modülleri için net sınır kalmaz.

## ADR-038 – Teklifler: `Sales` modülü, KDV hariç fiyat, içeriden onay, revizyonlar · Kabul · 2026-11-18
**Karar (kullanıcı tercihleri):** Katalog ve teklifler yeni `Sales` modülünde (şema `sales`). Fiyatlar KDV hariç; satır bazında KDV (%0/1/10/20), satır iskontosu sonra genel iskonto; KDV her satırda iskontolu tutar üzerinden hesaplanır (faturadaki KDV dökümüyle uyumlu). Yuvarlama 2 hane, yarım yukarı. Teklif tek para birimidir, kur dönüşümü yok. Numara `<önek>-<yıl>-<0001>` (ajans + yıl sayaç tablosu, rowversion + yeniden deneme); teklifte boşluk kabul edilir (fatura numaralarında edilmeyecek). Gönderilmiş teklif değişmez; değişiklik için aynı numarada revizyon (`-R1`) açılır. Müşteri onayı **içeriden işaretlenir** (anonim onay sayfası yok → yeni anonim uç nokta yok). E-posta isteğe bağlı; e-posta hatası gönderim durumunu geri almaz, kullanıcıya bildirilir. Teklif bir CRM fırsatına bağlanabilir: gönderilince fırsat en az "Teklif" aşamasına geçer ve tutarı teklifin KDV hariç toplamı olur, kabulde "Kazanıldı" (yeni sözleşme `Crm.Contracts.IOpportunityDirectory`). Aylık/yıllık kalemler dönem başına fiyatlanır ve ayrı toplamda gösterilir (F4 tekrarlayan fatura için hazırlık).
**Gerekçe:** Ajans tekliflerinin çoğu KDV hariç verilir; anonim onay sayfası güvenlik yüzeyini büyütürdü ve şimdilik gerekmedi.
**Ertelenen:** müşteriye özel onay bağlantısı, sunucu tarafı PDF (tarayıcı yazdırma kullanılıyor, ADR-034), teklif e-postasına Reply-To.

## ADR-039 – Ön muhasebe: `Finance` modülü, iç fatura serisi, TCMB kuru, iptal + iade · Kabul · 2026-11-18
**Karar (kullanıcı tercihleri, P-16'nın F3 kısmı):**
- **Modül:** Fatura, cari, kasa/banka, tahsilat/ödeme, gider ve tedarikçi yeni `Finance` modülünde (şema `finance`). Tekliften fatura için yeni sözleşme `Sales.Contracts.IQuoteDirectory`.
- **Numaralama:** İç seri `FTR-YYYY-000001` (iade `IAD-…`, tahsilat makbuzu `TAH-…`; ön ekler ayarlardan). Taslağın numarası yoktur; numara **kesme anında, belgeyle aynı SaveChanges içinde** alınır (sayaç rowversion + çakışmada tüm işlem yeniden), böylece seride boşluk oluşmaz. Resmi GİB numarası F5'te entegratör tarafından ayrıca verilecek.
- **Değişmezlik:** Kesilen fatura ve tahsilat silinmez, yalnızca iptal edilir (numara korunur, bakiyeden düşülür). Tahsilatı veya iadesi olan fatura iptal edilemez; önce onlar iptal edilir. İptal yetkisi yalnızca Owner/Admin.
- **İade:** Orijinal faturaya bağlı iade faturası (kalemleri kopyalanır, düzenlenip kesilir); toplam iade, orijinal tutarı aşamaz.
- **Kur:** Worker TCMB `today.xml` bültenini saatlik çeker (platform verisi, kiracıya ait değil; yalnızca Worker yazar, `TrustedApis` izinli host). Belge tarihi D için **D'den önceki son bülten** önerilir (bülten D akşamı yayımlanır, D+1'de geçerlidir); döviz satış (varsayılan) veya alış ayarlanabilir; kullanıcı belgede değiştirebilir. Kur yoksa dövizli belge kur girilmeden kaydedilemez.
- **Para birimleri:** Bakiyeler para birimi bazında tutulur, asla birbirine toplanmaz; belge ve tahsilat TL karşılığı kendi kuruyla gösterilir. Tahsilat yalnızca aynı para birimindeki faturaya dağıtılabilir; hesap tek para birimlidir. **Kur farkı hesaplanmaz** (teknik borç).
- **Cari:** Müşteri bakiyesi = kesilen satış faturaları + iade ödemeleri − tahsilatlar − iade faturaları. Dağıtılmamış tahsilat avans olarak bakiyede görünür. Tedarikçi bakiyesi = giderler − ödemeler.
- **Yetki:** Finans verisi Editor (Owner/Admin/Member) ve üstü; Viewer göremez. Hesap/kategori/ayar yönetimi ve iptaller Admin.
**Gerekçe:** Resmi e-belge entegrasyonu (F5) gelmeden ön muhasebenin doğru ve denetlenebilir olması; boşluksuz seri ve silinmeyen belgeler VUK pratiğine uygun.
**Ertelenen:** kur farkı faturası, stopaj/tevkifat, çok satırlı gider, banka ekstresi içe aktarma, e-posta ile fatura gönderimi, F4 tekrarlayan faturalar.

## ADR-040 – e-Fatura / e-Arşiv: sağlayıcıdan bağımsız altyapı + simülatör, ajans başına entegratör hesabı · Kabul · 2026-11-19
**Karar (kullanıcı tercihleri):**
- **Entegratör henüz seçilmedi:** `IEInvoiceProvider` adaptör arayüzü (alıcı sorgulama, gönderim, durum, e-Arşiv iptali) + yerel **simülatör** (ağ yok). Gerçek entegratör seçilince yalnızca yeni bir adaptör eklenir; adaptör yalnızca sabit HTTPS hostlarına `TrustedApiClient` ile gider ve ETTN üzerinden idempotent olmalıdır.
- **Kapsam:** yalnızca giden e-Fatura ve e-Arşiv. Gelen e-faturalar, ayrı mükellef sorgulama ekranı ve resmi PDF görüntüsü kapsam dışı.
- **Tür seçimi:** Worker gönderim anında alıcının VKN/TCKN'sini entegratörde sorgular: kayıtlı e-Fatura kullanıcısıysa e-Fatura (TEMELFATURA veya TİCARİFATURA, ajans ayarı), değilse e-Arşiv (EARSIVFATURA, elektronik gönderim). VKN'siz alıcıda TCKN `11111111111`.
- **Belge:** UBL 2.1 / UBL-TR 1.2 (CustomizationID TR1.2) imzasız üretilir; mali mühür entegratördedir. Satır ve genel iskonto satır indirimi (`AllowanceCharge`) olarak yazılır; %0 KDV'de istisna kodu 351 (ajans gözden geçirmeli). İade faturası `IADE` + `BillingReference`. Dövizde `PricingExchangeRate`. Gönderilen XML arşiv kopyası olarak saklanır. **GİB şematronuyla doğrulanmadı** — gerçek entegratör testinde doğrulanmalı.
- **Numara:** GİB biçimi `<3 karakter seri><yıl><9 hane>` (ör. `EFT2026000000001`), e-Fatura ve e-Arşiv için ayrı seri. Worker belgeyi ilk hazırladığında ayrılır ve belgeyle aynı kayıtta saklanır; yeniden denemelerde değişmez. Numarayı kendisi veren bir entegratör kullanılırsa onun numarası geçerli olur. **Bilinen risk:** hiç kabul edilmeden vazgeçilen (Failed bırakılan) bir belgenin numarası seride boşluk bırakır.
- **Akış:** API yalnızca kuyruğa alır (`Queued`) ve okur; Worker (`EDocumentScheduler`, 15 sn) hazırlar → gönderir → durum sorgular (10 dk, en çok 7 gün). Geçici hatada artan beklemeyle 8 deneme, kalıcı hatada `Failed` (ayar düzeltilince yeniden gönderilebilir, aynı numara/ETTN). İsteğe bağlı: fatura kesilince otomatik kuyruğa alma.
- **İptal:** e-Arşiv iptal talebi Worker tarafından entegratörde yapılır; e-Fatura iptali GİB üzerinden (sistem içinde iade faturası önerilir). Gönderilmiş e-belgesi olan fatura, e-belge iptal edilmeden sistem içinde iptal edilemez.
- **Hesap:** her ajans kendi entegratör hesabını bağlar; şifre/API anahtarı Data Protection ile şifreli, yalnızca yazılır (API asla döndürmez), Worker aynı anahtar halkasıyla çözer. Ayarlar yalnızca Owner/Admin.
**Gerekçe:** Entegratör kararı verilmeden tüm akışı (veri modeli, UBL, numara, kuyruk, hata yönetimi, arayüz) uçtan uca test edilebilir hale getirmek; entegratör değişikliğini tek sınıfa indirmek.
**Ertelenen:** gerçek entegratör adaptörü (P-16), gelen e-faturalar, resmi PDF/HTML görüntü ve müşteriye e-posta, GİB şematron/XSD doğrulaması, e-İrsaliye/e-SMM.

## ADR-041 – Otomasyon (F4): abonelikler, ödeme hatırlatmaları, ekip özeti, CRM takip görevleri · Kabul · 2026-11-19
**Karar (kullanıcı tercihleri):**
- **Abonelik:** aylık/yıllık tekrarlayan hizmet (Finance `Subscriptions`). Kaynak: kabul edilmiş teklifin aylık/yıllık kalemleri (dönem başına bir abonelik) veya elle. Dönem başlangıcı başlangıç tarihinden sayılır (31'inde başlayan abonelik kısa aylarda ayın son günü, sonra yine 31'i). Bitiş tarihi son dönemi keser, **kıst hesap (proration) yok**. Duraklatılan abonelik devam edince kaçırılan dönemler faturalanmaz.
- **Faturalama:** dönem gelince fatura **abonelik bazında** ya taslak (varsayılan; kişi kontrol edip keser) ya da otomatik kesilir (sıradaki numara; e-belge otomatik gönderimi açıksa o da kuyruğa girer). Dönem başına tek fatura: (abonelik, dönem başı) benzersiz; fatura ile aboneliğin bir sonraki döneme geçişi aynı kayıtta. Worker kapalı kaldıysa en çok 12 dönem geriye doğru tamamlanır. Kesme mantığı API ve Worker'ın ortak `InvoiceIssuer` sınıfındadır.
- **Müşteri hatırlatmaları:** vadeden 3 gün önce, vade günü (0–6 gün), 7–29 gün ve 30+ gün gecikmede faturadaki e-posta adresine; her kademe en fazla bir kez, önceki kademeler sonradan gönderilmez (kesinti sonrası e-posta yağmuru yok). Ajans ayarıyla açılır (**varsayılan kapalı**), müşteri bazında kapatılabilir. Fatura alt notu (banka bilgisi) e-postaya eklenir; bağlantı/görsel/izleme yok.
- **Ekip özeti:** sahip ve yöneticilere günlük e-posta (vadesi geçmiş faturalar + bekleyen abonelik taslakları); varsayılan açık.
- **CRM takip görevleri** (yeni sözleşme `Crm.Contracts.ICrmFollowUpWriter`, kaynak anahtarıyla tekil): 7+ gün geciken fatura → "Tahsilat araması" (sorumlu: faturayı kesen), geçerliliğine ≤ 3 gün kalan gönderilmiş teklif → "Teklif süresi doluyor" (sorumlu: teklifi hazırlayan, fırsata bağlı), bitişine ≤ 30 gün kalan abonelik → "Abonelik yenileme".
- **Çalışma:** Worker `FinanceAutomationScheduler` 5 dakikada bir bakar; her aktif ajans için günde bir kez, Türkiye saatiyle 08:00'den sonra çalışır (`AutomationState`). Ajans listesi yeni platform sözleşmesi `Identity.Contracts.IActiveAgencyDirectory` (Agency modülü uygular). Yönetici "Şimdi çalıştır" ile aynı işi API'den tetikleyebilir. Worker artık Crm ve Sales veri servislerini de yükler (uç nokta yok).
**Gerekçe:** Her adımın idempotent olması iki çalıştırmanın (Worker + elle) veya yeniden başlatmanın çift fatura/e-posta/görev üretmemesini sağlar; müşteriye giden e-posta ajansın açık kararı olmadan başlamamalı.
**Ertelenen:** kıst hesap, abonelikte fiyat artışı (endeksleme), hatırlatma kademelerinin ayarlanabilmesi, SMS/WhatsApp, e-posta gönderim kuyruğu ve sınırı, çok Worker'lı dağıtık kilit.

## ADR-042 – Uygulama logosu: Yaka Yazılım amblemi · Kabul · 2026-11-20
**Karar (kullanıcı isteği):** Panel ve tarayıcı simgeleri yakayazilim.com.tr'deki Yaka Yazılım logosundan üretilir. Yatay logodaki daire amblem kırpılır, koyu temada iç yazı okunsun diye arkasına beyaz disk eklenir. Dosyalar repoda statik olarak durur (`web/public/favicon.ico` 16/32/48, `web/public/brand/icon-180|192|512.png`); çalışma anında dış siteden bir şey yüklenmez (CSP ve gizlilik). Ürün adı metni "AgencyHub" olarak kalır (ADR-008 hâlâ geçici).
**Gerekçe:** Sitedeki kare simgelerin içinde yazı olduğundan 32 px'te okunmaz; yalnızca amblem küçük boyutta seçilebilir.
**Açık:** E-posta/rapor şablonlarında logo kullanımı. (Ürün adı ADR-043 ile kapandı.)

## ADR-043 – Görünen ürün adı "Yaka Yazılım"; teknik ad "AgencyHub" kalır · Kabul · 2026-11-20
**Karar (kullanıcı isteği, ADR-008'i görünen ad için kapatır):** Kullanıcının gördüğü her yerde ad "Yaka Yazılım": sekme başlıkları (`web/src/app/core/brand.ts` → `pageTitle`), kenar menü, giriş/kayıt/davet sayfaları, e-posta konu öneki `[Yaka Yazılım]` ve metinleri, varsayılan gönderen adı, Teams/Slack bildirim metinleri, ajans adı yokken kullanılan yedek ad, TOTP `issuer` ve indirilen Excel dosya adları (`yaka-yazilim-…xlsx`). Backend tek kaynak `AgencyHub.SharedKernel.ProductInfo.Name`.
**Değişmeyen teknik kimlikler (bilinçli):** namespace/proje/solution adları, veritabanı adı, DataProtection uygulama adı (değişirse şifreli kanal sırları ve anahtarlar okunamaz), refresh cookie adı (oturumlar düşer), site doğrulama belirteci `agencyhub-verification` (müşterilerin DNS/dosya kayıtları geçersiz olur), izleme User-Agent'ı (müşteri güvenlik duvarı izinleri), Windows servis adı, `agencyhub.theme` localStorage anahtarı.
**Sonuç:** Önceden kurulmuş doğrulayıcı uygulamalarda hesap etiketi "AgencyHub" görünmeye devam eder; kodlar çalışır, yeni kurulumlar "Yaka Yazılım" görür.

## ADR-044 – Akış Stüdyosu (Automation modülü, 1. aşama): kodsuz iş akışları · Kabul · 2026-11-22
**Karar (kullanıcı isteği):** Ajans yöneticisi "Tetikleyici → Koşullar → Eylemler" biçiminde iş akışı tanımlar; yeni `Automation` modülü (`automation` şeması) bunları Worker'da çalıştırır.
- **Kod çalıştırma yok.** Akış tanımı tipli bir JSON belgesidir: sabit katalogdaki tetikleyiciler, alan/işleç/değer koşulları (tümü/herhangi biri) ve izinli eylem listesi. Script, formül yorumlayıcı, serbest HTTP isteği yoktur. Metinlerdeki `{{alan}}` yer tutucuları yalnızca düz metin olarak değiştirilir; e-postada HTML olarak kodlanır.
- **Tetikleyiciler:** modül olayları (site erişilemiyor / yeniden erişilebilir, yeni aday, teklif kabul edildi, görev tamamlandı), zamanlama (Türkiye saatiyle günlük / haftalık / aylık) ve elle çalıştırma. Modüller olayı `Automation.Contracts.IAutomationEventPublisher` ile bildirir (isteğe bağlı bağımlılık, `IEnumerable<>`); yayıncı olayı yalnızca o tür için yayında ve açık bir akış varsa `automation.Events` gelen kutusuna yazar ve hiçbir zaman hata fırlatmaz (iş işlemi asla otomasyon yüzünden düşmez). Olay, iş kaydı kaydedildikten **sonra** yazılır: aynı işlemde değildir (outbox yok); nadiren kaybolabilir, bu kabul edildi.
- **Eylemler:** Teams/Telegram bildirimi (`IAgencyNotifier`, yeni `Automation` bildirim türü), ajans üyelerine e-posta (alıcı yalnızca ajansın kendi üyeleri: yöneticiler, tüm üyeler veya seçili üye; serbest adres yok → spam/sızıntı aracı olamaz), görev oluşturma (yeni `Work.Contracts.IWorkItemWriter`; bu nedenle Work modülü Worker'a da eklendi), CRM takip görevi (`ICrmFollowUpWriter`, olay müşteri içeriyorsa).
- **Sürümleme:** Düzenleme taslağa yazılır; "Yayınla" taslağı doğrulayıp değişmez yeni sürüm (`WorkflowVersions`) oluşturur. Çalıştırmalar her zaman yayındaki sürümü kullanır ve sürüm numarasını kaydeder.
- **Güvenlik ve dayanıklılık:** tüm uçlar yalnızca Sahip/Yönetici; her çalıştırma tek ajansın kiracı kapsamında; akış başına saatlik çalıştırma sınırı (aşılırsa "Sınır aşıldı" kaydı); bir olay bir akışı en fazla bir kez çalıştırır (`WorkflowId + EventId` benzersiz); bir eylem hata verirse kalan eylemler atlanır, otomatik yeniden deneme yoktur (çift e-posta/görev riskine karşı); yarıda kalan çalıştırmalar 30 dk sonra "Hata" olur; 1. aşamada eylemler yeni olay üretmez (akış döngüsü oluşamaz). Kuru çalıştırma (test) hiçbir yan etki üretmez ve kaydedilmez.
- **Saklama:** işlenmiş olaylar 30 gün, çalıştırma geçmişi 90 gün.
**Gerekçe:** Teknik olmayan kullanıcı için adım listesi, sürükle-bırak tuvalden daha anlaşılır; motorun ve güvenlik sınırlarının önce oturması gerekir. Kod çalıştırmamak, kiracı izolasyonu ve SSRF açısından en güvenli seçenek.
**Ertelenen (2.–4. aşama):** onay adımı, bekleme, dallanma, gelen webhook, SSRF korumalı HTTP eylemi, özel alanlar, form oluşturucu, görsel tuval; outbox ile atomik olay yazımı; çok Worker'lı kilit. → 2. aşama ADR-045 ile yapıldı.

## ADR-045 – Akış Stüdyosu 2. aşama: bekleme, onay, Evet/Hayır dalı, webhook · Kabul · 2026-11-22
**Karar (kullanıcı isteği "2. aşamaya geç"):** Akışlar duraklayıp devam edebilir; dallanabilir; dış sistemlerle webhook üzerinden konuşabilir.
- **Program modeli:** Yayındaki tanım çalıştırmada düz bir programa derlenir (`WorkflowProgram`: adım / dal testi / atlama). Duraklayan çalıştırma yalnızca bir sonraki komutun numarasını (`Runs.NextStep`) ve devam zamanını (`ResumeAtUtc`) saklar; sürümler değişmez olduğundan aynı sürüm hep aynı programa derlenir. Çalıştırma durumu, veriler ve adım geçmişiyle birlikte veritabanında kalır; Worker yeniden başlasa da kaldığı yerden sürer. Devam eden çalıştırma koşullu `ExecuteUpdate` ile tek bir motor tarafından sahiplenilir. "Yarıda kaldı" kontrolü artık başlangıca değil son ilerlemeye (`HeartbeatAtUtc`) bakar.
- **Bekle (`flow.wait`):** 1 dakika – 90 gün. Bekleme veya onaydan sonra olayın kaydı güncel haliyle yeniden okunur (`Automation.Contracts.IAutomationDataRefresher`; ilk uygulama: faturanın kalan tutarı ve ödeme durumu). Böylece "3 gün sonra hâlâ ödenmediyse" bugünkü duruma göre karar verir. Yeni olay `invoice.issued` (Finans → `InvoiceIssuer`, yalnızca satış faturaları).
- **Koşullu dal (`flow.branch`):** Soru (koşul grubu) + "Evet" ve "Hayır" yolları; her yol en fazla 10 adım, dal içinde dal yok (tek seviye — teknik olmayan kullanıcı için okunabilirlik), akış başına toplam 30 adım.
- **Onay (`flow.approval`):** Onaycı "yöneticilerden biri" ya da seçili (izleyici olmayan) üye; 1–30 gün süre. Onay isteği `automation.Approvals` tablosunda; onaycılara e-posta gider (başarısızsa istek yine de uygulamada görünür). Yeni "Onaylarım" sayfası ve `/api/v1/approvals` uçları **tüm üyelere** açıktır ama kişi yalnızca kendisine yöneltilenleri görür; yöneticiler hepsini görür, fakat seçili üyeye yöneltileni karara bağlayamaz (403). Karar bir kez verilir (rowversion + durum kontrolü); reddedilirse veya süre dolarsa akış "Durduruldu" olur. Onaylayan kişi ve not sonraki adımlarda `{{approvedBy}}` / `{{approvalComment}}` alanlarıyla kullanılabilir. Akış duraklamışken kapatılırsa devam etmez ("Durduruldu").
- **Giden webhook (`webhook.send`):** Yalnızca HTTPS, port 443, adreste kullanıcı bilgisi yok, yerel/özel ağ adı ve IP'leri reddedilir (kayıtta statik kontrol, bağlantıda `OutboundConnector` ile DNS çözümlemesi sonrası genel IP kontrolü — DNS rebinding yok), yönlendirme izlenmez, en fazla 2 KB yanıt okunur, adres kayıtlara yazılmaz. Adres şablon değildir (olay verisiyle hedef değiştirilemez). Gövde: akış, çalıştırma, mesaj ve yalnızca **görünür** olay alanları (gizli kimlikler gönderilmez). İmza: `X-Yaka-Signature: sha256=HMAC-SHA256(imza anahtarı, "{zaman damgası}.{gövde}")`, `X-Yaka-Timestamp`, `X-Yaka-Delivery`. Bunun için `WebhookClient.PostJsonToPublicHostAsync` eklendi (bildirim webhook'larının izinli ana bilgisayar listesi değişmedi).
- **Gelen webhook (tetikleyici `Webhook`):** `POST /api/v1/hooks/automation/{id}` anonim uçtur; çağıran `X-Yaka-Token` başlığındaki akışa özel anahtarla kimlik kanıtlar (sabit süreli karşılaştırma). Kiracı yalnızca anahtar doğrulandıktan sonra o akışın ajansına ayarlanır (API anahtarı mantığı; route tek başına kiracı belirlemez). Bilinmeyen akış ve yanlış anahtar aynı 404'ü döner. Gövde en fazla 16 KB JSON nesnesi; yalnızca kullanıcının tanımladığı alanlar (en fazla 20, metin/sayı) alınır, her biri en fazla 500 karakter. IP başına dakikada 60 istek (`RateLimiting:WebhookPermitLimitPerMinute`) + mevcut akış başına saatlik sınır. `Idempotency-Key` başlığı aynı çağrının iki kez kuyruğa girmesini önler.
- **Anahtarlar:** Akış başına iki ayrı 256 bit anahtar (tetikleme ve imza), Data Protection ile şifreli saklanır (API ve Worker aynı anahtar halkası); yalnızca Sahip/Yönetici görebilir ve yenileyebilir (yenileyince eskiler hemen geçersiz).
**Gerekçe:** Duraklatmayı veritabanında tutmak, ayrı bir iş akışı motoru veya kuyruk eklemeden mevcut tek Worker mimarisine (ADR-022) uyar. Webhook'larda iki ayrı anahtar, giden istekleri alan sistemin akışı tetikleyememesini sağlar.
**Sınırlar / ertelenen:** Giden webhook geçici hatalarda yeniden denenir (2026-11-28 eklendi: `Automation:WebhookMaxAttempts`/`WebhookRetryDelaySeconds`, SSRF reddi hariç); tüm denemeler başarısızsa akış "Hata" olur. Canlıda gerçek bir dış webhook alıcısıyla denenmedi. Dal içinde dal, paralel yollar ve döngü yok. Yenileyici yalnızca fatura olayı için var.

## ADR-046 – Kodsuz özelleştirme (Akış Stüdyosu 3. aşama): özel alanlar, formlar, kayıtlı görünümler · Kabul · 2026-11-22
**Karar (kullanıcı isteği "3. aşamaya geç"):** Yeni `Customization` modülü (`custom` şeması) + `Customization.Contracts`. Toplam 21 modül.
- **Özel alanlar:** Sahip/Yönetici müşteri, proje ve görev kayıtlarına alan ekler (kısa/uzun metin, sayı, tarih, seçim listesi, onay kutusu; zorunlu; tür başına en fazla 30). Anahtar, ilk etiketten bir kez üretilir (`Sözleşme bitişi` → `sozlesmeBitisi`) ve değişmez; etiket, seçenekler ve zorunluluk değişebilir, tür değişemez. Değerler kayıt başına tek JSON satırında (`FieldValues`); kaydederken türüne göre doğrulanır (sayılar Türkçe `1.250,5` ve `1250.5` biçiminde kabul edilir), bilinmeyen anahtarlar atılır. Kaydın o ajansta var olduğu sözleşmelerle kontrol edilir (`IClientDirectory`, `IProjectDirectory`, yeni `IWorkItemDirectory`). Okuma tüm üyeler, yazma düzenleyiciler (izleyici yazamaz), tanım yöneticiler. Zorunluluk yalnızca özel alanlar kaydedilirken uygulanır (kayıt oluştururken değil).
- **Formlar:** Yönetici, en fazla 20 soruluk herkese açık form oluşturur; bağlantı 192 bit rastgele anahtar içerir (`/f/{token}`), tahmin edilemez ve yenilenebilir. Gönderim anonimdir: anahtarla form kiracılar arasında bulunur (SECURITY REVIEWED), kiracı formdan ayarlanır (ADR-045 ile aynı ilke). Korumalar: IP başına dakikada 20 istek, form başına saatte 60 başvuru, gövde ≤ 32 KB (chunked dahil), bal küpü (`hp`) alanı dolu gelirse başarılı görünüp hiçbir şey saklanmaz, yalnızca tanımlı sorular alınır ve türüne göre doğrulanır. IP adresi saklanmaz; yalnızca forma özel tuzlu SHA-256 özeti tutulur. Başvurular 365 gün sonra silinir. İsteğe bağlı olarak CRM adayı açılır (yeni `Crm.Contracts.ICrmLeadWriter`, API ile aynı doğrulama ve "lead.created" olayı); aday açılamazsa başvuru yine saklanır.
- **Gömme yok:** Uygulama `X-Frame-Options: DENY` / `frame-ancestors 'none'` ile çerçevelenmeyi yasaklıyor (clickjacking koruması). Formların başka sitelere iframe ile gömülmesi bu kuralı gevşetmeyi gerektirdiği için **yapılmadı**; site için bağlantı/düğme kodu veriliyor. İstenirse yalnızca `/f/*` için ayrı bir güvenlik kararı gerekir.
- **Kayıtlı görünümler:** Liste sayfasının filtre nesnesi (JSON, ≤ 2000 karakter) adla saklanır; kişiseldir, Sahip/Yönetici ajansla paylaşabilir; paylaşılanı yalnızca sahibi veya yönetici siler. Sayfa listesi sabit (`tasks`, `clients`, `leads`); web'de şimdilik Görevler sayfasında.
- **Akış Stüdyosu bağlantısı:** Yeni olay "Form gönderildi" (`form.submitted`, tetikleyicide `formId`); formun cevapları alan olarak gelir. Müşteri özel alanları "Teklif kabul edildi" ve "Fatura kesildi" olaylarına (`cfClient<Anahtar>`), görev özel alanları "Görev tamamlandı" olayına (`cfTask<Anahtar>`) eklenir; değerler olay anında okunup olaya yazılır. Katalog artık ajansa özeldir (`GET /automation/catalog` → `eventFields`, `forms`); doğrulama ve motor aynı `TenantCatalog`'u kullanır. Proje özel alanları akışlarda yok (projeyi taşıyan olay yok).
**Gerekçe:** Tek JSON değer satırı, EAV tablosuna göre basit ve kayıt başına tek okuma; sorgulama/filtreleme ihtiyacı doğarsa ayrı indeks tablosu eklenir. Formların CRM ve akışlarla birleşmesi "kodsuz" iş akışının en sık ihtiyacı.
**Sınırlar / ertelenen (3. aşama):** Özel alanla liste filtreleme/sıralama ve liste sütunu yok; kayıt silinince değer satırı kalır (yetim, zararsız); CAPTCHA yok (sağlayıcı kararı gerekir); form dosya yükleme yok; kayıtlı görünümler yalnızca Görevler sayfasında; 4. aşama (görsel tuval) bekliyor.

## ADR-047 – Akış Stüdyosu 4. aşama: görsel akış tuvali ve şablon galerisi · Kabul · 2026-11-23
**Karar (kullanıcı isteği "devam"):** Düzenleyicinin "Ne yapılsın?" bölümü varsayılan olarak **tuval** görünümünde açılır; "Liste" görünümü kalır (tercih tarayıcıda hatırlanır).
- **Aynı model:** Tuval yalnızca bir görünümdür; tanım (JSON), doğrulama ve motor değişmedi. Sunucu her kayıtta yeniden doğrular. Backend'de yalnızca şablonlara kategori eklendi.
- **Etkileşim:** Başlangıç → (koşullar) → adımlar → Bitiş; koşullu dal iki sütun ("Evet"/"Hayır") olarak çizilir. Adımlar tutamaçtan sürüklenerek sıralanır ya da yollar arasında taşınır; yeni adımlar paletten sürüklenir veya "+" ile hedef seçilip paletten tıklanır (klavye/dokunmatik için sürüklemesiz yol). Adıma tıklayınca ayarları yan panelde açılır (liste görünümüyle ortak `StepForm` bileşeni); ↑/↓ ve Kaldır düğmeleri de vardır. Sunucu hataları ilgili düğümde "! hata" olarak gösterilir.
- **Kurallar bırakmadan önce:** dal içine dal yok, liste başına 10, toplam 30 adım (saf fonksiyonlar `flow-ops.ts`, birim testli). Kural dışı bırakma reddedilir ve yan panelde Türkçe uyarı gösterilir.
- **CDK ayrıntıları (canlıda bulundu):** iç içe bırakma listelerinde CDK imlecin altındaki *ilk* bağlı listeyi seçtiği için bağlantılar açıkça ve **iç yollar önce** verilir; dal düğümü kendi yollarındaki adımları kapsadığından **dal düğümü sürüklenmez** (iç içe `cdkDrag` birlikte başlıyordu), yan paneldeki ↑/↓ ile taşınır; dal satırındayken (yollar ve aradaki boşluk) ana akış adım kabul etmez, imleç konumu CDK'dan önce (capture aşaması) okunur.
- **Şablon galerisi:** kategoriler (Site izleme, Satış ve CRM, Finans, Ekip ve görevler), Türkçe arama, her kartta "tetikleyici → adımlar" önizlemesi; 2 yeni şablon (site düzelince haber ver, acil görev bitince haber ver) → toplam 8.
**Gerekçe:** Teknik olmayan kullanıcı için akışın şeklini görmek dallı akışlarda listeden daha anlaşılır; ayrı bir tuval kütüphanesi (ör. serbest konumlu düğümler) yerine mevcut CDK ile yukarıdan aşağı otomatik yerleşim seçildi: yeni bağımlılık yok, düzen kendiliğinden temiz kalır.
**Sınırlar:** Serbest konumlandırma, yakınlaştırma ve mini harita yok; dal düğümü sürüklenmez; çok geniş dallı akışlarda tuval yatay kayar.

## ADR-048 – Ayarlar: parametrik ajans ve platform ayarları (Settings modülü) · Kabul · 2026-11-24
**Karar (kullanıcı isteği "ayarlar bölümü ekle, her şey parametrik olsun"; kapsam: hem ajans hem platform; bildirim/hatırlatma, finans, akış/form, görünüm):** Yeni `Settings` modülü (`settings` şeması) + `Settings.Contracts` (`SettingKeys`, `ISettingsReader`, `EffectiveSettings`). Toplam 22 modül.
- **Katalog tek kaynak:** `SettingsCatalog` her ayarın anahtarını, grubunu, Türkçe adını ve açıklamasını, türünü (Int/Choice/Color), kapsamını (Ajans/Platform), varsayılanını ve sert alt/üst sınırını tanımlar. **Bir ayar kataloğa yalnızca tüketicisi gerçekten bağlandıktan sonra eklenir**; bağlı olmayan, "sahte" ayar gösterilmez (birim test: sözleşmedeki her anahtar katalogda tam bir kez).
- **Üç katman:** ajansın kendi değeri → platform yöneticisinin varsayılanı → kod varsayılanı; değer her zaman (kod sınırı ∩ platformun daralttığı sınır) aralığına çekilir. Platform sınırı sonradan daraltırsa kayıtlı ajans değeri reddedilmez, sınıra çekilir. Ajans değeri kaydederken sınır dışıysa 400 (Türkçe mesaj, alan bazlı).
- **Tüketici sözleşmesi:** modüller `IEnumerable<ISettingsReader>` ile okur; ayar **açıkça** girilmemişse kendi yedek değerini (appsettings `IOptions`) kullanır. Böylece operatörün mevcut yapılandırması bozulmaz, modül kayıtlı değilse eski davranış sürer. Arayüzde gösterilen "varsayılan" kod varsayılanıdır; operatör appsettings'te farklı bir değer verdiyse yalnızca ayar hiç girilmemişken o uygulanır (sınırlama).
- **Bağlanan ayarlar (11):** *Bildirim ve hatırlatmalar:* günlük finans otomasyonu saati (ajans başına; Worker zamanlayıcısı ajans başına okur), gecikmiş fatura takip günü, teklif süresi uyarı günü, abonelik yenileme uyarı günü. *Akış Stüdyosu ve formlar:* akış başına saatlik çalışma sınırı, form başına saatlik başvuru sınırı, başvuru saklama süresi; platform: olay ve çalışma geçmişi saklama süreleri (saatlik temizlik, tüm ajanslar). *Görünüm:* ana renk (`--ah-primary`, `--mat-sys-primary`, otomatik okunur metin rengi) ve varsayılan tema (üyenin kendi seçimi önceliklidir; ayar yalnızca tema seçmemiş üyelere uygulanır).
- **Finans varsayılanları:** vade süresi, belge önekleri, KDV listesi, hatırlatma anahtarları zaten ajans bazında Finans/Satış modüllerinde (ADR-039, ADR-040) saklanır; çift kaynak oluşturmamak için Ayarlar sayfası bu bölümde onlara bağlantı verir (taşınmadı).
- **Platform yöneticisi:** yeni rol veya Identity migration'ı yok. `Platform:AdminEmails` (operatör yapılandırması) listesindeki e-postalara sahip kullanıcılar; kimlik, giriş yapmış kullanıcının veritabanındaki üyelik e-postasıyla karşılaştırılır (büyük/küçük harf duyarsız), token'a e-posta konmaz. Platform uçları Sahip/Yönetici gerektirir **ve** servis ayrıca yöneticiyi doğrular (aksi 403). Uygulama içinden platform yöneticisi atanamaz.
- **Uçlar:** `GET /settings/appearance` ve `/settings/me` (tüm üyeler), `GET/PUT /settings` (Sahip/Yönetici), `GET/PUT /platform/settings` (platform yöneticisi). Web: `/settings` ("Ayarlar", eski "Ajans Ayarları" menü öğesinin yerine; ajans adı sayfası "Ajans bilgileri" sekmesinde), "Platform" sekmesi yalnızca platform yöneticisine görünür.
**Bilerek yapılmayanlar:** *Saat dilimi* sonradan yapıldı (ADR-049). *Tarih-sayı biçimi / haftanın ilk günü / logo:* `tr-TR` biçimi onlarca yerde sabit; yarım bağlı bir ayar yanıltıcı olurdu, eklenmedi. Logo için dosya depolama kararı gerekir. *Ağır altyapı değerleri* (JWT süreleri, hız sınırları, e-posta sunucusu, Worker aralıkları): başlangıçta okunan `IOptions`; çalışırken değişmez ve yanlış değer sistemi kilitleyebilir, appsettings'te kalır. *Hatırlatma kademeleri (3/0/7/30 gün):* etki alanı büyük, ayrı bir iş.

## ADR-049 – Saat dilimi ayarı (`region.timeZone`) · Kabul · 2026-11-24
**Karar (kullanıcı isteği "Saat dilimi"; ADR-048'de bilerek ertelenmişti):** Ajans başına saat dilimi ayarı. Kısa, seçilmiş bir IANA listesi (Türkiye varsayılan, Londra, Berlin, Atina, Dubai, Bakü, New York, Los Angeles, UTC); listedeki her kimlik sunucuda var olmalı (birim test).
- **Ortak yardımcı:** `Settings.Contracts.AgencyTimeZone` (`Resolve`, `ToLocal`, `Today`, `LocalToUtc`, `Format`) ve `EffectiveSettings.TimeZone/TimeZoneId`. Bilinmeyen/boş kimlik ve saat dilimi verisi olmayan sunucu → Türkiye (UTC+3). Yerel saatten UTC'ye çevirme yaz saatini yönetir: var olmayan saat (ilkbahar boşluğu) boşluktan sonraki ilk geçerli dakikaya kayar, iki kez yaşanan saat (sonbahar) ilk oluşumunu alır (birim testli, Berlin/New York).
- **Bağlananlar:** Akış Stüdyosu zamanlaması (`ScheduleCalculator.Next(schedule, after, zone)`: günlük/haftalık/aylık yerel saate göre, yaz saati geçişinde yerel saat sabit kalır), `{{runDate}}`, bekleme/onay mesajlarındaki saatler, görev "kaç gün içinde" bitiş tarihi, onay e-postası son karar saati; Finans günlük otomasyonu (ajans başına "bugün", çalışma saati kapısı ve takip görevi saati 10:00 yerel); haftalık rapor (Pazartesi 08:00–12:00 ajansın yerel saatiyle); web: "bugün" tarihi (`todayInZone`), tarih/saat gösterimi (`formatInZone`), düzenleyicideki "(New York saati)" ipucu.
- **Yeniden planlama:** `Workflows.ScheduleZoneId` (yeni migration `WorkflowScheduleZone`) sonraki çalışmanın hangi dilimde planlandığını tutar. Ajans dilimi değiştirirse motor, zamanlanmış akışların sıradaki çalışmasını yeni dilimde yeniden planlar (saat aynı kalır, an kayar). Bekleyen işi olmayan ajansların da fark edilmesi için zamanlayıcı, zamanlanmış akışı olan ajanslara beş dakikada bir motor turu verir (canlıda New York'a ve geri Türkiye'ye geçişte doğrulandı; gecikme beş dakikaya kadar).
- **Bilerek değişmeyenler:** e-Fatura/UBL (`UblTrWriter`) yasal olarak Türkiye saatiyle düzenlenir; izleme bildirimleri ("TSİ" etiketli), `FinanceService`/`SalesService` içindeki "bugün" varsayımları (API tarafında varsayılan iş günü; web artık ajansın gününü gönderir) ve sayfalardaki Angular `| date` borusu (tarayıcının saat dilimi) şimdilik Türkiye/tarayıcı davranışında kaldı; hepsi ayrı iş olarak PROJECT_STATUS'ta.
**Sınırlar:** Ajansın dilimi değişince daha önce kaydedilmiş geçmiş kayıtlar (çalışma geçmişi saatleri) olduğu gibi kalır, yalnızca gösterim yeni dilimde olur. Listeye dilim eklemek için yalnızca katalog satırı gerekir; ama her Worker sunucusunda dilim verisi (ICU/Windows) bulunmalıdır.

## Bekleyen kararlar
| # | Konu | Seçenekler | Etki |
|---|---|---|---|
| P-1 | Redis | Garnet (Microsoft, Windows'ta native çalışır) · Memurai (ticari) · Redis on WSL/Linux VM | Cache, rate limit dağıtımı, SignalR backplane |
| P-2 | AI sağlayıcısı | ✅ **Karar verildi (ADR-033):** Anthropic Claude, anahtar kullanıcıda, ajans onayıyla | – |
| ~~P-3~~ | Uptime scheduler | **Karar verildi: ADR-022** | – |
| P-4 | Production SQL Server sürümü | Standard (önerilen) · Express (10 GB limiti, SQL Agent yok) | Uptime verisi büyümesi, yedekleme |
| P-5 | Angular uygulamasının barındırılması | Ayrı IIS sitesi (önerilen) · API ile aynı site | CORS, CSP, deploy |
| P-6 | Git hosting / CI | Azure DevOps · GitHub · GitLab | S1-09 |
| P-7 | Kayıt modeli | Herkese açık ajans kaydı · yalnızca platform admin'in ajans açması · davet | Ara çözüm ADR-017 (konfigürasyonla, varsayılan kapalı) |
| P-9 | Site sahipliği doğrulama yöntemi | ✅ **Karar verildi (ADR-030):** DNS TXT veya doğrulama dosyası | – |
| P-10 | Dış veri sağlayıcıları (backlink, sıralama, WordPress açıkları) | Sağlayıcı seçimi ve bütçe | V3, V6 |
| P-11 | Bildirim kanalları ve SMTP | E-posta altyapısı hazır (ADR-025); **production SMTP sunucusu/hesabı** gerekiyor; Teams → Telegram sırası | Production bildirimleri, Sprint 3 |
| P-12 | İzleme konumu | Kanarya eklendi (ADR-036) · ikinci konum hâlâ açık | Yanlış alarm riski |
| P-13 | PageSpeed Insights API anahtarı | Platform geneli tek anahtar (önerilen başlangıç) · ajans bazlı anahtar (Entegrasyonlar ekranı, şifreli saklama) · yerel Lighthouse | Gerçek performans ölçümü; ölçek (teknik borç 28) |
| P-14 | Google OAuth istemcisi | Platform geneli tek istemci (uygulandı); Google doğrulaması (verification) gerekebilir | GA4/Search Console canlı verisi |
| P-15 | Anthropic API anahtarı ve faturalama | Platform geneli tek anahtar (uygulandı) · ajans bazlı anahtar | AI Danışmanı maliyeti |
| P-16 | Ön muhasebe (F4–F5) | ✅ F3 (ADR-039) ve F5 altyapısı (ADR-040: sağlayıcıdan bağımsız, simülatör, ajans başına hesap) karara bağlandı. **Açık:** gerçek GİB özel entegratörünün seçimi + test hesabı · stok takibi · muhasebe programına doğrudan aktarım (şimdilik Excel) · online tahsilat (sanal POS) · modülün tüm ajanslara açılıp açılmayacağı | F4 otomasyon, F5 e-Fatura |
| P-8 | Bir kullanıcı birden çok ajansa üye olabilir mi? | Evet (veri modeli destekliyor, login'de `agencyId` seçimi var) · Hayır | Davet akışı |

## ADR-050 – Akış Stüdyosu: eylem sonuçları sonraki adımlarda kullanılabilir · Kabul · 2026-11-29
**Karar (kullanıcı isteği "Eylem sonucu işine geç"):** Bir eylem, kendinden sonraki adımlar için sonuç değeri yayımlayabilir (`ActionContext.SetOutput`). Motor bu değerleri çalıştırmanın veri sözlüğüne yazar; böylece `{{alan}}` şablonlarında ve dal koşullarında kullanılır, bekleme/onay duraklamasında diğer veriyle birlikte saklanır.
- **İlk çıktılar:** `createdTaskTitle` (Görev oluştur) ve `emailRecipientCount` (E-posta gönder). Ortak alan olarak kataloğa eklendi (`approvedBy` ile aynı kalıp); yeni sunucu ucu ya da veritabanı değişikliği yok. Form alan anahtarlarında ayrılmış sözcükler listesine eklendi.
- **Anlam:** Adım çalışana kadar değer boştur (bilinmeyen alan gibi boş yazılır); aynı türden birden fazla adımda **en sonuncusu** geçerlidir. Adım numarasına göre adresleme yapılmadı: dallar ve sıra değişince numaralar kayar, teknik olmayan kullanıcı için kırılgan.
**Gerekçe:** Mevcut veri sözlüğü ve şablon altyapısı yeniden kullanıldı; kod yolu eklenmedi (şablonlarda ifade/kod yok ilkesi korunur).
**Sınırlar / ertelenen:** Doğrulama, çıktı alanını önceden çalışacak bir adım olup olmadığına bakmadan kabul eder (ortak alanlar gibi). Görev kimliği ve CRM takip bilgisi henüz yayımlanmıyor.
## ADR-051 – Akış Stüdyosu: serbest düğüm konumu yalnızca görsel · Kabul · 2026-11-30
**Karar (kullanıcı isteği "Konumu ekle"):** Adım tanımına isteğe bağlı `offsetX` / `offsetY` (px, ±2000) eklendi; tuvalde düğüm otomatik yerinden bu kadar kaydırılarak çizilir. Konum **hiçbir zaman çalışma sırasını belirlemez**: sıra yine listedeki sıradır, motor ve `WorkflowProgram` alanları okumaz.
- **Neden tam serbest tuval değil:** Akış sıralı ve dallı bir listedir; düğümleri mutlak koordinata taşımak sırayı görsel olarak yanıltıcı yapar ve CDK sürükle-bırakla çatışır. Otomatik yerleşim korunur, konum bir fark (ofset) olarak üstüne biner.
- **Saklama:** Tanım zaten JSON; veritabanı şeması değişmedi. (0,0) ofset saklanmaz. Sunucu sınırı aşan konumu `definition.actions[n].offsetX/Y` hatasıyla reddeder. Sürüm farkı konum değişikliğini saymaz.
**Sınırlar:** Bağlantı çizgileri otomatik yerde kalır (taşınan düğüm çizgiden ayrılabilir); taşınan düğüm dar kapta kırpılabilir. Dal düğümünü sürükleyerek yeniden sıralama hâlâ yok.
## ADR-052 – Form güvenliği, dosyalar, logo ve ayar geçmişi · Kabul · 2026-12-01
**Karar (kullanıcı kararları: "google captcha kullanılsın", "iframe gömme kullan", dosya depolama = sunucu diski, denetim günlüğü için yeni tablo = evet):**
- **CAPTCHA = Google reCAPTCHA v2 (onay kutusu).** Doğrulama sunucuda, sabit adrese, mevcut `TrustedApiClient` ile (host izin listesi → SSRF yok). Anahtarlar platform sırrıdır (user-secrets/ortam değişkeni, repoya yazılmaz); yoksa CAPTCHA istenmez, böylece geliştirme ve mevcut kurulumlar bozulmaz. Servis erişilemezse **kapalı başarısız** (503): botlara form açılmaz. Ajans `forms.captcha` ayarıyla kapatabilir. v3 (puan) seçilmedi: yanlış pozitifleri yönetmek ve eşik ayarlamak ek iş; v2 açık ve basit.
- **iframe = yalnızca `/f/*`.** `frame-ancestors *` yalnızca form sayfasında (anonim, panel verisi yok, bağlantı anahtarı gerekli). Ajans başına izinli site listesi tercih edilirdi ama Angular statik barındırılıyor; başlık ajansa göre değişemez → bilinçli olarak genel izin + zarar sınırı: sayfa yalnızca zararsız bir başvuru formudur. Panel ve API `DENY`.
- **Dosya depolama = sunucu diski, veritabanı şeması değişmeden.** `IFileStore` (BuildingBlocks): `{root}/{agency}/{pending|forms|logo}/{guid}.bin|.json`; alan adı sabit listeden, kimlik GUID (yol atlatma yok). Dosya meta verisi yanındaki `.json`'da; cevap değeri `"{guid}|{ad}"` olarak mevcut `DataJson`'da — form başına yeni tablo gerekmedi. Alternatif (veritabanında varbinary) şişme nedeniyle reddedildi.
- **Güvenli yükleme:** tür içerikten + uzantıdan (`FileSniffer`), istemci türü yok sayılır; SVG/HTML/betik/arşiv reddedilir; 5 MB; ajansta 200 bekleyen; bekleyenler 24 saatte silinir; indirme yalnızca yönetici ve `attachment`.
- **Logo:** yalnızca PNG/JPG ≤ 512 KB (SVG yok: betik taşıyabilir); tek dosya, `logo` alanında; herkese açık adres form bağlantı anahtarıyla.
- **Ayar denetim günlüğü:** yeni `settings.SettingAudit` tablosu (append-only, tenant'lı); değişmeyen değer yazılmaz; son 100 kayıt gösterilir. Platform ayarları şimdilik günlükte yok.
**Sınırlar / ertelenen:** gerçek reCAPTCHA anahtarıyla ve IIS başlıklarıyla canlı doğrulama; virüs taraması (ADR-053 ile eklendi) (`UploadAsync` kancası); DOCX/XLSX içerik denetimi; platform ayarı denetimi; ajansa özel izinli gömme siteleri (sunucu tarafı başlık gerekir).
## ADR-053 – Antivirüs kancası, alan adı olayı, çıktı sırası denetimi, platform ayar geçmişi · Kabul · 2026-12-03
**Karar (kullanıcı: "hepsini yapalım"):**
- **Antivirüs = isteğe bağlı ClamAV (clamd, INSTREAM/TCP).** Varsayılan kapalı; `Storage:Antivirus:Host` ile açılır. Açıkken **kapalı başarısız**: tarayıcıya ulaşılamazsa dosya saklanmaz (503), virüs bulunursa 400. Adres yapılandırmadan gelir, istekten asla (SSRF yok). Bulut tarama servisi reddedildi: müşteri dosyalarını üçüncü tarafa göndermek KVKK açısından ayrı karar ister.
- **`domain.expiring` olayı:** Alan Adları modülünde RDAP bitiş tarihi zaten vardı; olay tarih başına bir kez (anahtar `domain-expiring:{profil}:{yyyyMMdd}`), eşik ajans ayarı. Bulgular ayrı ve sabit eşikli kalır (SSL ile aynı kalıp).
- **Çıktı sırası = kayıt hatası.** Bir sonuç alanı, üreten adım türünden önce kullanılırsa her zaman boş yazılır; bu bir tercih değil hata olduğundan akış kaydedilmez. Aynı türden adımlardan en az biri önce geliyorsa (bekleme/dal yolu dahil) geçerlidir; hangi örneğin çalışacağı çalışma zamanı konusudur, "en sonuncusu geçerli" kuralı (ADR-050) sürer.
- **Platform ayar geçmişi ayrı global tablo:** ajans geçmişi tenant'lıdır (başka ajansa görünmez); platform değişiklikleri hiçbir ajansın verisi değildir, bu yüzden `AgencyId`'siz ayrı tablo ve yalnızca platform yöneticisi okur.
- **Tuval:** serbest taşıma (ADR-051) ofset olarak kaldı; taşınan düğüm kesik çizgiyle yerine bağlanır. Dal düğümü ◆ tutamacıyla sürüklenir (CDK iç içe sürükleme tutamaçla ayrıştırıldı, canlı doğrulandı).
**Sınırlar / ertelenen:** gerçek ClamAV sunucusuyla canlı deneme (kurulum operatörde; testler sahte clamd ile); ajansa özel izinli gömme siteleri (statik barındırmada başlık ajansa göre değişemez); DOCX/XLSX makro denetimi; gerçek reCAPTCHA anahtarı ve IIS başlıkları.