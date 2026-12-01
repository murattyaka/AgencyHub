# ARCHITECTURE

## 1. Bağlam
Ajansların, müşterilerine ait web sitelerini tek merkezden yönetip izlediği Multi-Tenant SaaS platformu.
Hiyerarşi: `Platform → Agency → AgencyUsers → Clients → Projects → Websites → Scans / Monitoring / Tasks / Reports`

## 2. Çalışma zamanı bileşenleri

```
 Tarayıcı (Angular SPA)
        │ HTTPS + JWT
        ▼
 ┌────────────────────┐        ┌─────────────────────────────┐
 │ AgencyHub.Api      │ enqueue│ AgencyHub.Worker            │
 │ IIS (in-process)   │───────►│ Windows Service             │
 │ REST, kısa istekler│        │ Hangfire server, uptime      │
 └─────────┬──────────┘        │ scheduler, crawler,          │
           │                   │ Playwright/Lighthouse        │
           │                   └──────────┬──────────────────┘
           ▼                              ▼
     SQL Server (modül şemaları + Hangfire şeması)      Redis (cache, dağıtık kilit)
                                          │
                              Güvenli egress (SSRF filtresi) ──► Müşteri web siteleri, Google API'leri
```

- **API asla uzun iş yapmaz.** Tarama ve analiz istekleri kuyruğa yazılır, sonuçlar ilerleme durumu ile okunur.
- **Worker IIS dışındadır** (ADR-003).

## 3. Solution yapısı (mevcut)

```
AgencyHub/
├─ src/
│  ├─ BuildingBlocks/
│  │  ├─ AgencyHub.SharedKernel      Bağımlılıksız: Entity, ITenantOwned, ITenantContext, ICurrentUser,
│  │  │                              AppException türleri, PageRequest/PagedResult
│  │  └─ AgencyHub.Infrastructure    EF Core: TenantAwareDbContext, interceptor'lar, TenantContext, DI
│  ├─ Hosts/
│  │  ├─ AgencyHub.Api               Pipeline, hata yönetimi, güvenlik, health, OpenAPI
│  │  └─ AgencyHub.Worker            Windows Service host
│  └─ Modules/
│     ├─ Agency/    AgencyHub.Modules.Agency               (henüz Contracts'a ihtiyaç yok)
│     ├─ Client/    AgencyHub.Modules.Client(.Contracts)   IClientDirectory
│     ├─ Project/   AgencyHub.Modules.Project(.Contracts)  IProjectDirectory
│     ├─ Website/   AgencyHub.Modules.Website(.Contracts)  IWebsiteDirectory, WebsiteUrlPolicy
│     ├─ Actions/   AgencyHub.Modules.Actions(.Contracts)  IFindingSink (Aksiyon Merkezi)
│     ├─ Monitoring/ AgencyHub.Modules.Monitoring           uptime, SSL, güvenlik başlıkları
│     ├─ Seo/       AgencyHub.Modules.Seo                   tarayıcı, SEO + içerik kuralları
│     ├─ Performance/ AgencyHub.Modules.Performance         PageSpeed Insights, Core Web Vitals
│     └─ Identity/
│        ├─ AgencyHub.Modules.Identity.Contracts   public: IIdentityProvisioning, AgencyRole,
│        │                                         IdentityClaimTypes, AuthorizationPolicies
│        └─ AgencyHub.Modules.Identity             internal: Domain / Application / Infrastructure
│                                                  (DbContext, migrations) / Endpoints; public: IdentityModule
├─ web/                             Angular 22 + Material (ADR-018, ADR-019)
│  └─ src/app/
│     ├─ core/api/                  DTO tipleri, ResourceApi (Clients/Projects/Websites), ProblemDetails → Türkçe mesaj
│     ├─ core/auth/                 AuthService (bellekte token, cookie ile refresh), interceptor, guard'lar
│     ├─ layout/                    Shell: yan menü (mobilde açılır), kullanıcı menüsü
│     ├─ features/                  auth (login, register), dashboard, clients, projects, websites, agency
│     └─ shared/                    PagedList, Lookup, onay dialog'u, bildirimler, etiketler, form hataları
└─ tests/
   ├─ AgencyHub.UnitTests
   ├─ AgencyHub.Api.IntegrationTests
   └─ AgencyHub.ArchitectureTests
```

