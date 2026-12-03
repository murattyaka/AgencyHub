# SECURITY_CHECKLIST

Durum: ✅ uygulandı ve testli · 🟡 uygulandı, test eksik · ⏳ bekliyor · ⚠️ dikkat gerektiren kural

## 1. Multi-tenant güvenliği
- ✅ Tenant yalnızca doğrulanmış token claim'inden alınır; header/query manipülasyonu yok sayılır (`TenantResolutionMiddleware` testleri).
- ✅ Geçersiz veya boş tenant claim'i reddedilir.
- ✅ Scope içinde tenant değiştirilemez.
- ✅ Okuma izolasyonu: tenant filtresi, ID ile erişim (IDOR) ve `Find` senaryoları testli.
- ✅ Yazma izolasyonu: yabancı AgencyId ile ekleme, başka tenant'ın satırını güncelleme/silme ve AgencyId değiştirme engellenir.
- ✅ Tenant bağlamı olmadan tenant'a ait veriye yazılamaz.
- ✅ Her DbContext `TenantAwareDbContext`'ten türemek zorunda (mimari test).
- ✅ Endpoint seviyesinde cross-tenant testleri (Client/Project/Website): başka ajansın kaydına ID ile okuma, güncelleme veya silme → 404 ve veri değişmez; listelerde görünmez; başka ajansın üst kaydına alt kayıt bağlanamaz (422, rastgele ID ile aynı yanıt); body'deki `agencyId` yok sayılır. Filtre kapatılınca 11/11 test kırılıyor (mutasyon kontrolü).
- ✅ Agency kaynağında route'ta ID yok; erişim yalnızca token'daki ajansa (`/api/v1/agency`).
- ✅ Rol matrisi (Viewer/Member/Admin/Owner × GET/POST/PUT/DELETE) testli.
- ✅ Arka plan işlerinde tenant bağlamı: her izleme kontrolü, sitenin `AgencyId`'si ile set edilmiş ayrı bir DI scope'ta çalışır; yazma koruması ve filtre aynen uygulanır (akış testi: başka ajans hiçbir kesinti veya aksiyonu görmez).
- ✅ İzleme ve Aksiyon Merkezi API'lerinde cross-tenant testleri: başka ajansın sitesinin grafiği ve "şimdi kontrol et" → 404, aksiyon durumu değiştirme → 404, listeler boş.
- ✅ İmzalı token içindeki `agency_id` değiştirilirse imza geçersiz olur ve 401 döner (testli).
- ✅ Doğru imzalı ama `agency_id` claim'i olmayan token fallback policy'de 403 alır (testli).
- ⚠️ `IgnoreQueryFilters(["Tenant"])` yalnızca platform yöneticisi servislerinde kullanılabilir. Her kullanım code review'da gerekçelendirilmeli ve `SECURITY REVIEWED` yorumuyla işaretlenmelidir. Mevcut kullanımlar:
  - `AuthService.MembershipsOfUser`: login ve refresh'te henüz tenant yok; sorgu, kimliğini kanıtlamış kullanıcının kendi üyelikleriyle sınırlı.
  - `WebsiteMonitoringTargets.ListActiveAsync`: yalnızca Worker zamanlayıcısı; aktif sitelerin kimlik ve URL bilgisi.
  - `MonitoringScheduler.PlatformSites`: yalnızca kimlik ve zamanlama alanları okunur; kontrolün kendisi tenant scope'unda çalışır.
  - `MonitoringScheduler.CleanupAsync`: yaşa göre `ExecuteDelete` (saklama süresi); AgencyId değiştirmez.
- ⚠️ `ExecuteUpdate` / `ExecuteDelete` / ham SQL interceptor'ları atlar. Bunlarla **AgencyId asla set edilmez**; ham SQL'de tenant koşulu elle eklenir ve review edilir.

## 2. Kimlik ve oturum
- ✅ JWT: 15 dk access token; `iss`, `aud`, `exp`, imza ve algoritma (yalnızca HS256) doğrulanıyor. Sahte anahtar, `alg=none`, süresi dolmuş ve yanlış audience token'lar 401 (testli).
- ✅ JWT ayarları açılışta doğrulanıyor: anahtar ≥32 byte, `DEV-ONLY-` anahtarlar Development dışında reddediliyor, ömür sınırları (testli).
- ✅ Refresh token: 256-bit rastgele, yalnızca SHA-256 hash'i saklanıyor, tek kullanımlık ve rotasyonlu. Yeniden kullanımda ailenin tamamı iptal ediliyor (testli + mutasyon kontrolü). Paralel refresh'ler concurrency token ile engelleniyor.
- ✅ Refresh token `HttpOnly; Secure; SameSite=Strict; Path=/api/v1/auth` cookie'de; yanıt gövdesinde yok (testli).
- ✅ Logout ailenin tamamını iptal ediyor ve cookie'yi siliyor (testli).
- ✅ Refresh sırasında kullanıcı ve üyelik yeniden doğrulanıyor; pasif üyelik → 401 (testli).
- ✅ Parola: PBKDF2 (ASP.NET Core PasswordHasher v3), en az 12 en fazla 128 karakter, email ile aynı olamaz. Hash gerektiğinde login sırasında yenileniyor.
- ✅ Kullanıcı tespitine karşı: bilinmeyen kullanıcı, yanlış parola ve kilitli hesap için aynı 401 yanıtı; bilinmeyen kullanıcıda da hash maliyeti ödeniyor (testli: aynı yanıt; zamanlama ölçülmedi).
- ✅ Brute-force: 5 hatalı deneme → 15 dk kilit (testli). `authentication` rate limit (login, kayıt) 5/dk/IP → 429 + `Retry-After` (testli).
- ✅ Refresh/logout ayrı `token-refresh` limiti (30/dk/IP): çoklu sekme veya ortak IP kullanıcıları oturumdan düşmez; refresh token 256-bit olduğu için brute-force pratik değil (testli, ADR-021).
- ✅ Fallback policy: anonim olmayan her endpoint, ajansa bağlı ve kimliği doğrulanmış kullanıcı gerektirir. Anonim endpoint'ler allow-list testiyle sabit.
- ⚠️ Kilitleme, saldırganın kullanıcıyı kilitlemesine (DoS) izin verir. IP rate limit ile sınırlı; CAPTCHA veya artan gecikme değerlendirilecek.
- ⏳ Refresh token ailesi için mutlak oturum ömrü (ör. 30 gün).
- ⏳ JWT anahtar rotasyonu / asimetrik imza (ADR-012).
- ⏳ MFA (TOTP), Sprint 2.
- ⏳ Login denemeleri ve oturum olayları için Audit Log modülü (şu an yalnızca uygulama logu).

