# ACCEPTANCE_CRITERIA

## Genel "Tamamlandı" tanımı (her modül için)
1. Kod tamamlandı ve review edildi.
2. `dotnet build` uyarısız ve hatasız.
3. Unit, integration ve API testleri geçiyor.
4. Yetkilendirme testleri: anonim → 401, yetkisiz rol → 403.
5. Tenant izolasyon testleri: başka ajansın kaynağına liste, detay, güncelleme ve silme → 404 / etkisiz.
6. Hata senaryoları test edildi (doğrulama, bulunamadı, çakışma, iptal).
7. Uzun süren işlemler `CancellationToken` destekliyor.
8. PROJECT_STATUS, CHANGELOG, API_DOCUMENTATION ve DATABASE_SCHEMA güncel.

---

## Sprint 1

| # | Kriter | Durum | Kanıt |
|---|---|---|---|
| AC-1 | Build uyarısız, testler %100 başarılı | ✅ | 184/184, 0 uyarı (2026-11-11) |
| AC-2 | Tenant filtresi: ajans yalnızca kendi verisini görür; tenant yoksa veri dönmez | ✅ | `TenantQueryFilterTests` (SQLite) + Identity üyelik sorguları (SQL Server) |
| AC-3 | Yazma koruması | ✅ | `TenantSaveChangesInterceptorTests`, `IdentityProvisioningTests` |
| AC-4 | İstekte gönderilen tenant bilgisi (header, query, token payload) yok sayılır veya reddedilir | ✅ | `TenantResolutionMiddlewareTests`, `Me_returns_user_of_the_token_and_ignores_tenant_headers`, `Changing_the_agency_claim_invalidates_the_signature`, `Agency_id_in_the_request_body_is_ignored` |
| AC-5 | A ajansı kullanıcısı B ajansının kaynağına ID ile eriştiğinde 404 alır (tüm CRUD endpoint'leri) | ✅ | `CrossTenantIsolationTests` (11) + mutasyon kontrolü |
| AC-6 | Hiçbir endpoint entity döndürmez | ✅ | `EndpointSecurityTests.No_endpoint_exposes_a_persistence_entity` |
| AC-7 | Refresh token tek kullanımlık; yeniden kullanımda aile iptal edilir | ✅ | `Reusing_a_rotated_refresh_token_revokes_the_whole_family` + mutasyon kontrolü |
| AC-8 | Login 5 deneme/dk sonrasında 429 + `Retry-After` döner | ✅ | `Login_is_rate_limited_per_client_with_retry_after` |
| AC-9 | Geçersiz girdi → 400; 500'de bilgi sızmaz | ✅ | `GlobalExceptionHandlerTests`, `Login_with_missing_fields_returns_validation_problem` |
| AC-10 | Loglarda parola veya token yok | ✅ | `SensitiveDataLoggingTests` |
| AC-11 | Health endpoint'leri çalışır (ready → DB) | ✅ | `PipelineTests` |
| AC-12 | Migration'lar boş bir veritabanına sorunsuz uygulanır | ✅ | Her test koşusu boş `AgencyHub_Test_*` veritabanına `InitialIdentity` uyguluyor |
| AC-13 | Güvenlik header'ları; OpenAPI production'da yok; HTTP → HTTPS | ✅ | `PipelineTests` |
| AC-14 | Mimari kurallar | ✅ | `LayeringTests` (7) |
| AC-15 | Angular: login + Client/Project/Website ekranları | ✅ | 30 Vitest testi + tarayıcıda uçtan uca elle doğrulama (giriş, sayfa yenilemede oturum, ekleme, doğrulama hataları, çıkış, mobil/masaüstü). Otomatik e2e: teknik borç 17. |
| AC-16 | PROJECT_STATUS ve CHANGELOG güncel | ✅ | 2026-11-11 |
| AC-17 | Yalnızca allow-list'teki endpoint'ler anonim | ✅ | `EndpointSecurityTests.Only_allow_listed_endpoints_are_anonymous` |
| AC-18 | Hesap 5 hatalı denemede kilitlenir, süre dolunca açılır | ✅ | `BruteForceProtectionTests` |
| AC-19 | Sahte, değiştirilmiş, süresi dolmuş ve `alg=none` token'lar reddedilir | ✅ | `AccessTokenValidationTests` (6) |
| AC-20 | Ajans kaydı: Owner oluşturulur ve giriş yapabilir; hata durumunda ajans geri alınır; kayıt kapalıyken 404 | ✅ | `AgencyRegistrationTests` |
| AC-21 | Client → Project → Website CRUD, sayfalama (≤100), arama ve filtre; alt kaydı olan üst kayıt silinemez (409) | ✅ | `PortfolioLifecycleTests` |
| AC-22 | Rol matrisi (Viewer/Member/Admin/Owner) | ✅ | `RoleAuthorizationTests` (16 kombinasyon + anonim) |
| AC-23 | Güvensiz website URL'leri (localhost, iç IP, metadata, özel port, kimlik bilgisi, iç alan adları) reddedilir | ✅ | `WebsiteUrlPolicyTests` (30), `InputValidationTests` |
| AC-24 | Bozuk JSON ve hatalı query parametreleri 400 döner | ✅ | `InputValidationTests` |
| AC-25 | Modül sınırları: modüller birbirine yalnızca Contracts üzerinden erişir; iç tipler internal | ✅ | `LayeringTests` (modül başına) |

## Sprint 2 (V1 çekirdeği)

| # | Kriter | Durum | Kanıt |
|---|---|---|---|
| AC-S2-1 | İç ağ, loopback, metadata ve IPv6'ya gömülü IPv4 adreslerine bağlantı kurulmaz | ✅ | `PublicInternetAddressPolicyTests` (36) + mutasyon kontrolü |
| AC-S2-2 | Herkese açık bir siteden iç adrese yönlendirme engellenir; yönlendirme döngüsü sınırlıdır | ✅ | `SafeHttpClientTests` (yerel HTTP sunucusu) |
| AC-S2-3 | Zaman aşımı, DNS hatası, reddedilen bağlantı ve izinsiz port doğru sınıflanır | ✅ | `SafeHttpClientTests` |
| AC-S2-4 | Site 2 ardışık hatada "erişilemiyor" olur; tek hata alarm üretmez | ✅ | `MonitoringDomainTests`, `MonitoringFlowTests` |
| AC-S2-5 | Kesintide olası neden ve çözüm önerisi kaydedilir; e-posta Sahip/Yöneticilere gider | ✅ | `MonitoringFlowTests` (503 → "uygulama havuzu", `.eml` alıcısı) |
| AC-S2-6 | Düzelmede kesinti kapanır, aksiyon otomatik çözülür, düzelme e-postası gider | ✅ | `MonitoringFlowTests` |
| AC-S2-7 | SSL bitişi (7/30 gün), geçersiz sertifika, eski TLS ve HTTPS yokluğu aksiyon üretir | ✅ | `MonitoringDomainTests` + canlı (TLS 1.3, 42 gün) |
| AC-S2-8 | Eksik güvenlik başlıkları aksiyon üretir; mevcut başlıklar üretmez | ✅ | `MonitoringDomainTests`, `MonitoringFlowTests`, canlı (10 aksiyon) |
| AC-S2-9 | Aksiyonlar en kritik önce sıralanır; başka ajans göremez ve değiştiremez | ✅ | `MonitoringApiTests` |
| AC-S2-10 | İzleme verisi ajanslar arasında izole; check-now yetki ister | ✅ | `MonitoringApiTests`, `MonitoringFlowTests` |
| AC-S2-11 | Panel: Uptime (grafik dahil), Aksiyon Merkezi, canlı genel bakış; masaüstü ve mobil | ✅ | Tarayıcıda doğrulandı (1440 px, 375 px) |
| AC-S2-12 | Modüller dış istek için yalnızca SafeHttpClient'ı kullanır | ✅ | `Modules_never_call_urls_without_the_ssrf_safe_client` |
| AC-S2-13 | Production e-posta gönderimi (SMTP) | ⏳ | SMTP bilgisi bekleniyor (P-11) |

## V2 (SEO, İçerik, Performans)

| # | Kriter | Durum | Kanıt |
|---|---|---|---|
| AC-V2-1 | Tarayıcı yalnızca sitenin kendi host'unda kalır; robots.txt yasaklarına uyar; başka host, dosya ve çapa bağlantılarını izlemez | ✅ | `SeoCrawlFlowTests`, `PageAnalyzerTests`, `RobotsTxtTests`; mutasyon kontrolü |
| AC-V2-2 | Taramada yönlendirme ile iç adrese kaçış engellenir | ✅ | `Crawler_never_leaves_the_allowed_address_space` |
| AC-V2-3 | Sitemap okunur (index dahil); DTD/dış entity içeren XML reddedilir | ✅ | `SitemapReaderTests` |
| AC-V2-4 | Title, meta description, H1, başlık hiyerarşisi, canonical, noindex, lang, viewport, OG, schema.org, alt metni, kırık iç bağlantı, robots ve sitemap kuralları doğru çalışır | ✅ | `SeoRulesTests`, `SeoCrawlFlowTests` (bilinen 8 sorun birebir) |
| AC-V2-5 | Zayıf ve birebir kopya içerik bulunur; noindex sayfalar değerlendirilmez | ✅ | `SeoRulesTests`, `PageAnalyzerTests` |
| AC-V2-6 | SEO/içerik skoru belgelenen formülle hesaplanır ve 0–100 aralığındadır | ✅ | `Score_follows_the_documented_formula`, `Score_never_goes_below_zero` |
| AC-V2-7 | Bulgular Aksiyon Merkezi'ne `seo`/`content`/`performance` kaynağıyla düşer; ana sayfası açılmayan sitede aksiyonlar kapanmaz | ✅ | `SeoCrawlFlowTests` |
| AC-V2-8 | SEO ve performans verisi ajanslar arasında izole; tetikleme editör ister; anonim 401 | ✅ | `SeoAndPerformanceApiTests` |
| AC-V2-9 | PageSpeed yanıtından skor, laboratuvar ve gerçek kullanıcı metrikleri, fırsatlar doğru okunur | ✅ | `PageSpeedParsingTests` (örnek yanıt) |
| AC-V2-10 | Core Web Vitals eşikleri ve bulgu kuralları web.dev ile uyumlu; gerçek kullanıcı verisi önceliklidir | ✅ | `PerformanceRulesTests`, web `performance.page.spec` |
| AC-V2-11 | PageSpeed kota hatasında sahte veri üretilmez; test ertelenir ve panelde nedeni görünür | ✅ | `PerformanceSiteTests`; canlı (429 → panelde "kota doldu") |
| AC-V2-12 | Gerçek bir sitenin PageSpeed ölçümü panelde görünür | ⏳ | API anahtarı bekleniyor (P-13) |
| AC-V2-13 | Panel: SEO, İçerik, Performans sayfaları; genel sağlık, CWV ve Teknik SEO kartları gerçek veriyle | ✅ | Tarayıcıda gerçek veriyle doğrulandı (2 site, 51 sayfa) |

## Sprint 3 + V3–V6
| ID | Kriter | Durum | Kanıt |
|---|---|---|---|
| AC-S3-1 | Yönetici e-postayla davet eder; davetli hesap oluşturur veya mevcut hesabıyla katılır; belirteç tek kullanımlık ve loglara düşmez | ✅ | MembersAndMfaTests + canlı davet |
| AC-S3-2 | Rol/pasifleştirme kuralları (kendisi, sahip, son sahip) uygulanır; değişiklik oturumları kapatır | ✅ | MembersAndMfaTests, MembershipPolicyTests |
| AC-S3-3 | MFA: kurulum, giriş, kurtarma kodu, tekrar oynatma ve kilitleme | ✅ | TotpTests (RFC vektörleri), MembersAndMfaTests |
| AC-S3-4 | Teams/Telegram kanalı eklenir, test mesajı gider, kesinti bildirimleri kanala düşer | 🟡 | Kod ve testler ✅ · gerçek webhook ile denenmedi |
| AC-S3-5 | Alan adı bitişi, nameserver değişikliği, SPF/DMARC/MX bulguları Aksiyon Merkezi'ne düşer | ✅ | DomainCheckFlowTests + canlı RDAP/DNS |
| AC-S3-6 | Worker'ın ağı koptuğunda sitelere yanlış "kesinti" yazılmaz | ✅ | CanaryTests |
| AC-S3-7 | CI her push'ta backend + web testlerini çalıştırır | 🟡 | İş akışı yazıldı, çalıştırılmadı |
| AC-V3-1 | Sahipliği doğrulanmamış siteye doğrulama dosyası dışında istek gitmez | ✅ | SecurityFlowTests |
| AC-V3-2 | Açık .git/.env, dizin listeleme, eski PHP/WordPress, kullanıcı listesi bulunur; soft-404 yanlış alarm üretmez | ✅ | SecurityRulesTests, SecurityFlowTests |
| AC-V3-3 | Yeni script kaynağı uyarı üretir, onaylanınca kapanır; doğrulama kaldırılınca tarama durur | ✅ | SecurityFlowTests |
| AC-V4-1 | Yönetici Google hesabını bağlar, GA4/SC mülkü seçer, veriler günlük toplanır ve görünür | 🟡 | Sahte Google ile uçtan uca ✅ · gerçek OAuth istemcisi bekleniyor (P-14) |
| AC-V4-2 | Clarity metrikleri görünür, ısı haritasına bağlantı verilir | 🟡 | Ayrıştırıcı + API testi ✅ · gerçek anahtarla denenmedi |
| AC-V5-1 | Yönetici raporu JSON/Excel/yazdırma ile alınır ve e-postayla gönderilir; haftalık gönderim açılabilir | ✅ | InsightsApiTests, InsightsTests, canlı rapor |
| AC-V5-2 | AI Danışmanı onaysız veri göndermez; her öneride neden, dayanak veri, çözüm, tahmini iş ve güven seviyesi var; hata → kural tabanlı | ✅ kod · 🟡 Claude canlı | InsightsApiTests (sahte AI) |
| AC-V6-1 | Görev atama, son tarih, geçmiş, yorum, süre ve maliyet; proje bazında özet; aksiyondan göreve | ✅ | TasksApiTests, WorkItemTests, canlı akış |
| AC-V6-2 | Başka ajansın görevleri/siteleri görülemez ve bağlanamaz | ✅ | TasksApiTests |

## F1 – CRM (2026-11-18)
| ID | Kriter | Durum | Kanıt |
|---|---|---|---|
| AC-F1-1 | Aday eklenir, düzenlenir; kapatma yalnızca dönüştür/kaybet eylemleriyle olur; kaybedilen aday nedeniyle kaydedilir ve yeniden açılabilir | ✅ | CrmApiTests (Lost_leads…, Viewers…), CrmDomainTests; canlı (panelde aday ekleme) |
| AC-F1-2 | Aday tek adımda müşteriye dönüşür: yeni veya mevcut müşteri, birincil ilgili kişi, isteğe bağlı fırsat; adayın aktivite geçmişi müşteriye taşınır | ✅ | CrmApiTests (Converting…); canlı (aday → müşteri kartı) |
| AC-F1-3 | Huni: fırsat sürükle-bırakla aşama değiştirir, olasılık ve ağırlıklı tahmin güncellenir; kazanıldı/kaybedildi (neden zorunlu) aylık sonuçlara ve kazanma oranına yansır; aşama değişiklikleri geçmişe yazılır | ✅ | CrmApiTests (Pipeline…), CrmDomainTests; canlı sürükle-bırak (%10 → %25) |
| AC-F1-4 | Tutarlar para birimi bazında gösterilir, farklı para birimleri toplanmaz | ✅ | CrmApiTests, CrmDomainTests, crm-api.spec |
| AC-F1-5 | Aktiviteler planlanır, geciken/bugün/yaklaşan görünümlerde listelenir, tamamlanır; yerel saat doğru saklanır | ✅ | CrmApiTests (Activities…), crm-api.spec; canlı (gecikmiş arama → tamamlandı) |
| AC-F1-6 | Müşteri başına tek birincil kişi; kişi silinince aktiviteler korunur | ✅ | CrmApiTests (Contacts…) |
| AC-F1-7 | Müşteri 360° kartı: kişiler, fırsatlar, planlı aktiviteler, geçmiş, projeler/siteler ve açık aksiyon sayıları | ✅ | CrmApiTests (Client_overview…); canlı |
| AC-F1-8 | Başka ajansın CRM kayıtları görülemez, değiştirilemez, kendi kayıtlarına bağlanamaz; izleyici yazamaz, üye silemez | ✅ | CrmApiTests (Another_agency…, Viewers…) |
| AC-F1-9 | CRM geçmişi olan müşteri silinemez (arşivlenir) | ✅ | CrmApiTests (Pipeline… → 409) |

## F2 – Katalog + Teklif (2026-11-18)
| ID | Kriter | Durum | Kanıt |
|---|---|---|---|
| AC-F2-1 | Katalogda ürün/hizmet (birim, KDV hariç fiyat, KDV, aylık/yıllık) tutulur; teklifte kullanılmış ürün silinemez, pasif yapılır | ✅ | SalesApiTests; canlı (bakım ürünü) |
| AC-F2-2 | Teklif numarası `TKL-YYYY-0001` biçiminde, ajans ve yıl bazında sıralı ve eşzamanlı isteklerde tekil; ön ek ayarlardan değişir | ✅ | SalesApiTests (Concurrent…, Settings…); canlı TKL-2026-0001 |
| AC-F2-3 | Satır iskontosu, genel iskonto, satır bazında KDV ve KDV dökümü doğru; ekrandaki canlı toplam sunucuyla aynı | ✅ | QuoteTests, sales-api.spec; canlı (₺67.800) |
| AC-F2-4 | Teklif e-postayla gönderilir (veya yalnızca gönderildi işaretlenir); e-posta içeriği güvenli biçimde kodlanır | ✅ | SalesApiTests, QuoteTests (HTML-encode); canlı .eml |
| AC-F2-5 | Gönderilmiş teklif düzenlenemez; revizyon aynı numarada `-R1` açar, eski sürüm gizlenir; revizyon taslağı silinince eski durum döner | ✅ | QuoteTests, SalesApiTests (Revisions…) |
| AC-F2-6 | Teklif fırsata bağlanır: gönderimde fırsat "Teklif" aşaması ve tutarı, kabulde "Kazanıldı"; kararlar satış geçmişinde | ✅ | SalesApiTests (Quote_lifecycle…); canlı (müşteri kartı) |
| AC-F2-7 | Teklif yazdırılabilir/PDF olarak kaydedilebilir | 🟡 | Belge görünümü ve yazdırma CSS'i var; tarayıcı yazdırma penceresi otomasyonla denenmedi |
| AC-F2-8 | Başka ajansın teklif/müşteri/fırsat/ürünü görülemez ve bağlanamaz; izleyici yazamaz | ✅ | SalesApiTests (Another_agency…) |

## F3 – Fatura + cari + kasa (2026-11-18)
| ID | Kriter | Durum | Kanıt |
|---|---|---|---|
| AC-F3-1 | Fatura taslak olarak hazırlanır; kesilince `FTR-YYYY-000001` biçiminde ajans + yıl bazında **boşluksuz** numara alır; eşzamanlı kesmede numaralar ardışık | ✅ | FinanceApiTests (Invoice_lifecycle…, Concurrent_issues…); canlı FTR-2026-000001 |
| AC-F3-2 | Kesilen fatura düzenlenemez/silinemez; yönetici iptal edebilir (numara korunur, bakiyeden düşer); tahsilatı veya iadesi olan fatura iptal edilemez | ✅ | FinanceApiTests, FinanceDomainTests |
| AC-F3-3 | Kabul edilmiş tekliften fatura taslağı oluşur (satırlar, iskonto, para birimi, teklif bağlantısı); kabul edilmemiş tekliften oluşmaz | ✅ | FinanceApiTests (Accepted_quotes…); canlı TKL-2026-0001 → FTR-2026-000001 (₺67.800) |
| AC-F3-4 | İade faturası orijinale bağlanır, `IAD-…` numarası alır, açık tutarı düşürür; toplam iade orijinali aşamaz; iade iptali orijinali geri açar | ✅ | FinanceApiTests (Returns…) |
| AC-F3-5 | Kısmi tahsilat makbuz numarası (`TAH-…`) alır, bir veya birden çok faturaya dağıtılır; açık tutar aşılamaz; dağıtılmayan kısım avans olarak cariye yansır; iptal dağıtımı geri alır | ✅ | FinanceApiTests, FinanceDomainTests, finance-api.spec (otomatik dağıtım); canlı TAH-2026-000001 |
| AC-F3-6 | Cari ekstre ve bakiyeler para birimi bazında, yürüyen bakiyeyle doğru | ✅ | FinanceApiTests, FinanceDomainTests (BuildStatement); canlı (₺67.800 − ₺30.000 = ₺37.800) |
| AC-F3-7 | Kasa/banka hesapları: bakiye = açılış + giriş − çıkış; virman yalnızca aynı para biriminde; hareketi olan hesap silinemez | ✅ | FinanceApiTests (Expenses_suppliers_accounts…); canlı (₺5.000 + ₺30.000 − ₺1.200) |
| AC-F3-8 | Gider: kategori, tedarikçi, KDV; "şimdi ödendi" hesaptan düşer; ödenmiş gider silinemez; tedarikçi ekstresi borcu gösterir | ✅ | FinanceApiTests, FinanceDomainTests; canlı (₺1.200 gider) |
| AC-F3-9 | Yaşlandırma (vadesi gelmemiş / 1–30 / 31–60 / 61–90 / 90+) alacak ve borç için doğru; vadesi geçmiş faturalar listelenir | ✅ | FinanceApiTests, FinanceDomainTests (Aging theory); canlı |
| AC-F3-10 | Dövizli belgede belge tarihinden önceki TCMB bülteni önerilir, elle değiştirilebilir; kur yoksa kayıt reddedilir; TL karşılığı belge kuruyla | ✅ | FinanceApiTests (Foreign_currency…), FinanceDomainTests (parser, XXE) · ⚠️ gerçek TCMB çağrısı Worker'da canlı denenmedi |
| AC-F3-11 | Muhasebeci için Excel (faturalar, tahsilat/ödemeler, giderler, cari bakiyeler) | ✅ | FinanceApiTests (4 sayfa) · tarayıcıdan indirme denenmedi |
| AC-F3-12 | Başka ajansın belgeleri görülemez/kullanılamaz; izleyici finans verisini göremez | ✅ | FinanceApiTests (Another_agency…) |
| AC-F3-13 | Fatura ve makbuz yazdırılabilir | 🟡 | Belge görünümü + yazdırma CSS'i; yazdırma penceresi denenmedi |

## F4 – Otomasyon (2026-11-19)
| ID | Kriter | Durum | Kanıt |
|---|---|---|---|
| AC-F4-1 | Elle veya kabul edilmiş teklifin aylık/yıllık kalemlerinden abonelik oluşturulur; dönem tutarı canlı hesaplanır | ✅ | AutomationApiTests (Accepted_quotes…), AutomationTests; canlı (TKL-2026-0001 → aylık abonelik 01.12.2026, ₺3.000/dönem; elle yıllık hosting ₺7.200) |
| AC-F4-2 | Her dönemin faturası bir kez oluşur; abonelik bazında taslak veya otomatik kesim; açıklamada dönem; kaçırılan dönemler tamamlanır | ✅ | AutomationApiTests (A_monthly…, The_daily_run…); canlı "Şimdi faturala" → taslak, dönem 19.11.2026 – 18.11.2027 |
| AC-F4-3 | Dönemler başlangıç tarihine göre (ay sonu kayması yok); bitiş son dönemi keser; duraklatma kaçırılan dönemleri atlar; ilk faturadan sonra başlangıç/dönem/para birimi değişmez | ✅ | AutomationTests, AutomationApiTests (Paused…) |
| AC-F4-4 | Müşteriye hatırlatma: vadeden 3 gün önce, vade, 7 ve 30 gün gecikme; her kademe bir kez; ayarla açılır, müşteri bazında kapatılır; banka bilgisi eklenir | ✅ | AutomationApiTests (Reminders…), AutomationTests (kademe teorisi, e-posta kodlama) · ⚠️ gerçek SMTP ile denenmedi |
| AC-F4-5 | Sahip/yöneticilere günlük gecikme özeti | ✅ | AutomationApiTests; canlı (yerel .eml) |
| AC-F4-6 | CRM görevleri: 7 gün geciken fatura, 3 gün içinde süresi dolacak teklif, 30 gün içinde biten abonelik; tekrar oluşmaz | ✅ | AutomationApiTests |
| AC-F4-7 | Otomasyon her gün 08:00'den sonra ajans başına bir kez çalışır; yönetici elle tetikleyebilir; özet panelde görünür | ✅ (API ile) · ⚠️ Worker zamanlayıcısı canlıda çalıştırılmadı | AutomationApiTests; canlı "Şimdi çalıştır" |

## Akış Stüdyosu – 1. aşama (2026-11-22, ADR-044)
| ID | Kriter | Durum | Kanıt |
|---|---|---|---|
| AC-AS-1 | Yönetici kod yazmadan akış kurar: tetikleyici (5 olay, günlük/haftalık/aylık zamanlama, elle), isteğe bağlı koşullar (tümü/herhangi biri), 1–10 eylem; üye ve izleyici erişemez | ✅ | AutomationApiTests (Only_admins…); canlı (şablondan akış + koşul) |
| AC-AS-2 | Hatalı tanım kaydedilmez; hangi alanın neden hatalı olduğu Türkçe gösterilir (bilinmeyen alan, yanlış işleç, sayı olmayan değer, müşteri gerektiren eylem, ayrılmış üye) | ✅ | DefinitionValidatorTests, AutomationApiTests |
| AC-AS-3 | Metinlere olay bilgisi `{{alan}}` ile eklenir; seçimli alanlar Türkçe etiketle, sayılar Türkçe biçimle yazılır | ✅ | ConditionAndTemplateTests; canlı (görev başlığı "Selin Akış Deneme ile iletişime geç") |
| AC-AS-4 | Test et: taslak örnek verilerle denenir, koşul sonuçları ve eylem önizlemesi görünür; hiçbir şey gönderilmez/oluşturulmaz | ✅ | AutomationApiTests (A_failed_step…); canlı |
| AC-AS-5 | Yayınla değişmez sürüm oluşturur; düzenlemeler yeniden yayınlanana kadar çalışan sürümü etkilemez; liste "yayınlanmamış değişiklik" gösterir | ✅ | AutomationApiTests (A_published_lead…) |
| AC-AS-6 | Aday eklenince, teklif kabul edilince, görev tamamlanınca, site çöküp düzelince ilgili yayındaki akış çalışır; koşul sağlanmazsa eylem yapılmaz | ✅ | AutomationApiTests, MonitoringFlowTests (olay kuyruğu); canlı (aday → görev, gerçek Worker) |
| AC-AS-7 | Eylemler: Teams/Telegram, ekibe e-posta, görev (atama e-postasıyla, olaydaki siteye bağlı), CRM takip görevi | ✅ (e-posta, görev, CRM) · ⚠️ sohbet kanalı canlıda denenmedi | AutomationApiTests |
| AC-AS-8 | Zamanlanmış akış Türkiye saatine göre çalışır; sıradaki çalışma görünür; Worker kapalıyken kaçırılanlar tek kez telafi edilir | ✅ | ScheduleCalculatorTests, AutomationApiTests (Manual_and_scheduled…) |
| AC-AS-9 | Her çalışma geçmişte görünür: tetikleyici, sürüm, durum, adım sonuçları, olay verisi; hata veren adımdan sonrakiler atlanır | ✅ | AutomationApiTests; canlı ("Başarılı · Yeni aday eklendi · sürüm 1") |
| AC-AS-10 | Aynı olay bir akışı bir kez çalıştırır; akış saatte en fazla 30 kez çalışır; ajanslar birbirinin akışını göremez/tetikleyemez | ✅ | AutomationApiTests (Workflows_and_events…, sınır testi) |
| AC-AS-11 | Hazır şablonlar (site çökmesi, teklif kabulü, yeni aday, haftalık hatırlatma) geçerli ve düzenlenebilir | ✅ | DefinitionValidatorTests (Every_built_in_template…); canlı |

## Akış Stüdyosu – 2. aşama (2026-11-22, ADR-045)
| ID | Kriter | Durum | Kanıt |
|---|---|---|---|
| AC-AS-12 | "Bekle" adımı akışı belirtilen süre durdurur; süre dolunca kalan adımlar çalışır; Worker yeniden başlasa da kaldığı yerden devam eder | ✅ | FlowControlApiTests (Unpaid_invoice…); canlı (1 dakika bekleme, gerçek Worker) |
| AC-AS-13 | Beklemeden sonra fatura verileri güncel okunur: ödenen fatura "Hayır", ödenmeyen "Evet" yoluna gider | ✅ | FlowControlApiTests (Unpaid_invoice_flow…) |
| AC-AS-14 | Koşullu dal soruya göre "Evet" veya "Hayır" yolunu çalıştırır; dal içinde dal, koşulsuz dal, boş dal ve 30'dan fazla adım kaydedilmez | ✅ | FlowControlTests; canlı (dal → Evet → e-posta) |
| AC-AS-15 | "Onay iste" akışı durdurur, onaycılara e-posta gönderir; "Onaylarım"da yalnızca yetkili kişi onaylar/reddeder; onaylanınca devam eder, reddedilince veya süre dolunca durur; karar bir kez verilir | ✅ | FlowControlApiTests (Approval_pauses…); canlı (onay → görev "… onayladı") |
| AC-AS-16 | Onay istekleri ajans dışına ve ilgisiz üyelere görünmez; izleyici onaycı seçilemez | ✅ | FlowControlApiTests |
| AC-AS-17 | Duraklamış çalıştırma, akış kapatılırsa devam etmez ("Durduruldu") | ✅ | FlowControlApiTests (A_run_paused…) |
| AC-AS-18 | Webhook tetikleyicisi yalnızca doğru anahtarla kabul edilir; bilinmeyen/yanlış → 404, kapalı → 409, JSON nesnesi değil → 400, 16 KB üstü → 413; yalnızca tanımlı alanlar alınır; aynı `Idempotency-Key` bir kez kuyruğa girer; anahtar yenilenince eski geçersiz | ✅ (testle) · ⚠️ canlıda dış sistemden denenmedi | FlowControlApiTests (Webhook_trigger…) |
| AC-AS-20 | (3. aşama, ADR-046) Yönetici müşteri/proje/görev için özel alan ekler, düzenler, siler; anahtar etiketten üretilir ve değişmez; üye ekleyemez | ✅ | CustomizationApiTests, CustomizationTests; canlı ("Sektör" seçim listesi) |
| AC-AS-21 | Özel alan değerleri türüne göre doğrulanır (zorunlu, seçenek, sayı, tarih); izleyici okur ama yazamaz; başka ajansın kaydı 404 | ✅ | CustomizationApiTests; canlı (müşteri kartında "Sektör = Turizm") |
| AC-AS-22 | Herkese açık form oturumsuz açılır ve doldurulur; hatalar soru altında Türkçe; kapalı form/yanlış bağlantı 404; bağlantı yenilenince eskisi çalışmaz | ✅ | CustomizationApiTests; canlı (boş gönderim hataları, başarılı gönderim) |
| AC-AS-23 | Form başvurusu listelenir ve istenirse CRM adayı açar (cevaplar notta) | ✅ | CustomizationApiTests; canlı ("Canlı Form Ziyaretçisi" adayı, kaynak Web sitesi) |
| AC-AS-24 | Spam korumaları: bal küpü, form başına saatlik sınır (429), IP başına dakikalık sınır, 32 KB; IP yalnızca özet olarak saklanır | ✅ (testle) · IP sınırı yapılandırmayla | CustomizationApiTests, CustomizationTests; canlıda IpHash 64 karakter |
| AC-AS-25 | Kayıtlı görünüm kişiseldir; yalnızca yönetici paylaşır; paylaşılanı yalnızca sahibi/yönetici siler | ✅ | CustomizationApiTests; canlı (Görevler: "Benim işlerim") |
| AC-AS-26 | Akış "Form gönderildi" ile yalnızca seçilen formdan başlar, cevapları kullanır; görev özel alanı koşulda ve metinde kullanılabilir | ✅ (testle) · ⚠️ canlıda form tetikleyicili akış kurulmadı | CustomizationApiTests (Workflows_use_form_answers…) |
| AC-AS-27 | (4. aşama, ADR-047) Akış tuvalde Başlangıç → adımlar → Bitiş olarak, dallar Evet/Hayır sütunlarıyla çizilir; Liste/Tuval geçişi tanımı değiştirmez | ✅ | canlı (Ödenmeyen fatura şablonu) |
| AC-AS-28 | Adımlar sürükle-bırakla sıralanır ve ana akış ile yollar arasında taşınır; paletten sürükleyerek veya "+" ile eklenir | ✅ | flow-ops.spec (taşıma/ekleme kuralları); canlıda 6 senaryo (yol→yol, ana→yol, palet→yol, palet→ana, yol→ana, "+") |
| AC-AS-29 | Kural dışı bırakmalar reddedilir: dal içine dal, liste başına 10, toplam 30; kullanıcıya Türkçe uyarı | ✅ | flow-ops.spec; canlı (dal → Hayır yolu: uyarı) |
| AC-AS-30 | Adıma tıklayınca ayarları yan panelde düzenlenir; sunucu hataları ilgili düğümde işaretlenir | ✅ | canlı (boş webhook adresi → "! hata" ve panelde mesaj) |
| AC-AS-31 | Şablon galerisi kategori ve arama ile süzülür, her şablonun akış önizlemesi görünür; tüm şablonlar geçerli | ✅ | DefinitionValidatorTests, flow-ops.spec (galeri), AutomationApiTests (8 şablon, 4 kategori); canlı |
| AC-AS-19 | Giden webhook yalnızca genel HTTPS adreslerine gider (yerel/özel IP, localhost, port, kullanıcı bilgisi reddedilir) ve HMAC-SHA256 ile imzalanır | ✅ (doğrulama, imza) · ⚠️ gerçek dış alıcıya gönderim canlıda denenmedi | FlowControlTests, FlowControlApiTests (Outgoing_webhooks…) |

## Ayarlar (2026-11-24, ADR-048)
| ID | Kriter | Durum | Kanıt |
|---|---|---|---|
| AC-ST-1 | Sahip/Yönetici ajans ayarlarını sayfadan değiştirir; üye 403; yalnızca değişenler kaydedilir; "Varsayılana dön" ayarı siler | ✅ | SettingsApiTests, settings-api.spec; canlı |
| AC-ST-2 | Değerler türüne ve sınırlara göre doğrulanır (tam sayı aralığı, seçenek, #RRGGBB); hata alan altında Türkçe gösterilir; bilinmeyen ve platform anahtarı reddedilir | ✅ | SettingsTests, SettingsApiTests; canlı ("0 ile 23 arasında olmalı") |
| AC-ST-3 | Bir ajansın ayarı başka ajansı etkilemez | ✅ | SettingsApiTests (Agency_admins…) |
| AC-ST-4 | Ana renk ve varsayılan tema tüm üyelere uygulanır; üyenin kendi tema seçimi önceliklidir | ✅ | SettingsApiTests, theme.service.spec; canlı (renk) · ⚠️ tema varsayılanı canlıda denenmedi |
| AC-ST-5 | Yalnızca `Platform:AdminEmails` listesindeki kullanıcı platform ayarlarını görür/değiştirir; diğerleri 403; "Platform" sekmesi yalnızca ona görünür | ✅ | SettingsApiTests (Only_configured_platform_admins…); canlı |
| AC-ST-6 | Platform varsayılanı ve alt/üst sınırı ajanslara yansır; ajans sınırın dışına çıkamaz; geçersiz sınır/varsayılan 400 | ✅ | SettingsTests, SettingsApiTests; canlı (varsayılan 200, aralık 30–300; temizleyince 365 ve 30–730) |
| AC-ST-7 | Ayarlar davranışı gerçekten değiştirir: form başvuru sınırı, akış saatlik sınırı (appsettings değerinin önünde) | ✅ | SettingsApiTests (Settings_change_how_forms…) |
| AC-ST-8 | Finans otomasyonunun günlük saati ve uyarı günleri ajans ayarından okunur | ✅ (kod; mevcut Finans otomasyon testleri varsayılanla geçiyor) · ⚠️ ayarlanmış saatle canlı/entegrasyon testi yok | FinanceAutomation / zamanlayıcı |
| AC-ST-9 | Akış olayı ve çalışma geçmişi saklama süreleri platform ayarından okunur | ✅ (kod) · ⚠️ temizlik ayarlı süreyle test edilmedi | AutomationScheduler.CleanupAsync |

## Form güvenliği, dosyalar ve ayar geçmişi (2026-12-01, ADR-052)
| ID | Kriter | Durum | Kanıt |
|---|---|---|---|
| AC-FM-1 | Platformda reCAPTCHA anahtarları varsa herkese açık form CAPTCHA ister; eksik/yanlış yanıt reddedilir, servis yoksa 503; ajans Ayarlar'dan kapatabilir; anahtar yoksa istenmez | ✅ (sahte doğrulayıcıyla) · ⚠️ gerçek Google anahtarıyla canlı denenmedi (anahtarı kullanıcı tanımlayacak) | PublicFormCaptchaTests, RecaptchaVerifierTests |
| AC-FM-2 | Form `/f/<token>?embed=1` ile iframe içinde sade görünür ve yüksekliğini üst sayfaya bildirir; editör iframe ve düğme kodunu verir | ✅ (sade görünüm canlı, kod testli) · ⚠️ IIS `web.config` başlıkları canlı denenmedi | customization-api.spec; canlı (embed) |
| AC-FM-3 | Formda "Dosya" sorusu: ziyaretçi PDF/resim/Word/Excel yükler (≤ 5 MB), tür içerikten doğrulanır, HTML/yalan söyleyen ad reddedilir, başvuruya eklenir, yönetici indirir, başka ajans göremez, form silinince dosya da silinir | ✅ | FormFilesAndLogoTests, FileSnifferTests; canlı (yükleme, gönderme, yönetici listesinde indirme düğmesi, silme) · ⚠️ indirme düğmesinin dosya kaydı canlıda tıklanmadı |
| AC-FM-4 | Ajans logosu (PNG/JPG ≤ 512 KB, SVG yok) yalnızca yönetici tarafından yüklenir ve herkese açık form sayfasında görünür; ajanslar arası sızmaz | ✅ | FormFilesAndLogoTests; canlı |
| AC-FM-5 | Ayar ve logo değişiklikleri geçmişte kim/ne zaman/eski→yeni olarak görünür (yalnızca yönetici, yalnız kendi ajansı); değişmeyen değer yazılmaz | ✅ | FormFilesAndLogoTests (Setting_and_logo_changes…), settings-api.spec; canlı |

## Saat dilimi (2026-11-24, ADR-049)
| ID | Kriter | Durum | Kanıt |
|---|---|---|---|
| AC-TZ-1 | Ajans saat dilimini Ayarlar'dan seçer; geçersiz/bilinmeyen dilim reddedilir; varsayılan Türkiye | ✅ | SettingsApiTests (The_time_zone_setting…), TimeZoneTests; canlı |
| AC-TZ-2 | Yerel saat doğru UTC anına çevrilir; yaz saati boşluğu ve çakışması güvenle ele alınır | ✅ | TimeZoneTests (Berlin, New York) |
| AC-TZ-3 | Zamanlanmış akış yerel saatte çalışır ve yaz saati geçişinde yerel saati korur; yayınlama yeni dilimle planlar | ✅ | TimeZoneTests, SettingsApiTests; canlı (Pazartesi 09:00 = 06:00 UTC Türkiye, 14:00 UTC New York) |
| AC-TZ-4 | Dilim değişince zamanlanmış akışlar yeniden planlanır (saat aynı, an kayar), geri dönüşte de | ✅ | SettingsApiTests; canlı (Türkiye → New York → Türkiye, Worker'ın periyodik turuyla) |
| AC-TZ-5 | Haftalık rapor ajansın yerel Pazartesi 08:00–12:00'sinde gönderilir | ✅ | TimeZoneTests (5 durum) |
| AC-TZ-6 | Finans günlük otomasyonu ajansın yerel gününü/saatini ve görev saatini kullanır | ✅ (kod, varsayılanla mevcut testler geçiyor) · ⚠️ başka dilimle Worker'da denenmedi | FinanceAutomation / zamanlayıcı |
| AC-TZ-7 | Web "bugün", tarih/saat gösterimi ve zamanlama ipucu ajansın diliminde görünür | ✅ | region.spec; canlı ("30.11.2026 09:00", "New York saati") |

## F5 – e-Fatura / e-Arşiv (2026-11-19, simülatörle)
| ID | Kriter | Durum | Kanıt |
|---|---|---|---|
| AC-F5-1 | Ajans kendi entegratör hesabını bağlar; şifre şifreli saklanır, asla geri dönmez; ayarları yalnızca yönetici değiştirir; eksikler listelenir | ✅ | EDocumentApiTests (Settings…); canlı (yanıtta yalnızca `hasSecret`) |
| AC-F5-2 | Kesilmiş fatura e-belge olarak kuyruğa alınır; taslak/eksik ayar reddedilir; ikinci kez alınamaz; istenirse kesilince otomatik | ✅ | EDocumentApiTests; canlı (FTR-2026-000001 → Gönderim sırasında, ETTN) |
| AC-F5-3 | Alıcı e-Fatura kullanıcısıysa e-Fatura (TEMEL/TİCARİ), değilse e-Arşiv; GİB biçiminde ayrı serilerde numara (`EFT2026000000001`) | ✅ | EDocumentApiTests (Registered…, Unregistered…) |
| AC-F5-4 | UBL-TR 1.2: başlık, taraflar (VKN/TCKN, kişi adı), KDV dökümü, satır iskontoları, dövizde kur, iade referansı, e-Arşiv gönderim tipi; toplamlar tutarlı; metin kaçışlı | ✅ | EInvoicingTests · ⚠️ GİB şematronuyla doğrulanmadı |
| AC-F5-5 | Gönderim, durum sorgulama (teslim/kabul/ret), geçici hatada artan bekleme, kalıcı hatada `Failed` ve aynı numarayla yeniden gönderim | ✅ | EDocumentApiTests (Integrator_errors…), EInvoicingTests |
| AC-F5-6 | Gönderilmiş e-belgesi olan fatura sistem içinde iptal edilemez; e-Arşiv entegratörde iptal edilip ardından fatura iptal edilebilir; e-Fatura iptali reddedilir | ✅ | EDocumentApiTests |
| AC-F5-7 | Gönderilen UBL XML indirilebilir (arşiv kopyası) | ✅ | EDocumentApiTests · tarayıcıdan indirme denenmedi |
| AC-F5-8 | Başka ajansın e-belgesi görülemez/kullanılamaz; izleyici göremez | ✅ | EDocumentApiTests (Sending_needs…) |
| AC-F5-9 | Gerçek entegratör üzerinden GİB'e gönderim | ⏳ | Entegratör seçimi ve test hesabı bekleniyor (P-16) |