### Bağımlılık kuralları (ArchitectureTests ile zorlanır)
| Proje | Bağımlı olabileceği | Bağımlı OLAMAYACAĞI |
|---|---|---|
| SharedKernel | – | EF Core, ASP.NET Core, Infrastructure, Api |
| Infrastructure | SharedKernel, EF Core | ASP.NET Core, Api, Worker |
| Modül Domain | SharedKernel | EF Core, ASP.NET Core, diğer modüller |
| Modül Application | Domain, SharedKernel, FluentValidation | diğer modüllerin iç katmanları |
| Hosts | Her şey | – |

Ek kurallar (hepsi testli):
- Her somut `DbContext`, `TenantAwareDbContext`'ten türemelidir.
- Modüller birbirine yalnızca `*.Contracts` üzerinden bağımlıdır (ADR-010).
- Modül projesindeki tipler `internal`'dır; yalnızca kompozisyon sınıfı (`XModule`) ve EF migration'ları public olabilir.
- Contracts projeleri EF Core'a ve ASP.NET Core'a bağımlı olamaz.

### Modül bağımlılıkları (yalnızca Contracts üzerinden, döngüsüz)
```
Agency  ──► Identity.Contracts (IIdentityProvisioning)
Client  ──► Project.Contracts  (silmeden önce alt kayıt kontrolü), IClientReferenceCheck uygulamaları (Crm)
Crm     ──► Client.Contracts, Project.Contracts, Website.Contracts, Actions.Contracts; Crm.Contracts'ı uygular
Sales   ──► Client.Contracts, Crm.Contracts, Identity.Contracts; Sales.Contracts'ı uygular
Finance ──► Client.Contracts, Sales.Contracts, Crm.Contracts (ICrmFollowUpWriter), Identity.Contracts (+ IActiveAgencyDirectory), Infrastructure (TrustedApiClient, Export, Email)
Agency  ──► IActiveAgencyDirectory'yi uygular (platform: aktif ajans id'leri)
Project ──► Client.Contracts   (üst kayıt var mı?), Website.Contracts (alt kayıt kontrolü)
Website ──► Project.Contracts  (üst kayıt var mı?)
Tümü    ──► Identity.Contracts (policy ve claim adları), Infrastructure, SharedKernel
```
Modüller arası referanslarda veritabanı FK'si yoktur (ADR-014). Tek veritabanı, modül başına bir şema.

### İzleme akışı (Sprint 2, ADR-022/023/024)
```
Worker: MonitoringScheduler (her 15 sn)
  ├─ dakikada bir: IWebsiteMonitoringTargets (platform) → ajans başına tenant scope → MonitoredSites ekle/güncelle/devre dışı bırak
  ├─ vadesi gelen siteler (platform; yalnızca id + zaman) → en fazla 10 paralel
  │    └─ yeni scope, SetTenant(site.AgencyId) → SiteCheckRunner
  │         ├─ SafeHttpClient.GetAsync(url)      (SSRF katman 2: IP connect anında doğrulanır)
  │         ├─ MonitoredSite.RecordCheck → Up / WentDown (2 hata) / Recovered
  │         ├─ Incident + ProbableCauseAnalyzer (neden + öneri)
  │         ├─ TlsCertificateProbe (6 saatte bir)
  │         ├─ MonitoringNotifier → IAgencyMemberDirectory (Sahip/Yönetici) → IEmailSender
  │         └─ FindingRules → IFindingSink (Actions modülü): uptime | ssl | security-headers
  └─ saatte bir: 30 günden eski CheckResults silinir
API: MonitoringQueries + ActionService yalnızca okur (tenant filtreli); check-now yalnızca NextCheckAt'i öne alır.
```
Modül bağımlılıkları (ek): Monitoring → Website.Contracts, Actions.Contracts, Identity.Contracts, Settings.Contracts (SSL uyarı eşiği), Infrastructure (Outbound, Email).

### SEO / İçerik / Performans akışı (V2, ADR-026/027)
```
Worker: SeoScheduler (30 sn tick, 5 dk'da bir hedef senkronizasyonu, en fazla 2 paralel tarama)
  └─ vadesi gelen site → tenant scope → SeoCrawlRunner
       ├─ SeoCrawler: SafeHttpClient.GetDocumentAsync (≤ 2 MB, yalnızca metin)
       │    ana sayfa → robots.txt → sitemap(ler) → BFS (aynı host, ≤ 50 sayfa, derinlik 3, 300 ms)
       ├─ PageAnalyzer (AngleSharp, betik yok) → PageFacts
       ├─ SeoRules.Evaluate → sorunlar + SEO/içerik skoru
       ├─ seo.Crawls / Pages / Issues
       └─ IFindingSink: "seo", "content"
Worker: PerformanceScheduler (günlük, sıralı, siteler arası 20 sn, 429'da 60 dk bekleme)
  └─ PerformanceTestRunner → PageSpeedClient → TrustedApiClient (yalnızca www.googleapis.com)
       ├─ mobil + masaüstü → performance.Runs
       └─ IFindingSink: "performance"
API: SeoQueries, PerformanceQueries yalnızca okur; crawl-now / run-now yalnızca bir sonraki çalışma zamanını öne alır.
```
Hedef listesi her üç zamanlayıcıda da `IWebsiteMonitoringTargets`'tan (aktif web siteleri) gelir. Modül bağımlılıkları: Seo, Performance → Website.Contracts, Actions.Contracts, Identity.Contracts, Infrastructure (Outbound).

