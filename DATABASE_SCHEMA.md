# DATABASE_SCHEMA

## Konvansiyonlar
- Veritabanı: SQL Server (geliştirme: `.\SQLEXPRESS` / SQL Server 2025 Express; production: Standard önerilir, P-4).
- Her modülün kendi şeması, DbContext'i ve migration geçmişi vardır (`<şema>.__EFMigrationsHistory`).
- PK: `Id uniqueidentifier`; EF Core SQL Server-sıralı GUID atar (ADR-006).
- Tenant'a ait tablolarda `AgencyId uniqueidentifier NOT NULL`. `AgencyId` ile başlayan bir index otomatik eklenir (zaten varsa eklenmez).
- Audit kolonları: `CreatedAtUtc datetimeoffset`, `CreatedBy`, `UpdatedAtUtc`, `UpdatedBy`.
- Concurrency token şimdilik yalnızca `identity.RefreshTokens` tablosunda; diğer tablolarda teknik borç 9.
- Enum'lar `nvarchar(20)` olarak string saklanır (yeniden numaralandırma riski yok).
- Migration oluşturma (proje kökünden):
  ```powershell
  dotnet ef migrations add <Ad> --project src/Modules/<Modül>/AgencyHub.Modules.<Modül> --startup-project src/Modules/<Modül>/AgencyHub.Modules.<Modül> --output-dir Infrastructure/Migrations
  ```
  Design-time bağlantı: `AGENCYHUB_DESIGN_CONNECTION` ortam değişkeni, yoksa `.\SQLEXPRESS / AgencyHub`.

## Şema: `identity` (migration: `InitialIdentity`, 2026-11-11) ✅

### identity.Users (tenant'a ait değil; bir kullanıcı birden fazla ajansa üye olabilir)
| Kolon | Tip | Not |
|---|---|---|
| Id | uniqueidentifier PK | |
| Email | nvarchar(256) | Girildiği haliyle |
| NormalizedEmail | nvarchar(256) | `UPPER(TRIM(Email))`, **UX** |
| DisplayName | nvarchar(100) | |
| PasswordHash | nvarchar(256) | ASP.NET Core PasswordHasher v3 (PBKDF2) |
| IsActive | bit | |
| AccessFailedCount | int | Kilitlenince sıfırlanır |
| LockoutEndUtc | datetimeoffset NULL | |
| Audit kolonları | | |

### identity.AgencyMemberships (tenant'a ait)
| Kolon | Tip | Not |
|---|---|---|
| Id | uniqueidentifier PK | |
| AgencyId | uniqueidentifier | Tenant |
| UserId | uniqueidentifier FK → Users (Restrict) | |
| Role | nvarchar(20) | Owner / Admin / Member / Viewer |
| IsActive | bit | |
| Audit kolonları | | |

Index'ler: **UX (AgencyId, UserId)**, IX (UserId).

### identity.RefreshTokens (tenant'a ait değil; `AgencyId` her refresh'te yeniden doğrulanır)
| Kolon | Tip | Not |
|---|---|---|
| Id | uniqueidentifier PK | |
| UserId | uniqueidentifier FK → Users (Cascade) | |
| AgencyId | uniqueidentifier | Token'ın verildiği ajans |
| TokenHash | char(64) | SHA-256 hex, **UX**. Ham token saklanmaz. |
| FamilyId | uniqueidentifier | Aynı login'den doğan token'lar, IX |
| CreatedAtUtc / ExpiresAtUtc | datetimeoffset | |
| RevokedAtUtc | datetimeoffset NULL | |
| RevocationReason | nvarchar(20) NULL | Rotated / SignedOut / ReuseDetected / AccessRevoked |
| ReplacedByTokenId | uniqueidentifier NULL | |
| ConcurrencyStamp | uniqueidentifier | Concurrency token: paralel refresh'lerden yalnızca biri kazanır |

Bekleyen: süresi dolmuş token'ların temizlik job'ı (Sprint 2).

## Şemalar: `agency`, `client`, `project`, `website` (2026-11-11) ✅
Modüller arası referanslarda **veritabanı FK'si yoktur** (ADR-014); varlık kontrolü sözleşmeler üzerinden yapılır. Tüm tablolarda audit kolonları bulunur.