## 3. Secret yönetimi
- ✅ Repoda secret yok. Geliştirmede `dotnet user-secrets` (UserSecretsId tanımlı).
- ⏳ Production: ortam değişkeni veya korumalı konfigürasyon; connection string'de Windows Authentication tercih edilir.
- ⏳ OAuth access/refresh token'ları ASP.NET Data Protection ile şifreli saklanır; anahtar halkası DPAPI-NG ile korunur ve yedeklenir.
- ✅ Loglama: request body ve query string loglanmaz. Login, refresh ve logout akışında parola, refresh token ve access token hiçbir log olayında görünmüyor (testli: `SensitiveDataLoggingTests`).
- ⏳ SMTP kimlik bilgileri yalnızca ortam değişkenlerinden (`Email__UserName`, `Email__Password`); repoda yok.
- ✅ JWT imza anahtarı Production'da `Jwt__SigningKey` ortam değişkeninden okunuyor; repodaki tek anahtar `DEV-ONLY-` önekli ve Production'da reddediliyor.
- ⏳ Serilog'a hassas alan maskeleme policy'si (password, token, secret, apikey, authorization); derinlemesine savunma için.

## 4. SSRF (Website, SEO, Uptime, Security, Performance modülleri)
- ✅ **Katman 1 – kayıt anında URL politikası** (`WebsiteUrlPolicy`, ADR-016). Testli (30 unit + 10 integration vaka):
  - Yalnızca http/https; standart port; kimlik bilgisi ve query yok.
  - IP literal yok: ondalık (`2130706433`), hex (`0x7f000001`), IPv6 ve IPv4-mapped IPv6 dahil.
  - `localhost` ve iç ağ alan adları yok; tek etiketli adlar yok.
- ⚠️ Katman 1, herkese açık bir adın iç IP'ye çözülmesini (`127.0.0.1.nip.io`) ve DNS rebinding'i **engelleyemez**. Katman 2 zorunludur.
- ⏳ Ajans kaydı (anonim): CAPTCHA ve email doğrulaması yok. Kayıt varsayılan olarak kapalı (ADR-017).
- ✅ **Katman 2 – bağlantı anında** (ADR-023):
  - ✅ Dış istekler yalnızca `SafeHttpClient` ile yapılır: modüllerin `System.Net.Http` ve `System.Net.Sockets` kullanması mimari testle yasak.
  - ✅ IP doğrulaması `ConnectCallback` içinde, **bağlanılan** IP üzerinde yapılır; DNS rebinding etkisiz.
  - ✅ Engellenen aralıklar (36 birim vakası): loopback, RFC1918, link-local/metadata, CGNAT, 0/8, multicast, 240/4, belgeleme ve benchmark aralıkları; IPv6 `::`, `::1`, `fc00::/7`, `fe80::/10`, `ff00::/8`, `2001:db8::/32`, IPv4-mapped, NAT64 (`64:ff9b::/96`), 6to4 (`2002::/16`), IPv4-compatible.
  - ✅ Otomatik yönlendirme kapalı; her adım yeniden doğrulanır, en fazla 5 yönlendirme. **Herkese açık siteden iç adrese 302 → engellendi** (yerel sunucuyla testli).
  - ✅ Yalnızca http/https; port izin listesi (80/443); kimlik bilgisi yok; proxy, cookie ve otomatik açma kapalı; yalnızca başlıklar okunur; bağlantı 10 sn, istek 20 sn zaman aşımı (testli).
  - ✅ Mutasyon kontrolü: politika "her şeye izin ver" yapılınca 27 birim testi ve loopback/metadata testi kırıldı.
  - ✅ TLS yoklayıcı da aynı politika denetimli bağlantıyı kullanır; geçersiz sertifika üzerinden veri gönderilmez.
- ✅ **SEO tarayıcısı (V2, ADR-026):** tüm istekler `SafeHttpClient.GetDocumentAsync` ile (aynı katman 2 korumaları); yalnızca ana sayfanın host'u; gövde en fazla 2 MB ve yalnızca metin türleri; sayfa/derinlik sınırı ve istekler arası bekleme; robots.txt'e uyulur. Yönlendirme ile iç adrese kaçış taramada da engelleniyor (testli). Sayfa bağlantıları başka host'a, `userinfo` içeren veya `javascript:`/`mailto:` adreslere gidemez (testli).
- ✅ **XML (sitemap):** `DtdProcessing.Prohibit`, `XmlResolver = null` → XXE ve entity bombası yok (dış entity içeren sitemap reddediliyor, testli).
- ✅ **HTML ayrıştırma:** AngleSharp betik çalıştırmaz, alt kaynak yüklemez. Sitelerden gelen metinler panelde yalnızca Angular interpolasyonuyla gösterilir; bağlantılar `rel="noopener noreferrer"`.
- ✅ **Güvenilir API istemcisi (`TrustedApiClient`, ADR-027):** yalnızca HTTPS ve `TrustedApis:AllowedHosts` (varsayılan `www.googleapis.com`); müşteri URL'si yalnızca sorgu parametresi. API anahtarı `X-goog-api-key` başlığında, URL'de/loglarda yok.
- ⏳ Playwright/Lighthouse ile yerel tarayıcı ölçümü eklenirse trafik filtreli bir egress proxy üzerinden geçmeli (alt kaynaklar da kontrol edilmeli).
- ⚠️ Worker sunucusunun ağ katmanında da (güvenlik duvarı) iç ağa çıkış kısıtlanmalı (derinlemesine savunma; DEPLOYMENT_GUIDE).
- ✅ İzlenen sitelerden gelen değerler (site adı, sunucu başlıkları) e-postalarda HTML-encode edilir; panelde yalnızca Angular interpolasyonu ile gösterilir.