### Kimlik doğrulama akışı (Identity)
```
login ──► AuthService ── parola doğrulama, lockout ──► üyelik seçimi
                                          │
              access token (15 dk, body) ◄┴► refresh token (cookie, 14 gün, hash'i DB'de)
refresh ─► token hash ile bul ─► daha önce kullanılmış mı? ── evet ─► aileyi iptal et, 401
                                 │ hayır
                                 └─► kullanıcı/üyelik aktif mi? ─► rotasyon (eski → Rotated) ─► yeni çift
istek ─► JwtBearer ─► TenantResolutionMiddleware (agency_id) ─► Authorization (fallback: AgencyMember)
```

### Sprint 3 + V3–V6 eklemeleri (ADR-028 … ADR-036)
- **Yeni modüller:** `Work` (görevler, yalnızca API), `Security` (V3; API + Worker motoru), `Domains` (API okuma + Worker), `Integrations` (+ `.Contracts`: `IAgencyNotifier`), `Insights` (+ `.Contracts`: `ISiteMetricsProvider`; rapor + AI), `Traffic` (V4; API + Worker). Toplam 16 modül.
- **Ters bağımlılık sözleşmeleri:** `IAgencyNameProvider` (Identity.Contracts, Agency modülü uygular), `ISiteMetricsProvider` (Insights.Contracts; Monitoring, SEO, Performance, Security, Work, Traffic uygular), `IAgencyNotifier` (Integrations.Contracts; Monitoring ve Insights kullanır), `IActionDirectory` (Actions.Contracts; Work, Security, Insights kullanır).
- **Altyapı:** `NameResolution/DnsRecordResolver`, `Outbound/WebhookClient`, `TrustedApiClient` POST, `Ai/ClaudeTextGenerator` (`IAiTextGenerator`; modüller SDK'ya veya HTTP'ye doğrudan bağlanmaz), `WebClientOptions`.
- **Worker zamanlayıcıları:** Monitoring (+ kanarya), SEO, Performance, Security (doğrulama + tarama, tek seferde bir tarama), Domains (günlük), Traffic (günlük), WeeklyReport (pazartesi). Hepsi platform düzeyinde yalnızca kimlik/zamanlama okur (`IgnoreQueryFilters` + SECURITY REVIEWED) ve işi ajansın tenant kapsamında çalıştırır.
- **Data Protection:** API ve Worker aynı uygulama adı (`AgencyHub`) ve anahtar dizini; amaçlar: TOTP sırrı, MFA challenge, kanal ayarları, Google/Clarity token'ları, OAuth state.
- **Akış – güvenlik taraması:** site senkronu → yönetici doğrulama ister → Worker DNS TXT/dosya kontrolü → doğrulandıysa tarama (ana sayfa + ~20 sabit GET) → kurallar + değişiklik izleme → `IFindingSink` (`security`) → risk skoru (security, ssl, security-headers, domain, email).
- **Akış – AI:** ReportBuilder (metrik sağlayıcıları + açık aksiyonlar) → onay + anahtar varsa Claude (yapılandırılmış JSON) → `AdvisorRun`; aksi halde kural tabanlı plan.