| Tablo | Tenant'a ait | Kolonlar | Index'ler |
|---|---|---|---|
| `agency.Agencies` | Hayır (tenant'ın kendisi; erişim `Id = token.agency_id` ile) | Id, Name nvarchar(100), Status nvarchar(20) (Active/Suspended) | PK |
| `client.Clients` | Evet | Id, AgencyId, Name nvarchar(200), ContactName nvarchar(100) NULL, ContactEmail nvarchar(256) NULL, Notes nvarchar(2000) NULL, Status (Active/Archived) | IX(AgencyId, Name) |
| `project.Projects` | Evet | Id, AgencyId, ClientId → Client modülü, Name nvarchar(200), Description nvarchar(2000) NULL, Status (Active/Completed/Archived) | IX(AgencyId, ClientId), IX(AgencyId, Name) |
| `website.Websites` | Evet | Id, AgencyId, ProjectId → Project modülü, Name nvarchar(200), Url nvarchar(500) (normalleştirilmiş), Host nvarchar(253), Status (Active/Paused) | **UX(AgencyId, Url)**, IX(AgencyId, ProjectId) |

Not: `Url` 500 karakterle sınırlı; böylece `(AgencyId, Url)` index anahtarı SQL Server'ın 1700 byte sınırının altında kalır.

Geliştirme veritabanını güncellemek için: `./scripts/update-database.ps1`

## Şema: `monitoring` (migration `InitialMonitoring`, 2026-11-13) ✅
Tüm tablolar tenant'a aittir. Yazan taraf Worker'dır (her kontrol kendi tenant scope'unda), okuyan taraf API'dir.

| Tablo | Kolonlar | Index'ler |
|---|---|---|
| `monitoring.MonitoredSites` | Id, AgencyId, WebsiteId (→ Website modülü), Name, Url, Host (Website'tan kopyalanır ve senkronize edilir), IsEnabled, IntervalSeconds, NextCheckAtUtc, LastCheckedAtUtc, State (Unknown/Up/Down), ConsecutiveFailures, LastHttpStatus, LastResponseTimeMs, LastFailure, OpenIncidentId, SslCheckedAtUtc, SslNotAfterUtc, SslValid, SslIssuer, SslProtocol, SslError | **UX(AgencyId, WebsiteId)**, IX(IsEnabled, NextCheckAtUtc) (zamanlayıcının platform seviyesi "vadesi gelen" sorgusu) |
| `monitoring.CheckResults` | Id, AgencyId, MonitoredSiteId, CheckedAtUtc, IsUp, HttpStatus, ResponseTimeMs, Failure | IX(AgencyId, MonitoredSiteId, CheckedAtUtc), IX(CheckedAtUtc) (saklama temizliği) |
| `monitoring.Incidents` | Id, AgencyId, MonitoredSiteId, WebsiteId, StartedAtUtc, ResolvedAtUtc, Failure, HttpStatus, Cause nvarchar(500), Recommendation nvarchar(500), DownNotifiedAtUtc, RecoveryNotifiedAtUtc | IX(AgencyId, WebsiteId, StartedAtUtc) |

**Hacim:** Varsayılan 5 dakikalık aralıkla 10.000 site günde ~2,9 milyon `CheckResults` satırı üretir (1 dakikada 14,4 milyon). Şu an 30 gün ham veri saklanıyor ve saatlik temizlik yapılıyor. Production ölçeğinden önce saatlik/günlük özet tabloları ve tarih bazlı partition gerekiyor (teknik borç 22).

## Şema: `actions` (migration `InitialActions`, 2026-11-13) ✅
| Tablo | Kolonlar | Index'ler |
|---|---|---|
| `actions.ActionItems` | Id, AgencyId, WebsiteId, Source nvarchar(50), RuleKey nvarchar(100), Severity (Critical/High/Medium/Low), Title, Evidence, Recommendation, EstimatedEffort, Status (Open/InProgress/Resolved/Dismissed), ResolvedAutomatically, FirstDetectedAtUtc, LastDetectedAtUtc, ResolvedAtUtc, audit kolonları | IX(AgencyId, Status, Severity), IX(AgencyId, WebsiteId, Source) |

Not: `Severity` metin olarak saklanır. Sıralama sorgularında, alfabetik sıralamaya düşmemek için derece açıkça eşlenir (ActionService).

## Şema: `seo` (migration `InitialSeo`, 2026-11-13) ✅
Tüm tablolar tenant'a aittir. Yazan taraf Worker (tarama kendi tenant scope'unda), okuyan taraf API.

| Tablo | Kolonlar | Index'ler |
|---|---|---|
| `seo.Sites` | Id, AgencyId, WebsiteId, Name, Url (Website'tan senkronize), IsEnabled, NextCrawlAtUtc, LastCrawledAtUtc, LastCrawlId (son **başarılı** tarama) | **UX(AgencyId, WebsiteId)**, IX(IsEnabled, NextCrawlAtUtc) |
| `seo.Crawls` | Id, AgencyId, WebsiteId, Status (Queued/Running/Completed/Failed), StartedAtUtc, CompletedAtUtc, PagesCrawled, SeoScore, ContentScore, Critical/High/Medium/LowIssues, RobotsTxtFound, SitemapFound, SitemapUrlCount, FailureReason nvarchar(500) | IX(AgencyId, WebsiteId, StartedAtUtc), IX(Status) |
| `seo.Pages` | Id, AgencyId, CrawlId, Url nvarchar(2000), StatusCode, LoadTimeMs, Depth, Title, MetaDescription, H1 (nvarchar(500)), H1Count, WordCount, CanonicalUrl, IsNoIndex, ImageCount, ImagesWithoutAlt, InternalLinkCount, IssueCount | IX(AgencyId, CrawlId) |
| `seo.Issues` | Id, AgencyId, CrawlId, WebsiteId, RuleKey, Category (Seo/Content), Severity, Title, Recommendation, AffectedPages, SampleUrls nvarchar(4000) (ilk 10 adres) | IX(AgencyId, CrawlId) |

**Saklama:** HTML saklanmaz. `Pages` yalnızca site başına son 2 başarılı tarama için tutulur (`Seo:KeepPagesOfLastCrawls`); `Crawls` ve `Issues` geçmiş için kalır. **Hacim:** 10.000 site × 50 sayfa × 2 tarama ≈ 1 milyon `Pages` satırı.

## Şema: `performance` (migration'lar `InitialPerformance`, `PerformanceSiteLastError`, 2026-11-13) ✅
| Tablo | Kolonlar | Index'ler |
|---|---|---|
| `performance.Sites` | Id, AgencyId, WebsiteId, Name, Url, IsEnabled, NextRunAtUtc, LastRunAtUtc, LastError nvarchar(500), LastErrorAtUtc | **UX(AgencyId, WebsiteId)**, IX(IsEnabled, NextRunAtUtc) |
| `performance.Runs` | Id, AgencyId, WebsiteId, Strategy (Mobile/Desktop), Status (Completed/Failed), RunAtUtc, Score, LcpMs, Cls, TbtMs, FcpMs, SpeedIndexMs, TtfbMs, FieldLcpMs, FieldInpMs, FieldCls, FieldCategory, OpportunitiesJson nvarchar(4000), FailureReason | IX(AgencyId, WebsiteId, Strategy, RunAtUtc) |

**Saklama:** 180 gün. 10.000 site × 2 test/gün × 180 gün ≈ 3,6 milyon satır.

## `identity` ek migration: `MembersInvitationsMfa` (2026-11-13) ✅
| Tablo / kolon | Açıklama |
|---|---|
| `Users.MfaEnabled bit`, `MfaSecretProtected varchar(512)`, `PendingMfaSecretProtected varchar(512)`, `MfaLastUsedStep bigint` | TOTP; gizli anahtar Data Protection ile şifreli; son kullanılan zaman adımı (tekrar oynatma koruması) |
| `UserRecoveryCodes` (Id, UserId FK cascade, `CodeHash char(64)`, UsedAtUtc) | Kurtarma kodlarının SHA-256 özeti |
| `Invitations` (tenant) | Email, NormalizedEmail, Role, AgencyName (anlık görüntü), `TokenHash char(64)` unique, InvitedByUserId, ExpiresAtUtc, AcceptedAtUtc, AcceptedUserId, RevokedAtUtc + audit · index (AgencyId, NormalizedEmail) |

## Şema: `work` (migration `InitialWork`, 2026-11-13) ✅
| Tablo | Kolonlar |
|---|---|
| `WorkItems` (tenant, audit) | Title(200), Description(4000), Type/Status/Priority (string), AssigneeUserId, `DueDate date`, ProjectId, WebsiteId, SourceActionId, EstimatedHours decimal(7,2), SpentHours decimal(9,2), Cost decimal(14,2), CompletedAtUtc · index'ler: (AgencyId, Status/AssigneeUserId/WebsiteId/ProjectId/SourceActionId) |
| `WorkItemEvents` (tenant) | WorkItemId FK cascade, Kind, ActorUserId, AtUtc, OldValue(100), NewValue(100), Comment(2000), Hours decimal(7,2) · index (AgencyId, WorkItemId, AtUtc) |

## Şema: `security` (migration `InitialSecurity`, 2026-11-13) ✅
| Tablo | Kolonlar |
|---|---|
| `Sites` (tenant, audit) | WebsiteId (unique per agency), Name, Url, Host, IsEnabled, `VerificationToken char(32)`, VerificationStatus, VerificationMethod, VerificationRequestedAtUtc, VerifiedAtUtc, VerificationCheckedAtUtc, VerificationError(500), ApprovedScriptHosts(4000), ScanRequestedAtUtc, LastScanAtUtc, NextScanAtUtc |
| `Scans` (tenant) | WebsiteId, Status, StartedAtUtc, CompletedAtUtc, RequestCount, FindingCount, Cms, CmsVersion, ServerHeader, PoweredBy, FailureReason |
| `Snapshots` (tenant) | WebsiteId, CapturedAtUtc, Title(300), `ContentHash char(64)`, ScriptHosts(4000), ChangeSummary(1000) |

## Şema: `integrations` (migration `InitialIntegrations`, 2026-11-13) ✅
| Tablo | Kolonlar |
|---|---|
| `NotificationChannels` (tenant, audit) | Name(100), Kind (Teams/Telegram), `SettingsProtected varchar(4000)` (şifreli webhook/bot bilgisi), Target(200, maskeli), Events (flags int), IsEnabled, LastSentAtUtc, LastError(300) |

## Şema: `domains` (migration `InitialDomains`, 2026-11-13) ✅
| Tablo | Kolonlar |
|---|---|
| `Profiles` (tenant) | WebsiteId (unique per agency), Host, Domain, IsEnabled, RdapStatus, ExpiresAtUtc, RegisteredAtUtc, Registrar, NameServers, PreviousNameServers, NameServersChangedAtUtc, SpfRecord, DmarcRecord, MxHosts, LastCheckedAtUtc, NextCheckAtUtc, LastError · index (IsEnabled, NextCheckAtUtc) |

## Şema: `insights` (migration `InitialInsights`, 2026-11-13) ✅
| Tablo | Kolonlar |
|---|---|
| `Settings` (tenant, audit; ajans başına 1) | WeeklyReportEnabled, AiEnabled, AiEnabledAtUtc, AiEnabledBy (onay kaydı), LastReportSentAtUtc |
| `AdvisorRuns` (tenant) | Source (Rules/Ai), Model, Summary(4000), ItemsJson (nvarchar(max)), InputTokens, OutputTokens, Note(500), RequestedBy, CreatedAtUtc |

## Şema: `traffic` (migration `InitialTraffic`, 2026-11-13) ✅
| Tablo | Kolonlar |
|---|---|
| `GoogleConnections` (tenant, audit; ajans başına 1) | `RefreshTokenProtected varchar(4000)` (şifreli), Scopes, ConnectedBy, ConnectedAtUtc, LastError |
| `Sources` (tenant, audit) | WebsiteId (unique per agency), Ga4PropertyId, SearchConsoleSite, ClarityProjectId, `ClarityTokenProtected` (şifreli), LastCollectedAtUtc |
| `Snapshots` (tenant) | WebsiteId, CapturedAtUtc, Ga4Json, SearchConsoleJson, ClarityJson, Errors(1000) |

## Şema: `crm` (migration `InitialCrm`, 2026-11-18) ✅
Modüller arası referanslar (ClientId, OwnerUserId) FK'siz, sözleşmeyle doğrulanır (ADR-014). Kişisel veri (KVKK): Leads.Name/Email/Phone, Contacts.*.
| Tablo | Kolonlar |
|---|---|
| `Leads` (tenant, audit) | Name(100), Company(200), Email(256), Phone(30), Source/Status (string 20), OwnerUserId, EstimatedValue decimal(14,2), Notes(2000), LostReason(300), ConvertedClientId, ConvertedOpportunityId, ClosedAtUtc · index (AgencyId, Status), (AgencyId, OwnerUserId) |
| `Opportunities` (tenant, audit) | ClientId, Title(200), Stage (string 20), Amount decimal(14,2), `Currency varchar(3)`, Probability int, `ExpectedCloseDate date`, OwnerUserId, Notes(2000), LostReason(300), SourceLeadId, ClosedAtUtc · index (AgencyId, Stage/ClientId/OwnerUserId) |
| `Activities` (tenant, audit) | Type (string 20), Subject(200), Body(4000), DueAtUtc, CompletedAtUtc, OwnerUserId, LeadId, OpportunityId, ClientId, ContactId · index (AgencyId, CompletedAtUtc, DueAtUtc), (AgencyId, LeadId/OpportunityId/ClientId) |
| `Contacts` (tenant, audit) | ClientId, FullName(100), Title(100), Email(256), Phone(30), IsPrimary, Notes(1000) · index (AgencyId, ClientId) |

## Şema: `sales` (migration `InitialSales`, 2026-11-18) ✅
ClientId/OpportunityId FK'siz (ADR-014). Teklif satırları ürün bilgisinin kopyasını tutar (katalog değişse de gönderilmiş teklif değişmez).
| Tablo | Kolonlar |
|---|---|
| `Products` (tenant, audit) | Name(200), Code(50, ajans içinde tekil – filtreli unique index), Description(1000), Unit/Recurrence (string 20), UnitPrice decimal(14,2), `Currency varchar(3)`, VatRate int, IsActive · index (AgencyId, IsActive, Name) |
| `Quotes` (tenant, audit) | `Number varchar(30)`, Revision int (**unique (AgencyId, Number, Revision)**), ClientId, OpportunityId, Title(200), RecipientName(100), RecipientEmail(256), Currency, `IssueDate date`, `ValidUntil date`, DiscountPercent decimal(5,2), Notes(2000), Terms(4000), Status, SupersededFromStatus, Subtotal/DiscountTotal/VatTotal/GrandTotal decimal(16,2), SentAtUtc, DecidedAtUtc, DecisionNote(300) · index (AgencyId, Status/ClientId/OpportunityId) |
| `QuoteLines` (tenant) | QuoteId FK cascade, SortOrder, ProductId, Description(500), Quantity decimal(15,3), Unit, UnitPrice decimal(14,2), DiscountPercent decimal(5,2), VatRate, Recurrence, NetAmount/DiscountedAmount/VatAmount decimal(16,2) |
| `QuoteCounters` (tenant) | Year, LastNumber, `Version rowversion` · unique (AgencyId, Year) – numara üretimi iyimser eşzamanlılıkla |
| `Settings` (tenant, audit; ajans başına 1) | QuotePrefix varchar(10), ValidityDays, DefaultTerms(4000) |

## Şema: `finance` (migration `InitialFinance`, 2026-11-18) ✅
ClientId/QuoteId/SupplierId/AccountId FK'siz (ADR-014); yalnızca InvoiceLines → Invoices ve PaymentAllocations → Payments cascade FK. Para tutarları decimal(16,2), kurlar decimal(18,4). Numaralı belgeler silinmez (ADR-039).
| Tablo | Kolonlar |
|---|---|
| `Settings` (tenant, audit; ajans başına 1) | InvoicePrefix/ReturnPrefix/ReceiptPrefix varchar(10), PaymentTermDays, RateKind (string 20), InvoiceNotes(2000) |
| `DocumentCounters` (tenant) | Series (Invoice/Return/Receipt), Year, LastNumber, `Version rowversion` · **unique (AgencyId, Series, Year)** |
| `ClientBillings` (tenant, audit; KVKK) | ClientId (**unique (AgencyId, ClientId)**), LegalName(200), TaxNumber varchar(11), TaxOffice(100), Address(500), City(100), Email(256) |
| `Invoices` (tenant, audit) | Kind (Sales/Return), Status (Draft/Issued/Cancelled), `Number varchar(30)` (**filtreli unique (AgencyId, Number)**, taslakta NULL), ClientId, QuoteId, OriginalInvoiceId, fatura bilgisi kopyası (BillingName, TaxNumber, TaxOffice, BillingAddress, BillingCity, BillingEmail), Currency, ExchangeRate, `IssueDate/DueDate date`, DiscountPercent, Notes(2000), Subtotal/DiscountTotal/VatTotal/GrandTotal, PaidAmount, ReturnedAmount, IssuedAtUtc, CancelledAtUtc, CancelReason(300), `Version rowversion` · index (AgencyId, Status, DueDate), (AgencyId, ClientId/QuoteId/OriginalInvoiceId) |
| `InvoiceLines` (tenant) | InvoiceId FK cascade, SortOrder, ProductId, Description(500), Quantity decimal(15,3), Unit, UnitPrice, DiscountPercent, VatRate, NetAmount/DiscountedAmount/VatAmount |
| `Accounts` (tenant, audit) | Name(100), Type (Cash/Bank/CreditCard/Other), Currency (sabit), Iban varchar(34), OpeningBalance, IsActive |
| `Suppliers` (tenant, audit; KVKK) | Name(200), TaxNumber, TaxOffice, Email, Phone, Address, Notes, IsActive |
| `ExpenseCategories` (tenant) | Name(80) (**unique (AgencyId, Name)**), IsActive · ilk kullanımda 8 varsayılan kategori |
| `Expenses` (tenant, audit) | CategoryId, SupplierId, Description(300), DocumentNumber(50), `ExpenseDate/DueDate date`, Currency, ExchangeRate, NetAmount, VatRate, VatAmount, TotalAmount, PaidAmount, `Version rowversion` |
| `Payments` (tenant, audit) | Kind (ClientCollection/ClientRefund/SupplierPayment/Transfer), Status (Active/Cancelled), `Number varchar(30)` (makbuz, filtreli unique), AccountId, TargetAccountId, ClientId, SupplierId, `Date date`, Amount, Currency, ExchangeRate, Description(300), CancelledAtUtc, CancelReason · index (AgencyId, Date/AccountId/TargetAccountId/ClientId/SupplierId) |
| `PaymentAllocations` (tenant) | PaymentId FK cascade, InvoiceId, ExpenseId, Amount · index (AgencyId, InvoiceId/ExpenseId) |
| `EInvoiceSettings` (tenant, audit; ajans başına 1; migration `AddEDocuments`, 2026-11-19) | Provider (string), IsEnabled, Username(200), **ProtectedSecret** varchar(4000) (Data Protection şifreli, API'de dönmez), SenderAlias(200), satıcı: SellerLegalName(200), SellerTaxNumber varchar(11), SellerTaxOffice, SellerAddress(500), SellerDistrict, SellerCity, SellerEmail, SellerPhone · EInvoicePrefix/EArchivePrefix varchar(3), DefaultProfile (Basic/Commercial), AutoSendOnIssue · unique (AgencyId) |
| `EDocuments` (tenant, audit; `AddEDocuments`) | InvoiceId (**unique (AgencyId, InvoiceId)**), Ettn (**unique (AgencyId, Ettn)**), Type (EInvoice/EArchive), ProfileId varchar(30), ReceiverAlias, `OfficialNumber varchar(16)` (**filtreli unique (AgencyId, OfficialNumber)**), Status (Queued/Submitted/Delivered/Accepted/Rejected/Failed/Cancelled), ProviderReference, Attempts, NextAttemptAtUtc (**filtreli index**, platform zamanlayıcısı), LastError(1000), **Xml nvarchar(max)** (gönderilen UBL'in arşiv kopyası), SubmittedAtUtc, CompletedAtUtc, CancelRequestedAtUtc, `Version rowversion` |
| `DocumentCounters` (ek) | Series değerlerine `EInvoice`, `EArchive` eklendi (GİB numara serileri) |
| `Subscriptions` (tenant, audit; migration `AddSubscriptionsAndReminders`, 2026-11-19) | ClientId, QuoteId, Title(200), Period (Monthly/Yearly), Currency, `StartDate/EndDate date`, DiscountPercent, AutoIssue, Notes(2000), Status (Active/Paused/Ended), `NextInvoiceDate date`, `LastInvoicedPeriodStart date`, LastError(500), RenewalTaskCreatedAtUtc · index (AgencyId, Status, NextInvoiceDate), (AgencyId, ClientId) |
| `SubscriptionLines` (tenant) | SubscriptionId FK cascade, SortOrder, ProductId, Description(500), Quantity, Unit, UnitPrice, DiscountPercent, VatRate |
| `InvoiceReminders` (tenant; KVKK: alıcı adresi) | InvoiceId, Stage (Upcoming/Due/Overdue7/Overdue30), Recipient(256), SentAtUtc · **unique (AgencyId, InvoiceId, Stage)** |
| `AutomationStates` (tenant; ajans başına 1) | LastRunDate, LastRunAtUtc, LastSummary(500) · unique (AgencyId) |
| `Invoices` (ek) | SubscriptionId, `PeriodStart/PeriodEnd date` · **filtreli unique (AgencyId, SubscriptionId, PeriodStart)** — dönem başına tek fatura |
| `Settings` (ek) | ClientRemindersEnabled (varsayılan false), TeamDigestEnabled (varsayılan true; mevcut satırlarda da true) |
| `ClientBillings` (ek) | RemindersDisabled (müşteri hatırlatma istemiyor) |
| `ExchangeRates` (**platform, kiracısız**) | `Date date`, Currency varchar(3), ForexBuying/ForexSelling decimal(18,4), FetchedAtUtc · **unique (Currency, Date)** |

Geliştirme ortamında 19 modülün tamamı `./scripts/update-database.ps1` ile uygulanır; `InitialCrm`, `InitialSales`, `InitialFinance`, `AddEDocuments`, `AddSubscriptionsAndReminders` ve CRM'de `AddActivitySourceKey` (Activities.SourceKey varchar(100), filtreli unique (AgencyId, SourceKey): otomasyon görevleri tekil) dahil yeni migration'lar `.\SQLEXPRESS / AgencyHub` veritabanına uygulandı.

## Şema: `automation` (migration `InitialAutomation`, 2026-11-22) ✅
Akış Stüdyosu (ADR-044). Diğer modüllere FK yok; WorkflowVersions ve Runs → Workflows cascade FK (akış silinince sürümleri ve geçmişi de silinir). Tanımlar JSON metni (`nvarchar(max)`); kod içermez, uygulama katalogla doğrular.
| Tablo | Kolonlar |
|---|---|
| `Workflows` (tenant, audit) | Name(100), Description(500), **DraftJson** nvarchar(max) (düzenlenen taslak), IsEnabled, PublishedVersion (0 = yayınlanmadı), TriggerKind (Event/Schedule/Manual, yayındaki sürümün), EventType(50), NextRunAtUtc, LastRunAtUtc, LastRunStatus · index (AgencyId, IsEnabled, EventType), (IsEnabled, TriggerKind, NextRunAtUtc) — platform zamanlayıcısı |
| `WorkflowVersions` (tenant; değişmez) | WorkflowId FK cascade, Version, **DefinitionJson** nvarchar(max), PublishedAtUtc, PublishedBy · **unique (AgencyId, WorkflowId, Version)** |
| `Events` (tenant; gelen kutusu) | Type(50) (olay türü, `manual` veya `schedule`), SourceKey(150), DataJson(8000) (alan değerleri; uzun değerler kısaltılır), OccurredAtUtc, TargetWorkflowId (elle/zamanlanmış), ProcessedAtUtc, Attempts, LastError(500) · **unique (AgencyId, Type, SourceKey)** · index (ProcessedAtUtc, OccurredAtUtc) · işlenmiş olanlar 30 gün sonra silinir |
| `Runs` (tenant) | WorkflowId FK cascade, Version, EventId, Trigger(100), DataJson(8000), Status (Running/Succeeded/Failed/ConditionsNotMet/RateLimited), StartedAtUtc, FinishedAtUtc, StepsJson nvarchar(max) (adım sonuçları), Message(500) · **unique (AgencyId, WorkflowId, EventId)** — bir olay bir akışı bir kez çalıştırır · index (AgencyId, WorkflowId, StartedAtUtc), (Status, StartedAtUtc) · 90 gün sonra silinir |

**Migration `WorkflowPauseApprovalsWebhooks` (2026-11-22, ADR-045):**
| Değişiklik | Ayrıntı |
|---|---|
| `Workflows` + | TriggerTokenProtected(1000), SigningSecretProtected(1000) — Data Protection ile şifreli; TriggerKind'a `Webhook` |
| `Runs` + | NextStep int (derlenmiş programdaki sıradaki komut), ResumeAtUtc (duraklamışsa ne zaman bakılacak), HeartbeatAtUtc (son ilerleme; mevcut satırlarda StartedAtUtc ile dolduruldu) · Status'a `Waiting`/`AwaitingApproval`/`Stopped` · index (Status, ResumeAtUtc). Saklama silmesi yalnızca bitmiş çalıştırmalar |
| `Approvals` (tenant, yeni) | WorkflowId, RunId **FK → Runs cascade** (akış → çalıştırma → onay; ikinci cascade yolu yok), Step, WorkflowName(200), Title(200), Message(2000), ApproverUserId (null = yöneticiler), Status (Pending/Approved/Rejected/Expired), RequestedAtUtc, ExpiresAtUtc, DecidedByUserId, DecidedByName(200), DecidedAtUtc, Comment(500), **Version rowversion** · **unique (AgencyId, RunId, Step)** · index (AgencyId, Status, RequestedAtUtc) |

> 2026-11-23 (ADR-047, görsel tuval): şema değişikliği yok. Tuval aynı `DraftJson`/`DefinitionJson` tanımını düzenler; şablon kategorileri koddadır.

> 2026-11-24 (ADR-049, migration `WorkflowScheduleZone`): `automation.Workflows` + `ScheduleZoneId` nvarchar(50) null — sonraki çalışmanın planlandığı IANA dilimi (null = Türkiye); ajans dilimi değişince motor yeniden planlar.

## Şema: `settings` (migration `InitialSettings`, 2026-11-24, ADR-048) ✅
| Tablo | Kolonlar |
|---|---|
| `AgencySettings` (tenant) | Key(60), Value(200) (metin: sayı, seçenek ya da #RRGGBB), UpdatedAtUtc, UpdatedBy · **unique (AgencyId, Key)** · satır yok = varsayılan geçerli; "Varsayılana dön" satırı siler |
| `PlatformSettings` (**global**, AgencyId yok) | Key(60) **unique**, DefaultValue(200), MinValue, MaxValue, UpdatedAtUtc, UpdatedBy · yalnızca platform yöneticisi yazar |
| `SettingAudit` (tenant, **migration `AddSettingAudit`, 2026-12-01, ADR-052**) | Key(60), OldValue(200) null, NewValue(200) null (null = varsayılan), ChangedAtUtc, ChangedBy · index (AgencyId, ChangedAtUtc) · yalnızca eklenir; değerler kısa parametrelerdir (sır yok); logo değişimi `appearance.logo` anahtarıyla ("var"/"yüklendi") |

| `PlatformSettingAudit` (**global**, AgencyId yok, **migration `AddPlatformSettingAudit`, 2026-12-03, ADR-053**) | Key(60), OldValue(200) null, NewValue(200) null ("varsayılan 180 · alt 90 · üst 365" biçiminde metin; null = platform değeri yok), ChangedAtUtc, ChangedBy · index (ChangedAtUtc) · yalnızca eklenir; yalnızca platform yöneticisi okur |

**Dosyalar (ADR-052):** form ekleri ve logo veritabanında değil **sunucu diskinde** tutulur: `{Storage:RootPath}/{agencyId}/{pending\|forms\|logo}/{guid}.bin` + `.json` (ad, tür, boyut). Form yanıtı `DataJson` içinde dosya sorusunun değeri `"{guid32}\|{dosya adı}"`. Başvuru, saklama süresi dolunca ya da form silinince dosyası da silinir; gönderilmeyen yüklemeler (`pending`) 24 saat sonra silinir. Yedekleme veritabanıyla **birlikte** alınmalıdır.

## Şema: `custom` (migration `InitialCustomization`, 2026-11-22, ADR-046) ✅
Diğer modüllere FK yok (kayıt varlığı sözleşmeyle kontrol edilir). Hepsi tenant'lı.
| Tablo | Kolonlar |
|---|---|
| `FieldDefinitions` (audit) | EntityType(20) Client/Project/Task, Key(30) değişmez, Label(60), Type(20), OptionsJson(2000), IsRequired, SortOrder · **unique (AgencyId, EntityType, Key)** |
| `FieldValues` | EntityType(20), EntityId, ValuesJson nvarchar(max) (anahtar → metin), UpdatedAtUtc, UpdatedBy · **unique (AgencyId, EntityType, EntityId)** · kayıt silinince satır kalır (yetim) |
| `Forms` (audit) | Name(100), Description(1000), **PublicToken(32) unique (global)**, IsPublished, FieldsJson nvarchar(max), SuccessMessage(300), CreateLead, LeadMappingJson(1000), SubmissionCount, LastSubmissionAtUtc · index (AgencyId, Name) |
| `FormSubmissions` | FormId FK → Forms cascade, DataJson(16000), SubmittedAtUtc, IpHash(64) (forma özel tuzlu SHA-256, ham IP yok), LeadId · index (AgencyId, FormId, SubmittedAtUtc) · 365 gün sonra silinir |
| `SavedViews` | OwnerUserId, Page(30), Name(60), StateJson(2000), IsShared, CreatedAtUtc · index (AgencyId, Page, OwnerUserId) |

KVKK: form başvuruları kişisel veri içerir (ad, e-posta, telefon, serbest metin); yalnızca yöneticiler görür, 365 gün saklanır, form silinince başvurular da silinir.

KVKK: `Events`/`Runs.DataJson` aday adı, e-posta, telefon gibi kişisel veri içerebilir; saklama süreleri (30/90 gün) bu yüzden sınırlı tutuldu.