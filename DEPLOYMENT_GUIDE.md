# DEPLOYMENT_GUIDE

> Durum: **Taslak. Henüz bir sunucuda uygulanıp doğrulanmadı.** İlk deploy'da adımlar test edilip güncellenecek.

## 1. Sunucu ön koşulları (Windows Server)
- IIS + **ASP.NET Core 10 Hosting Bundle** (runtime 10.0.x; kurulumdan sonra `iisreset`).
- .NET 10 Runtime (Worker için).
- SQL Server (Standard önerilir, P-4), Redis eşleniği (P-1).
- Sprint 5'ten itibaren Node.js LTS + Chrome (Lighthouse/Playwright).
- Geçerli TLS sertifikası.

## 2. Build
```powershell
dotnet test --solution AgencyHub.slnx
dotnet publish src/Hosts/AgencyHub.Api    -c Release -o out/api
dotnet publish src/Hosts/AgencyHub.Worker -c Release -o out/worker
```

## 3. Ortam değişkenleri / secret'lar
| Değişken | Hedef | Not |
|---|---|---|
| `ASPNETCORE_ENVIRONMENT` / `DOTNET_ENVIRONMENT` | `Production` | |
| `AGENCYHUB_LOG_DIR` | ör. `D:\Logs\AgencyHub` | App pool kimliğine **Modify** izni verilmeli |
| `ConnectionStrings__Default` | | Windows Authentication tercih edilir; parola gerekiyorsa repoya yazılmaz |
| `Jwt__SigningKey` | ≥32 byte rastgele değer | **Zorunlu.** Eksik, kısa veya `DEV-ONLY-` önekliyse uygulama açılmaz. Üretmek için: `[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(48))` |
| `Jwt__Issuer` / `Jwt__Audience` | ör. `agencyhub-api` / `agencyhub-web` | Varsayılanlar appsettings'te |
| `RateLimiting__AuthenticationPermitLimitPerMinute` | 5 | Login ve ajans kaydı için IP başına |
| `RateLimiting__TokenRefreshPermitLimitPerMinute` | 30 | Token yenileme ve çıkış için IP başına (ortak ofis IP'si varsa artırın) |
| `AgencyRegistration__Enabled` | `false` (varsayılan) | Self-service ajans kaydı; P-7 kararı verilene kadar kapalı tutulmalı |
| `AllowedHosts` | gerçek hostname | `appsettings.Production.json` içindeki placeholder değiştirilmeli |
| `Cors__AllowedOrigins__0` | Angular sitesi origin'i | |

IIS'te ortam değişkenleri `web.config` → `<environmentVariables>` veya `appcmd` ile verilir. Secret'lar repoda tutulmaz.

## 4. IIS (API)
- Application Pool: **No Managed Code**, Integrated pipeline, kimlik `ApplicationPoolIdentity` (veya ayrı servis hesabı).
- Hosting modeli: in-process (varsayılan).
- `web.config`: `<security><requestFiltering removeServerHeader="true" /></security>` ve `X-Powered-By` kaldırılır.
- Yalnızca HTTPS binding'i; HTTP binding'i yönlendirme için kalabilir (uygulama HTTPS'e yönlendirir ve HSTS gönderir).
- Klasör izinleri: uygulama klasörü yalnızca okuma, log klasörü Modify.

## 4b. Web arayüzü (ayrı IIS sitesi)
```powershell
cd web
npm ci
npx ng build            # çıktı: web/dist/agencyhub-web/browser
```
- IIS'te **URL Rewrite** modülü kurulu olmalı. Çıktıdaki `web.config`, SPA yönlendirmesini ve güvenlik başlıklarını içerir.
- `web.config` içindeki `API_ORIGIN` değerini API'nin adresiyle değiştirin (ör. `https://api.ornek.com`).
- Web ve API **aynı site** altında olmalı (ör. `app.ornek.com` + `api.ornek.com`); aksi halde `SameSite=Strict` refresh cookie gönderilmez (ADR-011).
- Production'da Angular `/api` isteklerini kendi origin'ine gönderir. API'yi aynı host altında `/api` yoluna bağlayın (IIS ARR reverse proxy), ya da API taban adresini konfigürasyonla verin (teknik borç: build zamanı ortam ayarı henüz yok).
- `index.html` önbelleğe alınmaz; hash'li dosyalar 1 yıl önbelleğe alınır.

### Geliştirme ortamında çalıştırma
```powershell
dotnet run --project src/Hosts/AgencyHub.Api --launch-profile https   # https://localhost:7014
cd web; npm start                                                       # http://localhost:4200 (/api → 7014 proxy)
```

## 5. Worker (Windows Service) – izleme motoru
Worker, sitelerin uptime/SSL kontrollerini yapar ve e-posta gönderir. **Tek örnek** çalıştırılmalıdır (ADR-022, teknik borç 20).

Ortam değişkenleri:
| Değişken | Not |
|---|---|
| `DOTNET_ENVIRONMENT` | `Production` |
| `ConnectionStrings__Default` | API ile aynı veritabanı |
| `Email__SmtpHost`, `Email__SmtpPort`, `Email__EnableSsl` | SMTP sunucusu (P-11). Boşsa e-postalar `Email__PickupDirectory` klasörüne dosya olarak yazılır. |
| `Email__UserName`, `Email__Password` | SMTP hesabı; yalnızca ortam değişkeni veya secret store |
| `Email__From` | ör. `AgencyHub <izleme@ornek.com>` |
| `Monitoring__DefaultIntervalSeconds` | Varsayılan 300 (5 dk) |
| `Monitoring__MaxConcurrentChecks` | Varsayılan 10 |
| `Seo__CrawlIntervalHours`, `Seo__MaxPagesPerCrawl`, `Seo__MaxConcurrentCrawls` | Varsayılan 168 sa, 50 sayfa, 2 paralel tarama |
| `Performance__RunIntervalHours` | Varsayılan 24 |
| `Performance__PageSpeedApiKey` | **Opsiyonel ama production için gerekli** (P-13). Google Cloud Console → "PageSpeed Insights API" etkinleştir → API anahtarı oluştur → anahtarı yalnızca bu API ile ve sunucu IP'si ile kısıtla. Yalnızca ortam değişkeni / secret store; repoya yazılmaz. Anahtar yoksa Google'ın paylaşılan kotası kullanılır ve sık sık tükenir. |
| `TrustedApis__AllowedHosts__0` | Varsayılan `www.googleapis.com`; değiştirmeyin |

Geliştirmede PageSpeed anahtarı (Worker klasöründe, değeri kendiniz girin):
```powershell
dotnet user-secrets set "Performance:PageSpeedApiKey" "<anahtar>" --project src/Hosts/AgencyHub.Worker
```
`.local/worker-bin` gibi ayrı bir klasörden çalıştırırken user-secrets yine okunur (`DOTNET_ENVIRONMENT=Development` iken); alternatif olarak oturumda `$env:Performance__PageSpeedApiKey` tanımlanabilir.

`.local/worker-bin`'den çalıştırma (bin klasörü kilitlenmesin diye kopya):
```powershell
robocopy src\Hosts\AgencyHub.Worker\bin\Debug\net10.0 .local\worker-bin /MIR
cd .local\worker-bin; $env:DOTNET_ENVIRONMENT = 'Development'; $env:Email__PickupDirectory = '..\mail'; .\AgencyHub.Worker.exe
```
`Email__PickupDirectory` gereklidir: geliştirme ayarındaki göreli yol `bin\Debug\net10.0` düzenine göredir ve bu klasörden depo dışına çıkar. E-postalar `.local\mail` altına `.eml` olarak yazılır.

Ağ:
- Worker'ın internete **80/443** çıkışı gerekir.
- Güvenlik duvarında Worker'ın iç ağa (10/8, 172.16/12, 192.168/16, 169.254/16) çıkışını kapatın. Uygulama zaten engelliyor; bu, derinlemesine savunma katmanıdır.
- İzlenen sitelerin WAF'ı Worker IP'sini engelliyorsa siteler "403 – WAF" olarak görünür; müşteriden bu IP'yi beyaz listeye almasını isteyin.
- Worker'ın `www.googleapis.com:443`'e (PageSpeed Insights) çıkışı gerekir.
- SEO tarayıcısı `AgencyHub-Monitor/1.0` user-agent'ı ile gelir ve robots.txt'te `agencyhub` adıyla engellenebilir.
- Veritabanı migration'larında `Actions`, `Monitoring`, `Seo` ve `Performance` modülleri de vardır (toplam 9 bundle).
```powershell
sc.exe create "AgencyHub Worker" binPath= "D:\Apps\AgencyHub\worker\AgencyHub.Worker.exe" start= delayed-auto
sc.exe failure "AgencyHub Worker" reset= 86400 actions= restart/60000/restart/60000/restart/300000
```
Servis hesabı: en az yetkili servis hesabı. Ortam değişkenleri servis için tanımlanır.

### Geliştirmede anahtarlar (değerleri kendiniz girin; sohbete yazmayın)
```powershell
dotnet user-secrets set "Ai:AnthropicApiKey" "<anahtar>" --project src/Hosts/AgencyHub.Api
dotnet user-secrets set "Ai:AnthropicApiKey" "<anahtar>" --project src/Hosts/AgencyHub.Worker
dotnet user-secrets set "Google:ClientId" "<istemci-kimliği>" --project src/Hosts/AgencyHub.Api
dotnet user-secrets set "Google:ClientSecret" "<istemci-sırrı>" --project src/Hosts/AgencyHub.Api
```
Formlardaki **Google reCAPTCHA v2** ("Ben robot değilim") için anahtar çiftini [Google reCAPTCHA yönetim sayfasından](https://www.google.com/recaptcha/admin) kendiniz oluşturun (tür: v2 "Ben robot değilim" onay kutusu; alan adları: paneli barındırdığınız alan adı, geliştirme için `localhost`). **Yalnızca API'ye** gerekir; sohbete yazmayın:
```powershell
dotnet user-secrets set "Captcha:SiteKey" "<site-anahtarı>" --project src/Hosts/AgencyHub.Api
dotnet user-secrets set "Captcha:SecretKey" "<gizli-anahtar>" --project src/Hosts/AgencyHub.Api
```
Production'da `Captcha__SiteKey` ve `Captcha__SecretKey` ortam değişkenleri (secret store; repoya yazılmaz). Anahtarlar yoksa formlarda CAPTCHA **istenmez**; ajanslar Ayarlar'dan `Formlarda CAPTCHA` ile kapatabilir. API sunucusu `https://www.google.com/recaptcha/api/siteverify` adresine HTTPS ile çıkabilmeli (güvenlik duvarı); host `TrustedApis:AllowedHosts` varsayılanındadır (API `appsettings.json`'da bu bölümü ezdiyseniz `www.google.com` ekleyin).

**Dosya depolama (ADR-052):** form ekleri ve logolar sunucu diskinde tutulur. Production'da `Storage__RootPath` ortam değişkenini **web kökü dışında**, yalnızca API servis hesabının yazabildiği bir klasöre verin (ör. `D:\AgencyHubFiles`); boşsa `App_Data\files` uygulama klasörünün yanında kullanılır (yalnızca geliştirme için uygun; yayında klasör silinirse dosyalar gider). **Yedekleme veritabanıyla birlikte** alınmalı. Yeni migration `AddSettingAudit` (`settings` şeması, yeni tablo; veri değiştirmez) migration bundle'ına dahildir.

**Antivirüs (ADR-053, isteğe bağlı):** ClamAV (`clamd`) kurup `Storage__Antivirus__Host` (ve gerekirse `Storage__Antivirus__Port`=3310, `Storage__Antivirus__TimeoutSeconds`=30) verin; adres yalnızca ortam/yapılandırmadan okunur. Açıkken tarayıcıya ulaşılamazsa form ekleri **reddedilir** (503); kapalıyken dosyalar taranmadan saklanır. clamd `StreamMaxLength` değeri en az 5 MB olmalı. **Geliştirmede Worker'ı yeni terminalde başlatırken** `DOTNET_ENVIRONMENT=Development` ve `Email__PickupDirectory=..\mail` değişkenleri verilmeli (yukarıdaki komut); aksi halde bağlantı dizesi bulunamaz ve e-postalar yazılamaz. Yeni migration `AddPlatformSettingAudit` (global tablo, veri değiştirmez) bundle'a dahildir.

**iframe gömme (ADR-052):** `web/public/web.config` yalnızca `/f/*` yolu için `frame-ancestors *` verir; IIS'te **URL Rewrite sonrası bu `location` bloğunun uygulandığını ve panel sayfalarında `X-Frame-Options: DENY` ile `frame-ancestors 'none'` başlıklarının sürdüğünü** yayından sonra tarayıcı geliştirici araçlarıyla doğrulayın. CSP'deki `API_ORIGIN` yer tutucusu iki blokta da değiştirilmelidir. nginx/başka barındırmada eşdeğer: `/f/` konumunda `X-Frame-Options` olmasın ve CSP'de `frame-ancestors *` olsun.

Worker için Google değerlerini de aynı şekilde tanımlayın. Geliştirmede Google'a kayıtlı yönlendirme URI'si: `http://localhost:4200/api/v1/traffic/google/callback` (Angular proxy'si API'ye iletir).

## 6. Veritabanı
- Migration'lar `dotnet ef migrations bundle` ile üretilir ve deploy öncesi **yedek alındıktan sonra** çalıştırılır. Uygulama açılışında otomatik migration yapılmaz. Modül başına bir bundle üretilir:
  ```powershell
  dotnet tool restore
  dotnet ef migrations bundle --project src/Modules/Identity/AgencyHub.Modules.Identity --startup-project src/Modules/Identity/AgencyHub.Modules.Identity -o out/migrate-identity.exe
  out/migrate-identity.exe --connection "<production connection string>"
  ```
- Modüller: `Identity`, `Agency`, `Client`, `Project`, `Website`, `Actions`, `Monitoring`, `Seo`, `Performance`, `Work`, `Security`, `Integrations`, `Domains`, `Insights`, `Traffic`, `Crm`, `Sales`, `Finance`, `Automation`, `Customization`. Her biri için ayrı bir bundle üretilir (yukarıdaki komutta modül adını değiştirin). `Crm`, `Sales` ve `Finance` (2026-11-18) yalnızca yeni `crm`, `sales` ve `finance` şemalarını ekler; mevcut tablolara dokunmaz.
- **Otomasyon (F4):** `Finance` bundle'ı `AddSubscriptionsAndReminders`, `Crm` bundle'ı `AddActivitySourceKey` migration'ını içerir (yalnızca yeni tablo/sütunlar; mevcut ajans ayarlarında ekip özeti açık başlar, müşteri hatırlatmaları kapalı). Worker yeni sürümde Crm ve Sales modüllerini de yükler; **API ile birlikte güncellenmeli**. Ayarlar: `Finance:Automation:Enabled` (true), `RunHour` (8, Türkiye saati), `TickMinutes` (5). Müşteri hatırlatmaları ve ekip özeti için production SMTP (P-11) gerekir; SMTP yoksa e-postalar `Email:PickupDirectory`'ye yazılır. Tek Worker çalıştırın (iki Worker'da ekip özeti çift gidebilir).
- **Akış Stüdyosu (2026-11-22, ADR-044):** yeni `Automation` bundle'ı (`InitialAutomation`) yalnızca `automation` şemasını ekler; mevcut tablolara dokunmaz. Akışlar **Worker**'da çalışır: Worker artık `Work` ve `Automation` modüllerini de yükler, **API ile birlikte güncellenmeli** (eski Worker yeni olayları işlemez; olaylar kuyrukta bekler). Ayarlar (`Automation:` bölümü, hepsi isteğe bağlı): `Enabled` (true), `TickSeconds` (30), `MaxRunsPerWorkflowPerHour` (30), `BatchSize` (100), `MaxEventAttempts` (3), `StaleRunMinutes` (30), `EventRetentionDays` (30), `RunRetentionDays` (90), `WebhookMaxAttempts` (3, 1–5; giden webhook geçici hata denemeleri), `WebhookRetryDelaySeconds` (2; denemeler arası katlanarak artar). Ekibe e-posta eylemi production SMTP (P-11) gerektirir; Teams/Telegram eylemi Entegrasyonlar'da "Akış Stüdyosu mesajları" seçilmiş kanallara gider. Tek Worker çalıştırın.
- **Saat dilimi (2026-11-24, ADR-049):** `Automation` bundle'ı yeni migration `WorkflowScheduleZone`'u içerir (nullable kolon, veri değiştirmez). **API ve Worker birlikte güncellenmeli.** Worker sunucusunda saat dilimi verisi bulunmalı: Windows Server'da dahili saat dilimleri yeterlidir (.NET IANA kimliklerini eşler); Linux'ta `tzdata` kurulu olmalı — eksikse dilim sessizce Türkiye'ye düşer. Ayarlar'da dilim seçilmedikçe davranış öncekiyle aynıdır (Türkiye saati).
- **Ayarlar (2026-11-24, ADR-048):** yeni `Settings` bundle'ı (`InitialSettings`) yalnızca `settings` şemasını ekler; `update-database.ps1` listesine eklendi. API `AddSettingsModule`, Worker `AddSettingsReaders` yükler: **API ve Worker birlikte güncellenmeli** (eski Worker ayarları görmez; eski değerlerle çalışmaya devam eder). Yeni yapılandırma: `Platform:AdminEmails` (dizi) — platform ayarlarını yönetecek kullanıcıların e-postaları; **production'da varsayılan boştur (platform ayarları kapalı)**, gerekirse ortam değişkeniyle verilir (`Platform__AdminEmails__0=…`). Geliştirmede `appsettings.Development.json` demo hesabı listeler. Ayarlar boşken tüm modüller eski appsettings değerleriyle çalışır; uygulama davranışı yalnızca ayar kaydedilince değişir.
- **Görsel akış tuvali (2026-11-23, ADR-047):** migration ve yeni ayar yok. Web ve API birlikte yayınlanmalı (şablonların yeni `category` alanı galeride kullanılıyor; eski API ile galeri kategorisiz görünür ama çalışır). Angular CDK zaten bağımlılık olarak vardı; yeni paket eklenmedi.
- **Kodsuz özelleştirme (2026-11-22, ADR-046):** yeni `Customization` bundle'ı (`InitialCustomization`) yalnızca `custom` şemasını ekler. `scripts/update-database.ps1` modül listesine eklendi. API `AddCustomizationModule`, Worker `AddCustomizationReaders` yükler; **API ve Worker birlikte güncellenmeli**. Herkese açık formlar web uygulamasındaki `/f/{token}` sayfasıdır ve API'deki `/api/v1/public/forms/*` uçlarını çağırır: reverse proxy/WAF bu yolları dışarı açık bırakmalı; IP sınırının doğru çalışması için proxy arkasında `ForwardedHeaders` yapılandırılmalı. Yeni ayarlar: `RateLimiting:PublicFormPermitLimitPerMinute` (20), `Customization:MaxSubmissionsPerFormPerHour` (60), `Customization:SubmissionRetentionDays` (365). `web.config`'teki `X-Frame-Options: DENY` değiştirilmemeli (formlar iframe ile gömülmez).
- **Akış Stüdyosu 2. aşama (2026-11-22, ADR-045):** `Automation` bundle'ı yeni migration `WorkflowPauseApprovalsWebhooks`'u içerir (Runs'a 3 kolon + mevcut satırlar için `HeartbeatAtUtc = StartedAtUtc` güncellemesi, Workflows'a 2 şifreli anahtar kolonu, yeni `automation.Approvals` tablosu; veri silmez). `Finance` modülü artık `invoice.issued` olayını yayınlar (yeni migration yok). **API ve Worker birlikte güncellenmeli.** Webhook anahtarları Data Protection ile şifrelenir: `DataProtection:KeysDirectory` iki hostta da aynı olmalı (zaten zorunlu). Gelen webhook adresi API'nin dış adresidir (`https://<api-host>/api/v1/hooks/automation/{id}`); reverse proxy varsa bu yol dışarı açık olmalı ve IP sınırlaması için `ForwardedHeaders` yapılandırılmalı. Yeni ayar: `RateLimiting:WebhookPermitLimitPerMinute` (60). Giden webhook'lar Worker'dan internete 443 portuyla çıkar; güvenlik duvarında Worker için HTTPS çıkışı açık olmalı. Onay e-postalarındaki bağlantı `WebClient:BaseUrl` ile oluşturulur (Worker'da da doğru ayarlanmalı).
- **e-Fatura / e-Arşiv (F5):** `Finance` bundle'ı `AddEDocuments` migration'ını içerir (yalnızca yeni tablolar). Gönderim **Worker**'dadır; API ve Worker **aynı Data Protection anahtar halkasını** kullanmalı (entegratör şifresi API'de şifrelenir, Worker'da çözülür; aksi halde belgeler "sır çözülemedi" ile `Failed` olur). Ayarlar: `Finance:EDocuments:Enabled` (true), `TickSeconds` (15), `BatchSize` (20). Şimdilik yalnızca simülatör vardır: **production'da gerçek entegratör adaptörü eklenmeden e-belge gönderimini açmayın** (simülatör GİB'e göndermez). Gerçek adaptörün hostu `TrustedApis:AllowedHosts`'a eklenmeli ve Worker'ın o hosta egress izni olmalı.
- **TCMB kurları (F3):** Worker `www.tcmb.gov.tr` adresine HTTPS ile çıkabilmeli (güvenlik duvarı/egress izni); host `TrustedApis:AllowedHosts` listesinde olmalı (Worker `appsettings.json`'da eklendi). Ayarlar: `Finance:ExchangeRatesEnabled` (varsayılan `true`), `Finance:ExchangeRateRefreshMinutes` (60). Kur yoksa dövizli belgede kur elle girilir. Hem API hem Worker yeniden başlatılmalı (yeni modül).
- Teklif e-postaları API'den gider: production'da `Email:SmtpHost` vb. ayarlanmalı (P-11); ayarlanmazsa e-postalar `Email:PickupDirectory` klasörüne `.eml` olarak yazılır.
- Geliştirme ortamında tüm modüller için: `./scripts/update-database.ps1` (`.\SQLEXPRESS` üzerinde `AgencyHub` veritabanı).
- **Demo veri (yalnızca geliştirme):** API çalışırken `./scripts/seed-demo-data.ps1 -BaseUrl https://localhost:7014`. Kimlik bilgileri `.local/dev-users.md`'den okunur (git'e girmez); yalnızca `localhost` adresine ve `.test` ile biten hesaba çalışır, ikinci kez veri eklemez (`-Force` ile ek set). Satış/finans verisi yüklüyse yalnızca eksik bölümleri (proje, site, görev, CRM takipleri) ekler. Siteler IANA'nın test alanlarıdır (`example.org`, `example.net`) ve Worker tarafından gerçekten izlenir. **Production'da çalıştırmayın.**
- **Sayfalar "bulunamadı" / boş geliyorsa:** önce API'nin güncel kodla çalıştığını kontrol edin. Eski bir derleme yeni modüllerin uç noktalarına 404 döner ve arayüz bunu "kayıt bulunamadı" olarak gösterir. Kod değişikliğinden sonra API ve Worker'ı durdurup yeniden derleyin/başlatın (Worker `.local/worker-bin`'den çalışıyorsa klasörü yeni derlemeyle güncelleyin).
- Uygulama hesabına yalnızca `db_datareader`, `db_datawriter` ve gerekli şemalarda EXECUTE yetkisi verilir. DDL yetkisi yalnızca migration hesabında olur.
- Yedekleme: günlük full, saatlik log yedeği (Express'te SQL Agent olmadığından Task Scheduler gerekir).
- **Restore testi** ayda bir yapılır ve sonucu kaydedilir.

## 7. Production öncesi kontrol listesi
- [ ] `ASPNETCORE_ENVIRONMENT=Production`, debug kapalı
- [ ] `AllowedHosts` gerçek hostname
- [ ] Connection string güvenli (repoda değil)
- [ ] `Jwt__SigningKey` ortam değişkeni tanımlı, production'a özgü ve yedeklenmiş (kaybolursa tüm oturumlar düşer)
- [ ] `Cors__AllowedOrigins` yalnızca Angular sitesinin origin'i; Angular ve API aynı site altında (ADR-011)
- [ ] OpenAPI kapalı (otomatik testle doğrulanıyor)
- [ ] HTTPS zorunlu, HSTS aktif (tarayıcıdan doğrulanmalı)
- [ ] `Server` / `X-Powered-By` header'ları yok
- [ ] Log klasörü izinleri ve 30 günlük rotasyon
- [ ] `/health/live` ve `/health/ready` izleniyor, alarm tanımlı
- [ ] Hangfire dashboard yalnızca platform admin rolüne açık (Sprint 2)
- [ ] Redis bağlantısı ve kimlik doğrulaması (Sprint 2)
- [ ] Yedek alındı, restore testi yapıldı
- [ ] Data Protection anahtar halkası kalıcı klasörde, **API ve Worker'da aynı**, yedekli
- [ ] WebClient__BaseUrl production adresi (davet/OAuth bağlantıları)
- [ ] Google OAuth istemcisinde yönlendirme URI'si production adresiyle kayıtlı
- [ ] AI kullanılacaksa ajansların KVKK değerlendirmesi ve onayı

## 8. Geri alma
Önceki publish klasörü saklanır. IIS fiziksel yolu önceki sürüme çevrilir ve servis önceki binary ile yeniden başlatılır. Migration geri alımı için yalnızca önceden test edilmiş down script'leri kullanılır, aksi halde yedekten dönülür.