### CRM (F1, ADR-037 – 2026-11-18)
- **Modül:** `Crm` (yalnızca API; şema `crm`: Leads, Opportunities, Activities, Contacts). Toplam 17 modül.
- **Bağımlılıklar:** Crm → Client.Contracts (`IClientDirectory.GetSummariesAsync`, `IClientProvisioning`), Project.Contracts (`ListForClientAsync`), Website.Contracts, Actions.Contracts (`IActionDirectory`), Identity.Contracts (`IAgencyMemberDirectory`). Ters yön: Client → `IEnumerable<IClientReferenceCheck>` (Crm uygular) – müşteri silme kontrolü.
- **Akış – aday dönüştürme:** `POST /crm/leads/{id}/convert` → (mevcut müşteri doğrulanır | `IClientProvisioning.CreateAsync`) → Contact (birincil) → isteğe bağlı Opportunity → adayın aktiviteleri müşteriye bağlanır → Lead = Converted.
- **Müşteri 360°:** `GET /crm/clients/{id}/overview` CRM verisini Client, Project, Website ve Actions sözleşmelerinden gelen özetlerle birleştirir (salt okuma, tenant filtreli).
- **Web:** `/crm` (sürükle-bırak huni, CDK drag-drop), `/crm/leads`, `/crm/activities`, `/clients/:id` (müşteri kartı).

### Teklifler (F2, ADR-038 – 2026-11-18)
- **Modül:** `Sales` (yalnızca API; şema `sales`: Products, Quotes, QuoteLines, QuoteCounters, Settings). Yeni sözleşme projesi `Crm.Contracts` (`IOpportunityDirectory`). Toplam 18 modül.
- **Bağımlılıklar:** Sales → Client.Contracts (varlık, ad, `IClientReferenceCheck` uygular), Crm.Contracts (fırsat doğrulama + kilometre taşları), Identity.Contracts (`IAgencyNameProvider`), Infrastructure (Email). Crm → Crm.Contracts (uygular).
- **Akış – gönderim:** taslak kaydedilir → `send` → durum Gönderildi (kaydedilir) → `IOpportunityDirectory.RecordQuoteAsync(Sent)` → istenirse `QuoteEmail.Render` (her değer HTML-encode) → `IEmailSender`. Kabul/ret aynı şekilde fırsata yansır.
- **Web:** `/sales/quotes` (liste + KPI + ayarlar), `/sales/quotes/new?clientId&opportunityId`, `/sales/quotes/:id` (taslak düzenleyici, canlı toplamlar `calculateQuote` – sunucuyla aynı kurallar; diğer durumlarda yazdırılabilir belge), `/sales/products`. Yazdırma: shell'de `@media print` ile menüler gizlenir.

### Kenar menü (2026-11-19)
`layout/navigation.ts` grupları (`NavGroup`) açılır-kapanır başlıklar olarak gösterilir: açık gruplar `localStorage` (`ah.nav.openGroups`) içinde tutulur, geçerli sayfanın grubu (en uzun eşleşen yol) her gezinmede açılır, kapalı grupta aktif sayfa varsa başlıkta işaret görünür. Öğe bayrakları: `adminOnly`, `editorOnly`, `exact` (alt sayfaları kendi öğesine sahip yollar).