## 5. Web güvenliği (OWASP Top 10)
- ✅ Merkezi hata yönetimi: 500 yanıtında mesaj ve stack trace yok (testli).
- ✅ Güvenlik header'ları: nosniff, `X-Frame-Options: DENY`, CSP `default-src 'none'`, `Referrer-Policy`, `Permissions-Policy`, COOP/CORP (testli).
- ✅ `Server` header'ı gizli (Kestrel testli; IIS için `web.config` ayarı DEPLOYMENT_GUIDE'da).
- ✅ HTTPS yönlendirme (Production testli). 🟡 HSTS yapılandırıldı, otomatik testi yok (localhost hariç tutulur).
- ✅ OpenAPI yalnızca Development'ta açık (testli).
- ✅ CORS: varsayılan boş liste, yalnızca konfigürasyondaki origin'ler.
- ✅ Rate limiting: global 300/dk/IP ve auth 5/dk/IP; değerler konfigürasyondan okunuyor (auth testli).
- ✅ Yetkilendirme: fallback policy aktif; anonim istemciler bilinmeyen route'larda da 401 alır (route keşfine karşı).
- ✅ Hiçbir endpoint persistence entity'si döndürmüyor (çalışan uygulamanın endpoint tablosu üzerinden testli).
- ⏳ SQL Injection: yalnızca EF Core/parametreli sorgular; `FromSqlRaw` string birleştirme yasak.
- ⏳ XSS: API yalnızca JSON döner; Angular varsayılan sanitization; `bypassSecurityTrust*` yasak.
- ✅ CSRF: API çağrıları Bearer header ile yapılır (cookie ile değil). Cookie kullanan tek yüzey `/api/v1/auth/refresh|logout` ve bunlar `SameSite=Strict` + dar path ile korunur. Cross-site bir sayfa yanıtı okuyamaz (CORS, origin'ler açıkça listeli).
- ⏳ Dosya yükleme (rapor logosu vb.): boyut limiti, uzantı + magic number kontrolü, web kökü dışında saklama.
- ✅ Mass assignment: yalnızca request DTO'ları bind edilir; DTO'larda `AgencyId` yok, fazladan JSON alanları yok sayılır (testli). Entity'ler API'den dönmez (testli).
- ✅ Bozuk JSON ve hatalı parametreler 400 döner (500 değil; stack trace sızmaz).
- ✅ Liste endpoint'lerinde sayfa boyutu en fazla 100, arama en fazla 100 karakter.

## 5b. Web arayüzü (Angular)
- ✅ Access token yalnızca bellekte; `localStorage`/`sessionStorage` boş (testli).
- ✅ Token yalnızca aynı origin'deki `/api/*` isteklerine eklenir; başka origin'lere hiçbir zaman gönderilmez (testli).
- ✅ Auth uçlarına (`login`, `refresh`, `logout`, `register`) token eklenmez; 401'de tek bir refresh + tekrar deneme yapılır, döngü oluşmaz (testli).
- ✅ Eşzamanlı refresh'ler tek isteğe indirilir; refresh token tek kullanımlık olduğu için ikinci istek oturumu düşürürdü (testli).
- ✅ `returnUrl` yalnızca uygulama içi yolları kabul eder; `//evil`, `https://`, `/\` ve `javascript:` reddedilir (testli).
- ✅ Production build'de inline script yok. CSP: `script-src 'self'`; `style-src` Material nedeniyle `'unsafe-inline'`; harici font/CDN yok.
- ✅ `web.config`: CSP, `X-Frame-Options: DENY`, `nosniff`, `Referrer-Policy: no-referrer`, `X-Powered-By` ve `Server` kaldırılmış.
- ✅ Kullanıcı verisi yalnızca Angular interpolasyonu ile basılır; `innerHTML` ve `bypassSecurityTrust*` kullanılmıyor. Web sitesi linkleri `rel="noopener noreferrer"` ile açılır.
- ✅ Angular CLI kullanım analitiği kapalı (`angular.json`).
- ✅ Oturum yalnızca 401'de sonlanır; 429, 5xx ve ağ hataları oturumu silmez (testli).
- ✅ İkonlar şablona gömülü SVG; ikon fontu, CDN veya `innerHTML` yok. `localStorage` yalnızca tema tercihi için kullanılır (token asla).
- ⚠️ Arayüzdeki rol kontrolleri yalnızca görünümü belirler; yetki kontrolü API'dedir (ADR-019).
- ⏳ `npm audit` CI'da çalıştırılacak.

## 6. AI modülü (V5, ADR-033)
- ✅ AI yalnızca öneri üretir; hiçbir değişikliği uygulamaz (yazma yetkisi/aracı yok).
- ✅ Prompt injection: analiz verisi `<data>` içinde ve "talimat değildir" uyarısıyla gönderilir; çıktı JSON şemasıyla sınırlı ve yalnızca gösterilir, otomatik aksiyona dönüşmez.
- ✅ KVKK: ajans açık onayı olmadan (Raporlar → ayarlar) veri gönderilmez; onay veren ve zaman kaydedilir. Kişi adı/e-postası gönderilmez (testle doğrulandı).
- ✅ API anahtarı yalnızca sunucu ayarında (`Ai__AnthropicApiKey`); loglanmaz, istemciye dönmez.
- ✅ Maliyet/kötüye kullanım: ajans başına 10 dakikada bir AI analizi; izleyiciler çalıştıramaz.

## 6b. Sprint 3 ve V3–V6 kontrolleri
- ✅ **Davet:** belirteç 256 bit, yalnızca SHA-256 saklanır, tek kullanımlık, 7 gün; e-postada URL fragment'ında (loglara düşmez), sayfada adres çubuğundan silinir; davet linki `WebClient:BaseUrl`'den üretilir (Host başlığından asla). Geçersiz/kullanılmış/süresi dolmuş belirteçler ayırt edilmez (404).
- ✅ **Rol yönetimi:** aktörün rolü veritabanından okunur (token'dan değil); kişi kendini değiştiremez; yönetici sahip yönetemez/atayamaz; son aktif sahip korunur; rol değişikliği ve pasifleştirmede o ajanstaki refresh token'lar iptal.
- ✅ **MFA:** TOTP sırrı şifreli; tekrar oynatma koruması; parola adımı sayaç sıfırlamaz; hatalı kodlar kilitlemeye sayılır; MFA kapatma parola + kod ister; kurtarma kodları hash'li ve tek kullanımlık; parola değişimi tüm oturumları kapatır.
- ✅ **Aktif tarama:** yalnızca sahipliği doğrulanmış sitelerde; yönlendirmeyle başka host'tan gelen doğrulama dosyası reddedilir; host değişince doğrulama sıfırlanır; haftalık yeniden kontrol; sabit, zararsız GET listesi, 500 ms aralık, tek tarama; SSRF korumalı istemci; içerik imzasıyla eşleşme (soft-404 yanlış alarmı yok – testli).
- ✅ **Webhook SSRF:** yalnızca HTTPS:443 + izinli host son ekleri (nokta sınırıyla), yönlendirme yok, genel IP denetimli bağlantı; URL'ler gizli kabul edilir, loglanmaz/dönmez. Telegram mesajı düz metin.
- ✅ **Gizli bilgiler (kanal, Google refresh token, Clarity token, TOTP):** Data Protection ile şifreli, API'den salt yazılır. API ve Worker aynı anahtar halkasını kullanmalı (production'da `DataProtection__KeysDirectory` + DPAPI).
- ✅ **Google OAuth:** salt okuma kapsamları; `state` şifreli ve 10 dk geçerli (ajans + kullanıcı + nonce); sahte state reddedilir (testli); geri dönüş yalnızca web istemcisine yönlendirir; istemci tarafında yalnızca `https://accounts.google.com`'a yönlendirilir.
- ✅ **Dış API'ler:** Google, Clarity, WordPress, IANA RDAP yalnızca izinli hostlar veya SSRF korumalı istemciyle.
- ✅ **Excel:** yalnızca metin hücreleri (formül enjeksiyonu yok), XML kaçışlı.
- ✅ **Yeni anonim uç noktalar** izin listesinde ve testli: `/auth/login/mfa`, `/invitations/preview`, `/invitations/accept`, `/traffic/google/callback`.
- ⏳ Platform yöneticisi MFA sıfırlama ve ajans askıya alma paneli.
- ⏳ DNSSEC doğrulaması yok (DNS sonuçları sahipliğin tek kanıtı olarak kullanılıyor; dosya yöntemi alternatif).

## 6c. CRM (F1, 2026-11-18)
- ✅ **Tenant izolasyonu:** dört tablo da `ITenantOwned` + global filtre; modüller arası kimlikler (müşteri, fırsat, kişi, aday, sorumlu) her istekte ajans içinde doğrulanır. Başka ajansın kaydına erişim/bağlama → 404/422 (CrmApiTests).
- ✅ **Yetki:** okuma üye, yazma editör, aday/fırsat silme yönetici; sorumlu yalnızca ajansın aktif, düzenleme yetkili üyesi olabilir.
- ✅ **Girdi doğrulama:** uzunluk sınırları, e-posta biçimi, telefon yalnızca rakam/boşluk/`+()-`, para birimi 3 harf, tutar 0–1 milyar, olasılık 0–100. Arayüz `mailto:`/`tel:` bağlantılarını yalnızca doğrulanmış alanlardan üretir; Angular şablon bağlaması kaçışlı (innerHTML yok).
- ✅ **KVKK:** aday ve kişi kayıtları kişisel veri; aday silme (yönetici) ve kişi silme (aktivite geçmişi korunur, bağlantı kaldırılır) silme talepleri için kullanılabilir. CRM verisi AI Danışmanı'na **gönderilmez**.
- ✅ **Bütünlük:** dönüştürülmüş aday ve kazanılmış fırsat silinemez (409); CRM geçmişi olan müşteri silinemez.
- ⏳ CRM kayıtlarında alan düzeyi denetim izi (kim neyi değiştirdi) yalnızca `UpdatedBy/UpdatedAtUtc` düzeyinde; aşama değişiklikleri aktivite olarak tutuluyor.
- ⏳ Kişisel veri dışa aktarma (KVKK erişim talebi) uç noktası yok.

## 6d. Teklifler (F2, 2026-11-18)
- ✅ **Tenant izolasyonu:** tüm tablolar `ITenantOwned`; müşteri, fırsat ve ürün kimlikleri ajans içinde doğrulanır; başka ajansın teklifi/müşterisi/fırsatı → 404, ürünü → 422; numaralar ajans bazında (SalesApiTests).
- ✅ **Yetki:** okuma üye, yazma editör, ürün silme ve ayarlar yönetici; izleyici teklif oluşturamaz.
- ✅ **E-posta:** gövde sunucuda üretilir, tüm değerler HTML-encode (betik/görsel enjeksiyonu birim testli); dış görsel, izleme pikseli, bağlantı yok; alıcı adresi doğrulanır. Yalnızca editör gönderebilir.
- ✅ **Yeni anonim uç nokta yok** (müşteri onayı içeriden işaretleniyor).
- ✅ **Bütünlük:** gönderilmiş teklif değiştirilemez (revizyon), kabul edilen silinemez; tutarlar sunucuda yeniden hesaplanır (istemcinin gönderdiği toplamlar kullanılmaz); numara eşzamanlı isteklerde tekil (testli).
- ⏳ Teklif e-postası için gönderim sınırı (ör. ajans başına saatlik) yok; editör rolü kötüye kullanabilir.
- ⏳ Teklif e-postasında Reply-To yok (yanıtlar platform gönderen adresine gider; production SMTP ile birlikte ele alınmalı, P-11).

## 6e. Ön muhasebe (F3, 2026-11-18)
- ✅ **Tenant izolasyonu:** tüm iş tabloları `ITenantOwned`; başka ajansın faturası, hesabı, müşterisi, ekstresi → 404; başka ajansın faturasına tahsilat dağıtılamaz (FinanceApiTests). Numara serileri ajans bazında.
- ✅ **Kiracısız tablo bilinçli:** `ExchangeRates` yalnızca kamuya açık TCMB kurlarını tutar; yalnızca Worker yazar, API'de yazma uç noktası yok.
- ✅ **Yetki:** finans verisi Viewer'a kapalı (403, testli); iptaller ve hesap/kategori/ayar yönetimi yalnızca Owner/Admin (testli). Menü öğeleri de rol bazında gizlenir.
- ✅ **Bütünlük:** kesilen fatura/tahsilat silinmez, değiştirilmez; iptal nedeni ve zamanı tutulur; numara serisi boşluksuz (aynı save + rowversion, eşzamanlı kesme testli); dağıtımlar açık tutarı aşamaz; fatura/gider `rowversion` ile eşzamanlı fazla tahsilat engellenir; tutarlar sunucuda hesaplanır.
- ✅ **Dış çağrı:** TCMB yalnızca `TrustedApiClient` ile, sabit HTTPS adresi ve izinli host listesi (`www.tcmb.gov.tr`); XML ayrıştırmada DTD yasak (XXE birim testli).
- ✅ **Excel aktarımı:** tüm metinler inline string (formül enjeksiyonu yok), denetim karakterleri temizlenir; en çok 20.000 satır/sayfa.
- ✅ **KVKK:** fatura bilgisi (VKN/TCKN, adres) ve tedarikçi iletişim bilgileri kişisel veri; yalnızca editör ve üstü görür. ⏳ Silme/anonimleştirme süreci yok (yasal saklama süresiyle birlikte ele alınmalı).
- ⏳ Finansal işlemler için ayrı denetim günlüğü (kim, ne zaman, önceki değer) yok; şimdilik CreatedBy/UpdatedBy ve iptal alanları.
- ⏳ Müşteri silindiğinde `ClientBillings` kaydı kalır (fatura/tahsilatı yoksa silme engellenmiyor).

## 6g. Otomasyon (F4, 2026-11-19)
- ✅ **Müşteriye giden e-posta ajansın açık kararıyla:** ödeme hatırlatmaları varsayılan kapalı; müşteri bazında kapatılabilir (testli). İçerik sunucuda üretilir, tüm değerler HTML-encode (birim testli), bağlantı/görsel/izleme yok; alıcı yalnızca faturadaki adres.
- ✅ **Tekrar yok:** hatırlatma (fatura × kademe), abonelik dönemi (abonelik × dönem), CRM görevi (kaynak anahtarı) veritabanında tekil; iki çalıştırma çift e-posta/fatura/görev üretmez (testli).
- ✅ **Platform okuması sınırlı:** `IActiveAgencyDirectory` yalnızca aktif ajans id'lerini döndürür (SECURITY REVIEWED); her ajansın işi kendi tenant kapsamında yapılır. Askıya alınmış ajanslar için otomasyon çalışmaz.
- ✅ **Yetki:** abonelikler editör; "şimdi çalıştır" ve abonelik silme yönetici; Viewer 403 (testli).
- ✅ **KVKK:** hatırlatma kaydında alıcı e-postası tutulur (gönderim kanıtı). ⏳ Saklama süresi/silme politikası yok.
- ⏳ E-posta gönderimi istek/çalıştırma içinde eşzamanlı; ajans başına gönderim sınırı yok (çok sayıda gecikmiş faturada tek çalıştırmada çok e-posta gidebilir; üst sınır 500 fatura).
- ⏳ Tek Worker varsayımı (teknik borç 20): iki Worker aynı anda çalışırsa ekip özeti iki kez gidebilir (diğer adımlar tekil).

## 6f. e-Fatura / e-Arşiv (F5, 2026-11-19)
- ✅ **Entegratör sırrı:** Data Protection ile şifreli (`AgencyHub.Finance.EInvoiceCredentials.v1`), yalnızca yazılır; API yanıtında ve DB'de düz metin yok (EDocumentApiTests). Sır loglanmaz; Worker yalnızca gönderim anında çözer. Anahtar halkası değişirse belge `Failed` olur ve sır yeniden istenir.
- ✅ **Yetki:** ayarlar ve e-Arşiv iptali yalnızca Owner/Admin; okuma/gönderim editör; Viewer 403 (testli).
- ✅ **Tenant izolasyonu:** başka ajansın e-belgesi/XML'i/kuyruğa alma → 404 (testli). Worker zamanlayıcısı platform düzeyinde yalnızca id + zaman okur (`IgnoreQueryFilters`, SECURITY REVIEWED), işi ajansın tenant kapsamında yapar.
- ✅ **API dışarı çıkmaz:** entegratör çağrıları yalnızca Worker'da; adaptörler sabit HTTPS host + `TrustedApiClient` kullanmak zorunda (simülatör ağ kullanmaz).
- ✅ **UBL güvenliği:** XML `XElement` ile üretilir (metin kaçışlanır, enjeksiyon birim testli); simülatör ayrıştırmada DTD yasak.
- ✅ **Bütünlük:** fatura başına tek e-belge (unique), numara ve ETTN yeniden denemelerde değişmez, resmi numara ajans içinde tekil; gönderilmiş e-belgesi olan fatura sistem içinde iptal edilemez.
- ⏳ Gerçek entegratör adaptörü yok; GİB şematron/XSD doğrulaması yapılmadı.
- ⏳ Arşiv: UBL 10 yıl saklanmalı (VUK); şu an veritabanında, yedekleme politikasına bağlı. Silme/anonimleştirme süreci yok.
## 6h. Akış Stüdyosu (2026-11-22, ADR-044)
- ✅ **Kod çalıştırma yok:** tanım tipli JSON; yalnızca katalogdaki olay, alan, işleç ve eylemler kabul edilir (bilinmeyen eylem/ayar 400, birim testli). Script, ifade dili, serbest HTTP isteği yok → sunucuda kullanıcı kodu ve SSRF yüzeyi oluşmaz.
- ✅ **Şablon enjeksiyonu yok:** `{{alan}}` tek geçişte düz metinle değiştirilir; olay verisindeki `{{...}}` yeniden açılmaz (birim testli); regex zaman aşımı 200 ms. E-postada tüm değerler HTML-encode; sohbet kanalları kendi kodlamasını yapar.
- ✅ **Spam / veri sızıntısı aracı olamaz:** e-posta yalnızca ajansın etkin üyelerine (yöneticiler, tüm üyeler, seçili üye); serbest adres alanı yok. Görev/CRM sorumlusu etkin, izleyici olmayan üye olmalı; yayınlarken yeniden kontrol edilir (testli).
- ✅ **Yetki:** tüm uçlar yalnızca Sahip/Yönetici; üye 403 (testli).
- ✅ **Tenant izolasyonu:** başka ajansın akışı okuma/çalıştırma/silme 404; başka ajansın olayı akışı tetiklemez (testli). Worker zamanlayıcısı platform düzeyinde yalnızca `AgencyId` okur; saklama silmesi yalnızca yaşa göre (`IgnoreQueryFilters`, SECURITY REVIEWED); her akış ajansın tenant kapsamında çalışır.
- ✅ **Kötüye kullanım ve tekrar:** akış başına saatlik çalıştırma sınırı (varsayılan 30, aşım `RateLimited` olarak kaydedilir, testli); bir olay bir akışı bir kez çalıştırır (`(WorkflowId, EventId)` unique, testli); eylemler kendiliğinden yeniden denenmez (çift e-posta/görev yok); en fazla 10 koşul ve 10 eylem; eylemler yeni olay üretmez (döngü yok).
- ✅ **İş akışı otomasyon yüzünden düşmez:** yayıncı hata fırlatmaz; olay iş kaydından sonra yazılır.
- ✅ **KVKK:** olay ve çalıştırma verisi kişisel veri içerebilir (aday adı, e-posta, telefon); işlenmiş olaylar 30, çalıştırmalar 90 gün sonra silinir; değerler 500 (elle) / 1000 (olay) karakterle sınırlı. Çalıştırma geçmişini yalnızca yöneticiler görür.
- ⏳ Olay yazımı atomik değil (outbox yok); çok Worker için dağıtık kilit yok (teknik borç 20, 67–68).
- ⏳ Değişiklik denetimi: kim hangi sürümü yayınladı tutuluyor (`PublishedBy`), ama taslak düzenlemelerinin ayrıntılı günlüğü yok.

### 6h-2. Akış Stüdyosu 2. aşama (ADR-045)
- ✅ **Giden webhook SSRF:** yalnızca HTTPS/443, kullanıcı bilgisi ve fragment yok; localhost, tek etiketli ve `.local/.internal/.lan…` adları, özel/loopback/link-local/metadata IP'leri kayıtta reddedilir (15 durumlu birim test + entegrasyon testi); bağlantı `OutboundConnector` üzerinden (DNS sonrası genel IP kontrolü, rebinding yok); yönlendirme izlenmez; en fazla 2 KB yanıt; adres şablon olamaz; URL hiçbir hata/kayıtta gösterilmez. Gizli kimlik alanları gövdeye girmez.
- ✅ **Giden webhook bütünlüğü:** HMAC-SHA256 imza (`{timestamp}.{gövde}`), teslim kimliği; alıcı zaman damgasıyla tekrar saldırısını sınırlayabilir (birim testli imza vektörü).
- ✅ **Gelen webhook (yeni anonim uç):** `EndpointSecurityTests` izin listesine bilinçli eklendi. Akışa özel 256 bit anahtar, sabit süreli karşılaştırma; bilinmeyen akış ve yanlış anahtar aynı 404 (kimlik taraması yok); kiracı yalnızca anahtar doğrulandıktan sonra ayarlanır; IP başına dakikada 60 + akış başına saatte 30; gövde ≤ 16 KB, JSON derinliği ≤ 8, yalnızca tanımlı alanlar, değer ≤ 500 karakter; `Idempotency-Key` (testli).
- ✅ **Anahtar saklama:** tetikleme ve imza anahtarları ayrı (giden isteği alan sistem akışı tetikleyemez), Data Protection ile şifreli, yalnızca Sahip/Yönetici görür ve yeniler; başka ajans 404 (testli).
- ✅ **Onay yetkisi:** istek yalnızca hedef kişiye (ya da "yöneticiler" seçiliyse Sahip/Yöneticilere) görünür ve onun kararına açıktır; yönetici başkasına yöneltilmiş isteği karara bağlayamaz (403); izleyici onaycı olamaz; karar bir kez (durum + rowversion), süre dolunca karar kabul edilmez; başka ajans 404 (testli).
- ✅ **Duraklama güvenliği:** devam eden çalıştırma koşullu güncellemeyle tek motor tarafından sahiplenilir; akış kapatılırsa bekleyen çalıştırmalar devam etmez; en uzun bekleme 90 gün, onay 30 gün; dal içinde dal yok, toplam 30 adım.
- ✅ Giden webhook yeniden denemesi yalnızca geçici hatalarda (bağlantı, 408/429/5xx), sınırlı sayıda ve aynı teslimat kimliğiyle; SSRF nedeniyle reddedilen/çözülemeyen adresler asla yeniden denenmez (testli).
- ⏳ Giden webhook için alıcı başına hız sınırı yok; canlıda gerçek alıcıyla denenmedi.

### 6h-5. Saat dilimi (ADR-049)
- ✅ Dilim yalnızca katalogdaki beyaz listeden seçilebilir (sunucu doğrular; kullanıcı girdisi `TimeZoneInfo`'ya doğrudan geçmez; bilinmeyen kimlik 400 ve çözümlemede Türkiye'ye düşer). Web yalnızca `Intl` ile geçerli kimliği uygular.
- ✅ Zamanlayıcı ek turu yalnızca ajans kimliklerini okur (SECURITY REVIEWED) ve her tur kiracı kapsamında çalışır; yeni uç yok.
- ⏳ Dilim değişikliği saatlerce süren işleri (ör. bekleyen "Bekle" adımları) yeniden hesaplamaz; yalnızca zamanlanmış akışların sonraki çalışması yeniden planlanır.

### 6h-4. Ayarlar (ADR-048)
- ✅ **Yetki:** ajans ayarlarını yalnızca Sahip/Yönetici okur/yazar (üye 403, testli); `appearance` ve `me` uçları yalnızca tema/menü için tüm üyelere açık ve yalnızca bu iki alanı döndürür. Başka ajansın ayarı görünmez/etkilenmez (tenant filtreli tablo, testli).
- ✅ **Platform yöneticisi:** rol/claim eklenmedi; yetki operatör yapılandırmasındaki (`Platform:AdminEmails`) e-postalar ile **sunucu tarafında** kayıttan okunan üyelik e-postasının eşleşmesidir (istemci beyanına güvenilmez); listede olmayan Sahip/Yönetici platform uçlarında 403 alır (testli). Uygulamadan platform yöneticisi atanamaz. Production'da liste boş varsayılandır: platform ayarları kapalıdır.
- ✅ **Doğrulama ve sınırlar:** her değer türüne ve (kod ∩ platform) aralığına göre sunucuda doğrulanır; bilinmeyen anahtar, platform anahtarını ajansa yazma ve sınırı kod sınırının dışına çekme reddedilir; renk yalnızca `#RRGGBB` (CSS enjeksiyonu yok; istemci renk değerini yalnızca bu biçimde uygular). Platform sınırı sonradan daralırsa kayıtlı değer okunurken sınıra çekilir (güvenli taraf).
- ✅ **Kötüye kullanım sınırları ayarlanabilir ama sınırlıdır:** akış saatlik sınırı en çok 500, form başvuru sınırı en çok 1000, saklama süreleri alt sınırlı (form başvurusu ≥ 30 gün) — bir ajans korumaları devre dışı bırakamaz; platform yöneticisi aralığı daha da daraltabilir.
- ✅ **Denetim günlüğü (ADR-052):** her ajans ayarı değişikliği (kim, ne zaman, eski → yeni; değişmeyen yazılmaz) ve logo yükleme/kaldırma `SettingAudit` tablosuna eklenir; yalnızca Sahip/Yönetici okur, başka ajansın kaydı görünmez (testli). Platform yöneticisinin değişiklikleri ayrı global günlüğe (`PlatformSettingAudit`) yazılır, yalnızca platform yöneticisi okur (testli, ADR-053).
- ⏳ Platform yöneticisi listesi değiştiğinde oturumlar yenilenmeden de etkilenir (liste her istekte okunur; sorun değil) — ancak liste yapılandırma dosyasıdır, uygulama içinden denetlenmez.

### 6h-3. Kodsuz özelleştirme (ADR-046)
- ✅ **Herkese açık form (yeni anonim uçlar):** `EndpointSecurityTests` izin listesine bilinçli eklendi (GET + POST). 192 bit rastgele bağlantı anahtarı (biçim kontrolü, yanlış/kapalı → 404), yenilenebilir; kiracı yalnızca anahtarla bulunan formdan ayarlanır. IP başına dakikada 20 istek, form başına saatte 60 başvuru (429), Content-Length ve chunked gövde için 32 KB sınırı (413), bal küpü alanı (sessizce atılır), yalnızca tanımlı sorular, türüne göre doğrulama, değer uzunluk sınırları (testli). CAPTCHA: Google reCAPTCHA v2 (ADR-052, aşağıda).
- ✅ **KVKK:** ham IP saklanmaz (forma özel tuzlu SHA-256); başvurular 365 gün; başvuruları yalnızca yöneticiler görür. Formda KVKK onay kutusu varsayılan olarak zorunlu soru olarak gelir.
- ✅ **Çerçeveleme (ADR-052, kullanıcı kararıyla gevşetildi — yalnızca form sayfası):** `X-Frame-Options: DENY` ve `frame-ancestors 'none'` **panelin tüm sayfalarında ve API'de aynen korunur** (testli: PipelineTests). Yalnızca herkese açık form sayfası (`/f/<token>`) `web.config` içindeki ayrı `<location path="f">` bloğunda `frame-ancestors *` alır; gerekçe: sayfa oturumsuz, panel verisi göstermez, yalnızca bağlantı anahtarını bilenin açabildiği anonim bir form. Kalan risk: formun üstüne şeffaf katman bindirerek tıklatma (clickjacking) — form zararsız bir başvuru olduğundan kabul edildi; ajans başına izinli site listesi statik barındırmada mümkün değil (⏳ gerekirse sunucu tarafı başlıkla). Gömme betiği yalnızca kendi kaynağından gelen yükseklik mesajını dinler ve 4000 px ile sınırlar (testli). ⚠️ `web.config` bloğu IIS'te canlı denenmedi (geliştirme sunucusunda başlık yok).
- ✅ **reCAPTCHA v2 (ADR-052):** anahtarlar (`Captcha:SiteKey`, `Captcha:SecretKey`) yalnızca user-secrets/ortam değişkeni; yoksa CAPTCHA istenmez (geliştirme). Doğrulama sunucuda sabit Google adresine `TrustedApiClient` ile yapılır (`www.google.com` izin listesinde; kullanıcı girdisi adresi seçemez → SSRF yok); eksik/yanlış yanıt 400, servise ulaşılamazsa **kapalı başarısız** 503 (formu açık bırakmaz); bal küpü CAPTCHA'dan önce yanıtlanır; ajans `forms.captcha=off` ile kapatabilir (testli: sahte doğrulayıcı). CSP: `script-src`/`frame-src` yalnızca `google.com/recaptcha`, `gstatic.com/recaptcha`.
- ✅ **Dosya yükleme (ADR-052):** yalnızca PDF/PNG/JPG/DOCX/XLSX; tür **içerikten** (imza baytları) ve uzantı eşleşmesiyle belirlenir, istemcinin `Content-Type`'ı kullanılmaz; SVG/HTML/betik/arşiv reddedilir (testli: yalan söyleyen ad, HTML, boyut); ad temizlenir (klasör, kontrol ve işaret karakterleri atılır, ≤ 100). 5 MB sınırı (Content-Length + okuma sınırı), ajans başına en çok 200 bekleyen dosya, yüklemeler IP hız sınırından geçer. Dosyalar web kökü **dışında**, `{ajans}/{alan}/{guid}` yolunda; alan adı sabit listeden, kimlik GUID → yol atlatma yok. İndirme yalnızca yönetici, `attachment` olarak, başvuruya ait olduğu doğrulanarak (başka ajans/başka başvuru 404). KVKK: başvuruyla birlikte silinir. ✅ **virüs taraması (ADR-053):** `Storage:Antivirus:Host` tanımlıysa her ek ClamAV'a (clamd INSTREAM) gönderilir; virüs → 400, tarayıcı yok/yanıt vermiyor → **kapalı başarısız** 503, dosya saklanmaz (testli: sahte clamd ve entegrasyon); adres yalnızca yapılandırmadan gelir. ⏳ varsayılan kapalı (operatör ClamAV kurmalı), gerçek clamd ile canlı denenmedi; ⏳ DOCX/XLSX içeriği (makro/gömülü nesne) açılıp denetlenmez — yönetici indirmeden önce dikkatli olmalı.
- ✅ **Logo:** yalnızca PNG/JPG ≤ 512 KB (SVG yok → betik taşıyamaz); yalnızca yönetici yükler; herkese açık adres yalnızca formun bağlantı anahtarıyla o ajansın logosunu verir (testli: ajanslar arası sızıntı yok).
- ✅ **Özel alanlar:** tanım yalnızca yönetici, değer yazma düzenleyici, izleyici yalnızca okur (testli); kayıt başka ajansa aitse 404 (sözleşmeyle varlık kontrolü, testli); değerler tipli doğrulanır, bilinmeyen anahtarlar atılır; Angular metni kodlayarak gösterir.
- ✅ **Kayıtlı görünümler:** kişisel; paylaşma ve paylaşılanı silme yalnızca yönetici (testli); filtre nesnesi ≤ 2000 karakter JSON nesnesi, sayfa beyaz listesi; web uygularken bilinmeyen değerleri yok sayar.
- ✅ **Görsel tuval (ADR-047):** yeni API ucu ya da yetki yok; tuval yalnızca istemci tarafı görünümdür, sunucu her kayıtta tanımı yeniden doğrular (istemci kontrolleri kolaylık içindir, güvenlik sınırı değildir). Tarayıcıda yalnızca görünüm tercihi (`ah.automation.view`) saklanır, kişisel veri yok. Şablon önizlemeleri Angular metin bağlamasıyla kodlanır.
- ⏳ Kayıt silinince özel alan değer satırı yetim kalır (veri içerebilir; kayıt silme akışlarında temizlenmeli).

## 7. Production- ⏳ Hangfire dashboard yalnızca platform admin rolüne açık.
- ⏳ `AllowedHosts` gerçek hostname ile doldurulur (şu an placeholder).
- ⏳ Bağımlılık güvenlik taraması (`dotnet list package --vulnerable`) CI'da çalışır.