### Ön muhasebe (F3, ADR-039 – 2026-11-18)
- **Modül:** `Finance` (API + Worker'da yalnızca kur motoru; şema `finance`: Settings, DocumentCounters, ClientBillings, Invoices, InvoiceLines, Accounts, Suppliers, ExpenseCategories, Expenses, Payments, PaymentAllocations, ExchangeRates). Yeni sözleşme projesi `Sales.Contracts` (`IQuoteDirectory`). Toplam 19 modül.
- **Kiracı dışı tablo:** `ExchangeRates` (TCMB) platform verisidir, `ITenantOwned` değildir; yalnızca Worker yazar, API yalnızca okur.
- **Akış – fatura kesme:** taslak → `issue` → (iade ise orijinalin `ReturnedAmount`'ı artar) → `DocumentCounter.Next()` → numara + durum + müşteri fatura bilgisi tek `SaveChanges`; rowversion çakışmasında change tracker temizlenip tüm işlem yeniden denenir (boşluksuz seri).
- **Akış – tahsilat:** hesap (para birimi) → makbuz numarası (aynı save) → dağıtımlar `Payment.AllocateToInvoice` (aynı müşteri + para birimi, açık tutarı aşamaz) → faturanın `PaidAmount`'ı (rowversion). İptal dağıtımları geri alır.
- **Akış – kur:** Worker `ExchangeRateScheduler` (saatlik) → `TrustedApiClient` (`www.tcmb.gov.tr`) → `TcmbParser` (DTD yasak) → upsert. API, belge tarihinden önceki son bülteni önerir.
- **Ortak altyapı:** `XlsxWriter` Insights'tan `AgencyHub.Infrastructure.Export`'a taşındı (Finance Excel aktarımı da kullanıyor).
- **e-Fatura / e-Arşiv (F5, ADR-040):** tablolar `EInvoiceSettings` (ajans başına; şifreli sır) ve `EDocuments` (fatura başına bir e-belge: ETTN, tür, resmi numara, durum, deneme, UBL arşivi). Akış:
  ```
  API: POST /invoices/{id}/e-document → EDocument(Queued)   [fatura kesilince otomatik de olabilir]
  Worker: EDocumentScheduler (15 sn; platform: yalnızca id + NextAttemptAtUtc, SECURITY REVIEWED)
    └─ tenant scope → EDocumentSender
         ├─ sır çöz (Data Protection, "AgencyHub.Finance.EInvoiceCredentials.v1")
         ├─ hazırlık (ilk kez): IEInvoiceProvider.LookupRecipientAsync → e-Fatura | e-Arşiv
         │     → DocumentCounter (EInvoice/EArchive serisi) → UblTrWriter → Prepare + SaveChanges
         ├─ SendAsync → Submitted | geçici hata (artan bekleme, 8 deneme) | kalıcı hata (Failed)
         ├─ GetStatusAsync (10 dk) → Delivered / Accepted / Rejected
         └─ iptal talebi (e-Arşiv) → CancelArchiveAsync → Cancelled
  ```
  Sağlayıcılar `IEInvoiceProvider` (şimdilik `SimulatorEInvoiceProvider`); yalnızca Worker'da kayıtlı, API ağ çağrısı yapmaz.
- **Otomasyon (F4, ADR-041):** tablolar `Subscriptions` + `SubscriptionLines`, `InvoiceReminders`, `AutomationStates`; faturaya `SubscriptionId/PeriodStart/PeriodEnd`. Akış:
  ```
  Worker: FinanceAutomationScheduler (5 dk; TR 08:00 sonrası, ajans başına günde bir)
    └─ IActiveAgencyDirectory → her ajans: tenant scope → FinanceAutomation.RunAsync
         ├─ abonelikler: SubscriptionBilling (dönem faturası + MarkInvoiced tek kayıt) → [AutoIssue] InvoiceIssuer
         ├─ CRM: ICrmFollowUpWriter (geciken fatura, süresi dolacak teklif ← IQuoteDirectory.ListExpiringAsync, abonelik yenileme)
         ├─ müşteri hatırlatmaları (ayar açıksa): InvoiceReminder kademesi → ReminderEmail → IEmailSender
         └─ ekip özeti → IAgencyMemberDirectory.GetAdministratorsAsync → IEmailSender
  API: POST /finance/automation/run aynı RunAsync'i çağırır; POST /subscriptions/{id}/invoice-now tek dönemi faturalar.
  ```
  `InvoiceIssuer` (kesme: numara + iade + fatura bilgisi + e-belge kuyruğu) API ve Worker'da ortak. Worker artık `AddCrmModule` ve `AddSalesModule` ile bu modüllerin veri servislerini yükler.
- **Web:** `/finance` (özet, kasa/banka, yaşlandırma, otomasyon kartı, Excel, e-Fatura ayarları), `/finance/subscriptions` (liste + düzenleme diyaloğu, şimdi faturala, duraklat/devam/bitir), teklifte "Abonelik başlat", cari ekstrede müşteri bazında hatırlatma kapatma, fatura sayfasında e-belge kartı (gönder, durum, UBL XML indir, e-Arşiv iptali), fatura listesinde resmi numara + durum; `/finance/invoices[/new|/:id]` (taslak düzenleyici + yazdırılabilir fatura, tahsilat/iade/iptal), `/finance/payments[/:id]` (makbuz), `/finance/expenses`, `/finance/balances`, `/finance/clients/:id` ve `/finance/suppliers/:id` (cari ekstre), `/finance/accounts`, `/finance/suppliers`. Teklif sayfasında "Faturaya dönüştür". Menü öğeleri yalnızca düzenleyici ve üstüne görünür (`editorOnly`).
### Akış Stüdyosu (Automation, ADR-044 – 2026-11-22)
- **Modül:** `Automation` (şema `automation`: Workflows, WorkflowVersions, Events (gelen kutusu), Runs) + `Automation.Contracts` (`IAutomationEventPublisher`, olay türleri). Yeni sözleşme projesi `Work.Contracts` (`IWorkItemWriter`). Toplam 20 modül.
- **Tanım:** tipli JSON belgesi (`WorkflowDefinition`: tetikleyici + koşul grubu + eylem listesi). Kod çalıştırılmaz; katalog (`AutomationCatalog`) olayları, alanları, işleçleri, eylemleri ve şablonları sabitler. `{{alan}}` yer tutucuları tek geçişte düz metinle değiştirilir.
- **Akış:**
  `
  Modül (API veya Worker): iş kaydı SaveChanges → IAutomationEventPublisher.PublishAsync (asla hata fırlatmaz)
    └─ o olay için açık + yayında akış varsa → automation.Events (unique AgencyId+Type+SourceKey)
  API: POST /workflows/{id}/run → Events (manual, TargetWorkflowId)
  Worker: AutomationScheduler (30 sn; platform: yalnızca AgencyId, SECURITY REVIEWED) → bekleyen işi olan ajanslar
    └─ tenant scope → WorkflowEngine.RunPendingAsync
         ├─ yarıda kalan çalıştırmalar (30 dk) → Failed
         ├─ zamanı gelen zamanlamalar → Events (schedule) + NextRunAtUtc (kaçırılan dilimler tek telafi)
         └─ her olay → eşleşen akışlar → yayındaki sürüm
              ├─ saatlik sınır → RateLimited
              ├─ Runs (Running) kaydı = (WorkflowId, EventId) talebi; tekrar gelirse atlanır
              ├─ ConditionEvaluator → ConditionsNotMet
              └─ IActionExecutor sırayla: Chat (IAgencyNotifier, Automation türü) · Email (IAgencyMemberDirectory → IEmailSender)
                 · Task (IWorkItemWriter) · CRM (ICrmFollowUpWriter, olayda clientId gerekir); hata → kalanlar Skipped
  Saklama (saatlik): işlenmiş olaylar 30 gün, çalıştırmalar 90 gün (ExecuteDelete, yaşa göre).
  `
- **Olay kaynakları:** Monitoring `SiteCheckRunner` (site erişilemiyor / yeniden erişilebilir, olay anahtarı kesinti kimliği), Crm `CreateLeadAsync`, Sales `AcceptQuoteAsync`, Work `UpdateAsync` (durum Tamamlandı'ya geçince). Worker artık `AddWorkModule` ve `AddAutomationModule` + `AddAutomationEngine` yükler.
- **Web:** `/automation` (liste, durum, son çalışma, hazır şablonlar), `/automation/:id` (`new` = yeni; düzenleyici: tetikleyici, koşullar, eylemler, alan ekleme düğmeleri, test, yayınla, şimdi çalıştır, aç/kapat, sil, çalışma geçmişi). Menüde "Aksiyon" grubunda, yalnızca yönetici.
- **2. aşama (ADR-045) – duraklatılabilir program:**
  `
  Yayındaki tanım → WorkflowProgram.Compile → [Step | Branch(→ Hayır başı) | Jump(→ dal sonu)]
  WorkflowEngine.ContinueAsync(pc):
    Branch  → ConditionEvaluator → pc+1 (Evet) | Target (Hayır)
    flow.wait     → Runs: Status=Waiting, NextStep=pc+1, ResumeAtUtc=şimdi+süre → dur
    flow.approval → Approvals (Pending, ExpiresAtUtc) + ApprovalNotifier e-postası
                    → Runs: Status=AwaitingApproval, NextStep=pc, ResumeAtUtc=son karar → dur
    diğerleri     → IActionExecutor (webhook.send: WebhookClient.PostJsonToPublicHostAsync, HMAC imzalı)
  API: /api/v1/approvals/{id}/approve|reject → Approvals karar + Runs.ResumeAtUtc=şimdi
  Worker her turda: Status∈{Waiting, AwaitingApproval} ∧ ResumeAtUtc ≤ şimdi → koşullu ExecuteUpdate ile sahiplen
    → akış kapalıysa Stopped · onay: Approved → pc+1 / Rejected|Expired → Stopped
    → IAutomationDataRefresher (Finans: fatura kalan tutarı/ödeme durumu) → ContinueAsync
  Dış sistem: POST /api/v1/hooks/automation/{id} + X-Yaka-Token → WebhookIngress (anahtar doğrulanınca SetTenant)
    → Events (webhook, TargetWorkflowId) → normal olay yolu
  `
  Finans `InvoiceIssuer` satış faturası kesilince `invoice.issued`, günlük `FinanceAutomation` vadesi yeni geçen faturalar için (son 7 gün, fatura başına bir kez) `invoice.overdue` yayınlar; İzleme `SiteCheckRunner` sertifika okununca (≤ 30 gün kaldıysa, sertifika başına bir kez) `ssl.expiring` yayınlar.
- **3. aşama – Customization modülü (ADR-046):** şema `custom` (FieldDefinitions, FieldValues, Forms, FormSubmissions, SavedViews). Bağımlılıklar yalnızca sözleşmeler: Client/Project/Work (kayıt var mı), Crm (`ICrmLeadWriter`), Automation (`form.submitted`). Dışa açtığı sözleşmeler `ICustomFieldReader`, `IFormDirectory`; Automation bunları `TenantCatalogLoader` ile okur → `TenantCatalog` (olay başına özel alanlar + formlar) → `AutomationCatalog.FieldsFor(trigger, tenant)`, `DefinitionValidator.Validate(def, tenant)`, motor. `AutomationEventPublisher` olay anında müşteri/görev özel alan değerlerini olaya ekler. API: `AddCustomizationModule` + `MapCustomizationEndpoints`; Worker: `AddCustomizationReaders` (yalnızca okuyucular). Herkese açık form akışı:
  `
  /f/{token} (Angular, kabuk ve oturum dışı) → GET/POST /api/v1/public/forms/{token} (anonim, rate limit)
    → PublicFormService: token ile form (IgnoreQueryFilters, SECURITY REVIEWED) → bal küpü → doğrulama → SetTenant
    → form başına saatlik sınır → FormSubmission (IP tuzlu özeti) → ICrmLeadWriter (isteğe bağlı) → form.submitted → saklama temizliği
  `
  **ADR-052 eklemeleri:** `PublicFormService` bal küpünden sonra `ICaptchaVerifier` (Google reCAPTCHA v2, `TrustedApiClient` ile sabit adrese) çağırır; "Dosya" sorusu için `POST …/files` (`FileSniffer` ile içerik doğrulama) dosyayı `IFileStore` (BuildingBlocks, sunucu diski, `{ajans}/{pending|forms|logo}/{guid}`) `pending` alanına koyar, gönderimde `forms` alanına taşınır ve cevap `"{guid}|{ad}"` olur. `/f/{token}?embed=1` iframe için sade görünümdür (yüksekliği `postMessage` ile üst sayfaya bildirir). Settings modülü `SettingAudit` günlüğünü ve logo uçlarını (`/settings/logo`, `/settings/audit`) barındırır; logo `IFileStore`'un `logo` alanındadır.
- **4. aşama – görsel tuval (ADR-047), yalnızca web:** `features/automation/flow-canvas.ts` (Angular CDK drag-drop; bağlantılar açık ve iç yollar önce; dal düğümü sürüklenmez), `flow-ops.ts` (saf taşıma/ekleme/kural fonksiyonları, liste anahtarları `main`, `b<i>:then|else`), `step-form.ts` (tek adım ayarları; liste ve tuval ortak), `step-list.ts` (liste görünümü). Editör `view` = `canvas|list` (localStorage). Galeri `automation.page.ts` (`templatePreview`, `filterTemplates`).
  Web: `/custom-fields`, `/forms`, `/forms/:id`, `/f/:token`; `app-custom-fields` (müşteri kartı, proje ve görev pencereleri), `app-saved-views` (Görevler). Web: `/approvals` (tüm üyeler), düzenleyici bileşenleri `app-condition-editor` ve kendini dal yolları için yeniden kullanan `app-step-list`.

### Ayarlar (Settings, ADR-048 – 2026-11-24)
- **Modül:** `Settings` (şema `settings`: AgencySettings [tenant], PlatformSettings [global]) + `Settings.Contracts` (`SettingKeys`, `ISettingsReader`, `EffectiveSettings`). Toplam 22 modül. API: `AddSettingsModule` + `MapSettingsEndpoints`; Worker: `AddSettingsReaders`.
- **Çözümleme:** `SettingsResolver`: kod varsayılanı → platform varsayılanı → ajans değeri; sınır = kod sınırı ∩ platform sınırı, değer sınıra çekilir. `SettingsReader` yalnızca **açıkça** girilen değerleri (`EffectiveSettings`) döndürür; tüketici `GetInt(anahtar, yedek)` ile kendi appsettings değerine düşer.
- **Tüketiciler:** `FinanceAutomation` + `FinanceAutomationScheduler` (saat ajans başına), `WorkflowEngine` (saatlik sınır) ve `AutomationScheduler.CleanupAsync` (platform saklama süreleri), `PublicFormService` (başvuru sınırı/saklama), web `AppearanceService` (ana renk, varsayılan tema; `ThemeService.applyAgencyDefault` üyenin kendi seçimine saygı gösterir).
- **Platform yöneticisi:** `Platform:AdminEmails` ∩ oturumdaki üyenin DB e-postası (`IAgencyMemberDirectory`); yeni rol/claim yok.
- **Saat dilimi (ADR-049):** `Settings.Contracts.AgencyTimeZone` tek yardımcıdır; modüller `EffectiveSettings.TimeZone` ile ajansın dilimini alır (Automation zamanlama/mesajlar/yeniden planlama, Finans otomasyonu, haftalık rapor). Web `core/region.ts` (`setAgencyTimeZone` oturum sonrası `AppearanceService` tarafından; `todayInZone`, `formatInZone`). `Workflows.ScheduleZoneId` + `WorkflowEngine.ReplanSchedulesAsync`; `AutomationScheduler` zamanlanmış akışı olan ajanslara 5 dakikada bir tur verir. e-Fatura (`UblTrWriter`) Türkiye saatinde kalır.
- **Web:** `/settings` (`SettingsPage`: parametreler + "Ajans bilgileri" + "Platform" sekmeleri), `PlatformSettings`.

## 4. Modül listesi
1. Identity & Access · 2. Agency · 3. Client · 4. Project · 5. Website · 6. SEO · 7. Security · 8. Uptime & Infrastructure (SSL, DNS) · 9. Performance · 10. Analytics Integration (GA4, GSC, Clarity) · 11. Content Audit · 12. AI Recommendation · 13. Task · 14. Reporting · 15. Notification · 16. Integration Management · 17. Audit Logging

## 5. Multi-tenant tasarımı (ADR-002)

| Katman | Mekanizma | Durum |
|---|---|---|
| Kimlik | Tenant yalnızca JWT `agency_id` claim'inden alınır (`TenantResolutionMiddleware`) | ✅ Testli; JwtBearer → TenantResolution → Authorization sırası bağlı |
| Scope | `TenantContext` scope başına tek tenant; değiştirme girişimi → `TenantIsolationException` | ✅ Testli |
| Okuma | İsimli global query filter `"Tenant"`; tenant yoksa boş sonuç | ✅ Testli (SQLite) |
| Yazma | `TenantSaveChangesInterceptor` | ✅ Testli (SQLite) |
| Arka plan | Job argümanında `AgencyId`, job başında `SetTenant` | ⏳ Sprint 2 |
| Veritabanı | SQL Server RLS (derinlemesine savunma) | 💡 Önerildi |
| Yanıt | Başka tenant'ın kaynağı → **404** (varlığı açığa çıkarılmaz) | ✅ Filtre davranışı ile |

Bilinçli kapsam dışı: `ExecuteUpdate`/`ExecuteDelete` ve ham SQL interceptor'lardan geçmez (bkz. SECURITY_CHECKLIST).

## 6. Hata yönetimi
Tüm istisnalar `GlobalExceptionHandler` içinde RFC 9457 ProblemDetails'e çevrilir.

| İstisna | HTTP |
|---|---|
| `FluentValidation.ValidationException` | 400 + `errors` |
| `NotFoundException` | 404 |
| `ForbiddenAccessException`, `TenantIsolationException` | 403 (tenant ihlalinde detay verilmez, güvenlik logu yazılır) |
| `ConflictException` | 409 |
| `BusinessRuleException` | 422 |
| İstemci isteği iptal etti | 499 (hata logu yazılmaz) |
| Diğer | 500, genel mesaj, `traceId` |

## 7. Gözlemlenebilirlik
- Serilog: Console; Production'da `%AGENCYHUB_LOG_DIR%` altına günlük dönen, 30 gün saklanan, 100 MB'ta bölünen JSON dosyaları.
- Request logging yalnızca path'i loglar (query string ve body loglanmaz).
- OpenTelemetry tracing (ASP.NET Core + HttpClient). OTLP endpoint konfigürasyonla açılır.
- Health: `/health/live` (bağımlılık kontrolü yok), `/health/ready` (`ready` tag'li kontroller: SQL, Redis, Hangfire eklenecek).

## 8. Ölçeklenebilirlik notları (hedef: 10.000 site; doğrulanmış kapasite değildir)
- Uptime: 10.000 × 1 dk ≈ 167 istek/sn ve günde ~14,4 milyon kayıt. Ham veri 30 gün saklanacak; saatlik/günlük özet tabloları ve tarih bazlı partition kullanılacak.
- Playwright/Lighthouse: her analiz bir Chrome süreci açar. Eşzamanlılık limiti (worker başına N) ve ayrı bir kuyruk gerekecek.
- Tüm liste endpoint'leri `PageRequest` kullanır (en fazla 100 kayıt/sayfa).
