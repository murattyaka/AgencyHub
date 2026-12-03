# API_DOCUMENTATION

Canlı sözleşme: Development ortamında `GET /openapi/v1.json`. Production'da endpoint map edilmez.

## Endpoint'ler

| Metot | Yol | Yetki | Rate limit | Açıklama |
|---|---|---|---|---|
| GET | `/health/live` | Anonim | global | Süreç ayakta mı? `200 Healthy` |
| GET | `/health/ready` | Anonim | global | Identity veritabanı bağlantısı. `200 Healthy` / `503 Unhealthy` |
| GET | `/openapi/v1.json` | Anonim, yalnızca Development | global | OpenAPI dokümanı |
| POST | `/api/v1/auth/login` | Anonim | `authentication` | Giriş |
| POST | `/api/v1/auth/refresh` | Anonim (cookie) | `token-refresh` (30/dk) | Token yenileme |
| POST | `/api/v1/auth/logout` | Anonim (cookie) | `token-refresh` (30/dk) | Çıkış |
| GET | `/api/v1/auth/me` | `AgencyMember` | global | Oturumdaki kullanıcı |
| POST | `/api/v1/agencies/register` | Anonim (yalnızca `AgencyRegistration:Enabled=true` iken) | `authentication` | Ajans + Owner kullanıcı |
| GET | `/api/v1/agency` | `AgencyMember` | global | Oturumdaki ajans |
| PUT | `/api/v1/agency` | `AgencyAdmin` | global | Ajans adını güncelle |
| GET | `/api/v1/clients` · `/projects` · `/websites` | `AgencyMember` | global | Sayfalı liste |
| GET | `/api/v1/{clients\|projects\|websites}/{id}` | `AgencyMember` | global | Detay |
| POST | `/api/v1/{clients\|projects\|websites}` | `AgencyEditor` | global | Oluştur → `201` + `Location` |
| PUT | `/api/v1/{clients\|projects\|websites}/{id}` | `AgencyEditor` | global | Güncelle (tam gövde) |
| DELETE | `/api/v1/{clients\|projects\|websites}/{id}` | `AgencyAdmin` | global | Sil → `204` |

| GET | `/api/v1/monitoring/overview` | `AgencyMember` | global | İzleme özeti |
| GET | `/api/v1/monitoring/sites` | `AgencyMember` | global | İzlenen siteler ve durumları |
| GET | `/api/v1/monitoring/sites/{websiteId}/checks?hours=24` | `AgencyMember` | global | Grafik verisi (≤48 sa ham, üstü saatlik) |
| GET | `/api/v1/monitoring/incidents?websiteId=&onlyOpen=` | `AgencyMember` | global | Kesinti geçmişi (sayfalı) |
| POST | `/api/v1/monitoring/sites/{websiteId}/check-now` | `AgencyEditor` | global | Kontrolü öne al → `202` |
| GET | `/api/v1/actions?onlyOpen=&severity=&status=&websiteId=` | `AgencyMember` | global | Aksiyonlar (açıklar ve en kritik önce) |
| GET | `/api/v1/actions/summary` | `AgencyMember` | global | Açık aksiyon sayıları |
| PUT | `/api/v1/actions/{id}/status` | `AgencyEditor` | global | `{ "status": "InProgress" }` → `204` |

### SEO ve İçerik
| Metot | Yol | Policy | Açıklama |
|---|---|---|---|
| GET | `/api/v1/seo/overview` | `AgencyMember` | Ortalama SEO/içerik skoru, sorun sayıları, zayıf/kopya içerikli sayfa sayısı, süren tarama sayısı |
| GET | `/api/v1/seo/sites` | `AgencyMember` | Site başına `current` (son başarılı tarama) ve `latest` (son tarama; başarısız olabilir) |
| GET | `/api/v1/seo/sites/{websiteId}/issues?category=Seo\|Content` | `AgencyMember` | Son başarılı taramanın sorunları (önem sırasıyla); `sampleUrls` en fazla 10 |
| GET | `/api/v1/seo/sites/{websiteId}/pages?page=&pageSize=&onlyWithIssues=` | `AgencyMember` | Sayfa envanteri (sayfalı, en fazla 100) |
| POST | `/api/v1/seo/sites/{websiteId}/crawl-now` | `AgencyEditor` | `202`; tarama Worker'da birkaç dakika içinde başlar |

Skor formülü: ADR-026. Başka ajansın sitesi → `404`.

### Performans
| Metot | Yol | Policy | Açıklama |
|---|---|---|---|
| GET | `/api/v1/performance/overview` | `AgencyMember` | Ortalama mobil/masaüstü skor; LCP, CLS ve etkileşim (INP, yoksa TBT) için iyi / geliştirilmeli / kötü site sayıları; `usesApiKey` |
| GET | `/api/v1/performance/sites` | `AgencyMember` | Site başına son başarılı `mobile` ve `desktop` testi (metrikler, `opportunities`), `lastFailure`, `lastFailureAtUtc` |
| GET | `/api/v1/performance/sites/{websiteId}/history?days=30` | `AgencyMember` | Skor geçmişi (1–180 gün) |
| POST | `/api/v1/performance/sites/{websiteId}/run-now` | `AgencyEditor` | `202`; mobil + masaüstü testi Worker'da (~1 dk) |

Eşikler (web.dev): LCP ≤ 2,5 sn iyi, > 4 sn kötü · CLS ≤ 0,10 / > 0,25 · INP ≤ 200 ms / > 500 ms · TBT ≤ 200 ms / > 600 ms. Süreler milisaniye; CLS birimsiz.

### İzleme (Monitoring)
Kontroller API'de değil, **Worker'da** çalışır. API yalnızca sonuçları okur; `check-now` sitenin bir sonraki kontrol zamanını şimdiye çeker ve Worker birkaç saniye içinde kontrolü yapar.

`GET /api/v1/monitoring/sites` öğesi:
```json
{
  "websiteId": "…", "name": "Örnek", "url": "https://www.ornek.com", "host": "www.ornek.com",
  "isEnabled": true, "state": "Up", "lastCheckedAtUtc": "…", "nextCheckAtUtc": "…",
  "lastHttpStatus": 200, "lastResponseTimeMs": 312, "lastFailure": "None",
  "uptime24hPercent": 100, "uptime30dPercent": 99.95,
  "sslNotAfterUtc": "…", "sslDaysRemaining": 42, "sslValid": true, "sslIssuer": "R11", "sslProtocol": "Tls13",
  "openIncident": null
}
```
- `state`: `Unknown` (henüz kontrol yok), `Up`, `Down`. Down olmak için 2 ardışık başarısız kontrol gerekir.
- `lastFailure`: `None`, `DnsFailure`, `BlockedAddress`, `ConnectionRefused`, `Unreachable`, `Timeout`, `TlsError`, `TooManyRedirects`, `RedirectBlocked`, `ProtocolError`, `HttpError`.
- `openIncident`: `{ id, startedAtUtc, cause, recommendation }`. Olası neden ve çözüm önerisi Türkçedir.

### Aksiyon Merkezi
Aksiyonlar analizlerden otomatik oluşur, elle oluşturulmaz. Kaynaklar (`source`): `uptime`, `ssl`, `security-headers`, `seo`, `content`, `performance`. Düzelen sorunun aksiyonu bir sonraki kontrolde otomatik olarak `Resolved` olur (`resolvedAutomatically: true`). Durum değerleri: `Open`, `InProgress`, `Resolved`, `Dismissed`. Önem dereceleri: `Critical`, `High`, `Medium`, `Low`.

### Rol matrisi (ADR-015)
| Rol | Okuma | Oluşturma/Güncelleme | Silme / ajans ayarları |
|---|---|---|---|
| Viewer | ✅ | 403 | 403 |
| Member | ✅ | ✅ | 403 |
| Admin, Owner | ✅ | ✅ | ✅ |

### POST /api/v1/agencies/register
```json
{ "agencyName": "Örnek Dijital", "ownerEmail": "ayse@ornek.com", "ownerDisplayName": "Ayşe", "ownerPassword": "••••••••••••" }
```
`201` → `{ "agencyId": "…", "ownerUserId": "…" }`. Ardından `/auth/login` ile giriş yapılır.
- `400`: geçersiz alan veya zayıf parola (en az 12 karakter)
- `403`: istek giriş yapmış bir ajans kullanıcısından geliyor
- `404`: kayıt kapalı
- `409`: email zaten kayıtlı
- `429`: rate limit

Hata durumunda ajans kaydı geri alınır (ADR-013).

### Clients
Liste: `GET /api/v1/clients?page=1&pageSize=20&search=acme&status=Active`
Liste sütunu için: `GET /api/v1/custom-fields/values/{entityType}?key=sektor&ids=<id>,<id>` → `{ "<id>": "değer" }` (en fazla 100 kimlik, 400 aksi halde).
Özel alanla filtre (müşteri, proje ve görev listeleri): `&fieldKey=sektor&fieldValue=Turizm` (ikisi birlikte; metin alanlarında büyük/küçük harf duyarsız "içerir", diğer türlerde tam eşleşme; bilinmeyen alan anahtarı hiçbir kayıtla eşleşmez; en fazla 1000 eşleşme; yalnızca kendi ajansın kayıtları).
```json
// POST / PUT gövdesi (PUT'ta "status" zorunlu: Active | Archived)
{ "name": "Acme", "contactName": "Ali", "contactEmail": "it@acme.com", "notes": "…", "status": "Active" }
// Yanıt
{ "id": "…", "name": "Acme", "contactName": "Ali", "contactEmail": "it@acme.com", "notes": "…", "status": "Active", "createdAtUtc": "…", "updatedAtUtc": null }
```
`DELETE` → müşterinin projesi varsa `409`.

### Projects
Liste: `GET /api/v1/projects?clientId=…&search=&status=Active|Completed|Archived`
```json
// POST
{ "clientId": "…", "name": "Yeni site", "description": "…" }
// PUT (clientId değiştirilemez)
{ "name": "Yeni site", "description": "…", "status": "Completed" }
```
- `POST`: `clientId` yoksa veya başka ajansa aitse `422` (iki durum ayırt edilemez).
- `DELETE`: projenin sitesi varsa `409`.

### Websites
Liste: `GET /api/v1/websites?projectId=…&search=&status=Active|Paused` (arama ad ve host'ta yapılır)
```json
// POST
{ "projectId": "…", "url": "https://www.ornek.com/tr/", "name": "Kurumsal site" }
// PUT
{ "url": "https://www.ornek.com/tr", "name": "Kurumsal site", "status": "Paused" }
// Yanıt
{ "id": "…", "projectId": "…", "name": "Kurumsal site", "url": "https://www.ornek.com/tr", "host": "www.ornek.com", "status": "Active", "createdAtUtc": "…", "updatedAtUtc": null }
```
URL kuralları (ADR-016):
- Yalnızca `http`/`https`, standart port (80/443).
- Alan adı zorunlu; IP adresi kabul edilmez.
- Kullanıcı adı/parola ve query string olamaz.
- `localhost`, `*.local`, `*.internal`, `*.lan`, `*.home.arpa` vb. ve tek etiketli adlar reddedilir.

URL normalleştirilir: scheme ve host küçük harfe çevrilir, IDN adı punycode'a dönüşür, sondaki `/` ve `#fragment` atılır. Aynı ajans içinde aynı URL ikinci kez eklenemez (`409`); farklı ajanslar aynı siteyi izleyebilir. Proje yoksa veya başka ajansa aitse `422`.

Diğer tüm endpoint'ler (gelecekte eklenecekler dahil) varsayılan olarak `AgencyMember` gerektirir. Anonim endpoint listesi `EndpointSecurityTests` ile sabitlenmiştir.

### POST /api/v1/auth/login
İstek:
```json
{ "email": "ayse@ajans.com", "password": "••••••••••••", "agencyId": null }
```
`agencyId` yalnızca kullanıcı birden fazla ajansa üyeyse gereklidir ve kullanıcının kendi üyelikleri arasından olmalıdır.

Başarılı yanıt `200`:
```json
{ "accessToken": "eyJ…", "tokenType": "Bearer", "expiresAtUtc": "2026-11-11T09:15:00+00:00", "agencyId": "…", "role": "Owner" }
```
Refresh token yanıt gövdesinde dönmez; `Set-Cookie` ile gelir:
`agencyhub_refresh=…; path=/api/v1/auth; secure; samesite=strict; httponly; expires=…`

| Durum | Ne zaman |
|---|---|
| 400 | Email veya parola boş, ya da çok uzun |
| 401 | Bilinmeyen email, yanlış parola, kilitli veya pasif hesap. **Tümü aynı yanıtı döner.** |
| 403 | Aktif üyelik yok veya istenen `agencyId` kullanıcıya ait değil |
| 422 | Kullanıcı birden fazla ajansa üye ve `agencyId` verilmedi |
| 429 | Rate limit aşıldı (`Retry-After` header'ı ile) |

### POST /api/v1/auth/refresh
Gövde yok; refresh cookie'si tarayıcı tarafından otomatik gönderilir (Angular: `withCredentials: true`).
- `200`: Login ile aynı gövde ve **yeni** refresh cookie'si. Eski token artık geçersizdir.
- `401`: Cookie yok, token geçersiz, süresi dolmuş veya iptal edilmiş, kullanıcı ya da üyelik pasif. **Daha önce kullanılmış bir token gönderilirse o oturumun tüm token'ları iptal edilir.**

### POST /api/v1/auth/logout
Gövde yok. Oturumun tüm refresh token'larını iptal eder ve cookie'yi siler. Her zaman `204` döner. Access token süresi dolana kadar (≤15 dk) geçerli kalır; istemci onu bellekten silmelidir.

### GET /api/v1/auth/me
```json
{ "userId": "…", "email": "ayse@ajans.com", "displayName": "Ayşe", "agencyId": "…", "role": "Owner" }
```
`403`: Kullanıcının bu ajanstaki üyeliği pasifleştirilmiş.

### İki adımlı doğrulama ile giriş
`POST /api/v1/auth/login` MFA açık hesapta token **vermez**; `200 { mfaRequired: true, mfaToken, expiresAtUtc }` döner (refresh cookie yok). Ardından:
`POST /api/v1/auth/login/mfa` (anonim, auth rate limit) `{ mfaToken, code }` → `AuthResponse` + refresh cookie. `code`: 6 haneli doğrulayıcı kodu veya kurtarma kodu (`ABCDE-FGHIJ`). Geçersiz/süresi dolmuş challenge veya hatalı kod → 401; hatalı kodlar kilitleme sayacına eklenir.

### Hesabım (`/api/v1/account`, her rol)
| Metot | Yol | Açıklama |
|---|---|---|
| PUT | `/profile` | `{ displayName }` |
| POST | `/password` | `{ currentPassword, newPassword }` → 204; tüm oturumlar kapanır. Yanlış mevcut parola 422 |
| GET | `/mfa` | `{ enabled, recoveryCodesRemaining }` |
| POST | `/mfa/setup` | `{ secret, otpauthUri }` (bekleyen kurulum) |
| POST | `/mfa/enable` | `{ code }` → `{ recoveryCodes: [10] }` (yalnızca bir kez gösterilir) |
| POST | `/mfa/disable` | `{ password, code }` → 204 |
| POST | `/mfa/recovery-codes` | `{ code }` → yeni 10 kod |

### Kullanıcılar ve davetler (`/api/v1/users`, Sahip/Yönetici)
| Metot | Yol | Açıklama |
|---|---|---|
| GET | `/` | Üyeler: userId, email, displayName, role, isActive, mfaEnabled, joinedAtUtc, isCurrentUser |
| PUT | `/{userId}/role` | `{ role }`; kendi rolü, sahip (yönetici için) ve son sahip değiştirilemez → 403 |
| POST | `/{userId}/deactivate` · `/{userId}/activate` | Pasifleştirme o ajanstaki oturumları kapatır |
| GET | `/invitations` | Bekleyen davetler (belirteç dönmez) |
| POST | `/invitations` | `{ email, role }` → 201; aynı e-postaya önceki davet geçersizleşir; üye zaten varsa 409; yönetici "Owner" davet edemez → 403 |
| DELETE | `/invitations/{id}` | İptal |

Anonim (belirteç kimlik bilgisidir, POST gövdesinde taşınır): `POST /api/v1/invitations/preview { token }` → `{ agencyName, email, role, hasAccount, expiresAtUtc }`; `POST /api/v1/invitations/accept { token, displayName?, password }` → 204. Geçersiz/kullanılmış/süresi dolmuş belirteç → 404 (ayırt edilmez).

### Görevler (`/api/v1/tasks`)
Okuma: üye · yazma: editör · silme: yönetici.
| Metot | Yol | Açıklama |
|---|---|---|
| GET | `/` | Filtreler: `status, assigneeId, websiteId, projectId, mine, overdue, includeClosed, search, page, pageSize` |
| GET | `/summary` | Durum sayıları, geciken, bu hafta, bana atanan, proje bazında açık iş/saat/maliyet |
| GET | `/assignees` | Atanabilir üyeler (izleyiciler hariç) |
| GET | `/{id}` | `{ item, history[] }` |
| POST | `/` · PUT `/{id}` | `{ title, description, type, status, priority, assigneeUserId, dueDate (yyyy-MM-dd), projectId, websiteId, estimatedHours, cost }`; site verilirse proje oradan türetilir (uyuşmazlık 422) |
| POST | `/from-action/{actionId}` | 201; açık görev zaten varsa 409 |
| POST | `/{id}/comments` `{ text }` · `/{id}/time` `{ hours (0–24], note }` | |
| DELETE | `/{id}` | |

### Güvenlik Merkezi (`/api/v1/security`)
| Metot | Yol | Rol | Açıklama |
|---|---|---|---|
| GET | `/overview`, `/sites`, `/sites/{websiteId}/findings`, `/scans`, `/changes` | üye | Risk skoru, doğrulama talimatları, son tarama, onaylanmamış script hostları, değişiklik geçmişi |
| POST | `/sites/{websiteId}/verification` | yönetici | Belirteç ve talimatlar (TXT adı/değeri, dosya adresi) |
| POST | `/sites/{websiteId}/verification/check` · `/verification/reset` | yönetici | Kontrolü sıraya alır (Worker) · yeni belirteç |
| POST | `/sites/{websiteId}/approve-scripts` | yönetici | Son anlık görüntüdeki script hostlarını onaylar ve yeniden tarar |
| POST | `/sites/{websiteId}/scan-now` | editör | 202; doğrulanmamış site → 422 |

### Alan adı ve e-posta: `GET /api/v1/domains` (üye)
Site başına alan adı, RDAP durumu, bitiş (gün), kayıt firması, nameserver (önceki ve değişim zamanı), SPF, DMARC, MX.

### Entegrasyonlar: `/api/v1/integrations/channels` (yönetici)
GET liste · POST `{ name, kind: Teams|Telegram, events: "SiteDown, SiteRecovered, Report", isEnabled, webhookUrl | botToken + chatId }` · PUT `/{id}` (boş gizli alanlar eskisini korur) · DELETE `/{id}` · POST `/{id}/test` → `{ success, error }`. Gizli bilgiler yanıtta asla dönmez; Teams adresi izinli Microsoft host'u değilse 422.

### Raporlar ve AI Danışmanı (`/api/v1/insights`)
| Metot | Yol | Rol |
|---|---|---|
| GET | `/report` (JSON) · `/report.xlsx` (Excel) | üye |
| POST | `/report/send` → `{ recipients }` | yönetici |
| GET / PUT | `/settings` `{ weeklyReportEnabled, aiEnabled }` | GET üye · PUT yönetici |
| GET | `/advisor/status`, `/advisor/runs` (son 10) | üye |
| POST | `/advisor/runs` → çalıştırma (source `Ai` veya `Rules`, summary, items[priority,title,website,why,evidence,recommendation,effort,confidence], note) · AI 10 dk içinde tekrar → 422 | editör |

### Trafik (`/api/v1/traffic`)
| Metot | Yol | Rol |
|---|---|---|
| GET | `/status`, `/sites` (kaynak eşlemesi + son GA4/SC/Clarity özeti) | üye |
| POST | `/sites/{websiteId}/refresh` | editör |
| POST | `/google/connect` → `{ url }` (accounts.google.com) · DELETE `/google` · GET `/google/properties` · PUT `/sites/{websiteId}/sources` `{ ga4PropertyId, searchConsoleSite, clarityProjectId, clarityToken ("-" siler) }` | yönetici |
| GET | `/google/callback?code&state` (**anonim**, Google yönlendirmesi) → 302 `WebClient:BaseUrl/traffic?google=connected|denied|failed|invalid` | – |

### CRM (`/api/v1/crm`, F1 – 2026-11-18)
Okuma: üye · yazma: editör · aday/fırsat silme: yönetici · aktivite/kişi silme: editör. Tüm kimlikler ajans içinde doğrulanır; başka ajansın kaydı → 404, başka ajansın müşterisine bağlama → 404/422.
| Metot | Yol | Açıklama |
|---|---|---|
| GET | `/summary` | Açık aday, bu ay yeni aday, açık fırsat, huni tutarı ve ağırlıklı tahmin (para birimi bazında `[{currency, amount}]`), bu ay kazanılan, geciken/bugün/bana ait açık aktivite |
| GET | `/users` | Sorumlu atanabilecek üyeler (izleyiciler hariç) |
| GET | `/clients/{clientId}/overview` | **Müşteri 360°:** müşteri, kişiler, fırsatlar, planlı aktiviteler, geçmiş (son 20, tamamlanan veya düz kayıt), projeler → siteler → açık aksiyon / kritik-yüksek sayısı, açık huni ve kazanılan toplam |
| GET | `/leads` | `page, pageSize, status, ownerId, includeClosed, search`; varsayılan: yalnızca açık adaylar |
| GET · POST · PUT | `/leads/{id}` · `/leads` · `/leads/{id}` | `{ name, company, email, phone, source, status (New/Contacted/Qualified), ownerUserId, estimatedValue, notes }`; kapatma durumları (Converted/Lost) PUT ile verilemez → 400; kapalı aday düzenlenemez → 422 |
| POST | `/leads/{id}/convert` | `{ existingClientId?, createOpportunity, opportunityTitle?, amount? }` → `{ clientId, opportunityId?, contactId }`. Yeni müşteri (ad = firma ya da kişi) veya mevcut müşteri; kişi birincil ilgili kişi olur (müşterinin birincil kişisi yoksa); adayın aktiviteleri müşteriye taşınır. Kapalı aday → 422 |
| POST | `/leads/{id}/lose` `{ reason }` · `/leads/{id}/reopen` | Neden zorunlu (400); yalnızca kaybedilen aday yeniden açılır (422) |
| DELETE | `/leads/{id}` | Dönüştürülmüş aday silinemez (409); bağlı, müşteriye taşınmamış aktiviteler de silinir |
| GET | `/pipeline?ownerId=` | 4 açık aşama (her biri en çok 50 kart), adet, tutar ve ağırlıklı tutar (para birimi bazında), bu ay kazanılan/kaybedilen ve kazanma oranı |
| GET | `/opportunities` · `/opportunities/{id}` | `page, pageSize, stage, clientId, ownerId, includeClosed, search` |
| POST · PUT | `/opportunities` · `/opportunities/{id}` | `{ clientId, title, amount, currency (3 harf, varsayılan TRY), ownerUserId, expectedCloseDate (yyyy-MM-dd), notes, probability (0–100, boş: aşama varsayılanı) }`; müşterisi değiştirilemez (422) |
| POST | `/opportunities/{id}/stage` | `{ stage, lostReason? }`; Lost için neden zorunlu (422). Olasılık aşama varsayılanına döner (10/25/50/75/100/0); her değişiklik "Aşama: X → Y" notu olarak geçmişe yazılır |
| DELETE | `/opportunities/{id}` | Kazanılmış fırsat silinemez (409) |
| GET | `/activities` | `view = open \| overdue \| today \| upcoming \| log` (varsayılan log), `leadId, opportunityId, clientId, mine, page, pageSize`; bilinmeyen görünüm → 422 |
| POST · PUT | `/activities` · `/activities/{id}` | `{ type (Call/Meeting/Email/Note/Task), subject, body, dueAtUtc, completed, ownerUserId (boş: ben), leadId, opportunityId, clientId, contactId }`; en az bir bağlantı zorunlu (400); fırsat verilirse müşteri ondan türetilir |
| POST | `/activities/{id}/complete` | İlk tamamlama zamanı korunur |
| GET | `/clients/{clientId}/contacts` | Birincil kişi önce |
| POST · PUT · DELETE | `/contacts` · `/contacts/{id}` | `{ clientId, fullName, title, email, phone (rakam, boşluk, + ( ) -), isPrimary, notes }`; müşteri başına tek birincil kişi; kişi silinince aktiviteler korunur, bağlantı kaldırılır |

İstemci silme (`DELETE /api/v1/clients/{id}`) artık CRM kaydı (fırsat, kişi, aktivite) veya teklif varsa da **409** döner (`IClientReferenceCheck`).

### Satış: katalog ve teklifler (`/api/v1/sales`, F2 – 2026-11-18)
Okuma: üye · yazma: editör · ürün silme ve ayarlar: yönetici. Fiyatlar **KDV hariç**; KDV oranları 0/1/10/20. Tutarlar 2 hane, yarım yukarı (AwayFromZero). Aylık/yıllık kalemler dönem başına fiyatlanır.
| Metot | Yol | Açıklama |
|---|---|---|
| GET · PUT | `/settings` | `{ quotePrefix (1–10 harf/rakam, varsayılan TKL), validityDays (1–365, varsayılan 30), defaultTerms }` |
| GET | `/summary` | Taslak, yanıt bekleyen (adet + KDV hariç tutar, para birimi bazında), 7 gün içinde dolacak, süresi dolmuş, bu ay kabul/ret |
| GET | `/products` | `page, pageSize, search, includeInactive` |
| GET · POST · PUT | `/products/{id}` · `/products` · `/products/{id}` | `{ name, code (ajans içinde tekil, 409), description, unit (Piece/Hour/Day/Month/Year/Package/Project), unitPrice, currency, vatRate, recurrence (None/Monthly/Yearly), isActive }` |
| DELETE | `/products/{id}` | Teklifte kullanılmışsa 409 (pasif yapın) |
| GET | `/quotes` | `page, pageSize, status, clientId, opportunityId, includeSuperseded, search`; varsayılan: revize edilmiş eski sürümler gizli |
| GET | `/quotes/{id}` | Satırlar, KDV dökümü, aylık/yıllık tekrarlayan toplam, tüm sürümler, ajans adı (yazdırma için) |
| POST · PUT | `/quotes` · `/quotes/{id}` | `{ clientId, opportunityId?, title, recipientName?, recipientEmail?, currency?, issueDate?, validUntil?, discountPercent?, notes?, terms?, lines: [{ productId?, description, quantity (>0, 3 hane), unit, unitPrice, discountPercent?, vatRate, recurrence }] }` (en çok 100 satır). Numara otomatik: `<önek>-<yıl>-<4 hane>`, ajans + yıl bazında. Yalnızca taslak düzenlenir (422); müşteri değiştirilemez; fırsat aynı müşteriye ait olmalı (422) |
| POST | `/quotes/{id}/send` | `{ sendEmail, to?, message? }` → `{ quote, emailSent, emailError }`. Taslak → Gönderildi; satırsız teklif → 422; e-posta istenip adres yoksa 422. Bağlı fırsat "Teklif" aşamasına geçer, tutarı teklifin KDV hariç toplamı olur |
| POST | `/quotes/{id}/accept` `{ note? }` · `/quotes/{id}/reject` `{ reason }` | Yalnızca gönderilmiş teklif (422). Kabulde bağlı fırsat "Kazanıldı"; her iki karar da satış geçmişine yazılır |
| POST | `/quotes/{id}/revise` | Gönderilmiş/reddedilmiş teklif → aynı numarada yeni taslak (`-R1`, `-R2`…), eski sürüm "Revize edildi" → 201 |
| DELETE | `/quotes/{id}` | Yalnızca taslak (409); revizyon taslağı silinirse önceki sürüm eski durumuna döner |

### Finans: fatura, cari, kasa, gider (`/api/v1/finance`, F3 – 2026-11-18)
Tüm okuma ve yazma: **editör** (Viewer 403). İptaller, hesap/kategori yönetimi, ayarlar, tedarikçi silme: **yönetici**. Tutarlar belge para biriminde; bakiyeler para birimi bazında (asla toplanmaz). Numaralı belgeler silinmez, iptal edilir (ADR-039).
| Metot | Yol | Açıklama |
|---|---|---|
| GET · PUT | `/settings` | `{ invoicePrefix (FTR), returnPrefix (IAD, faturadan farklı), receiptPrefix (TAH), paymentTermDays (0–365, 15), rateKind (ForexSelling/ForexBuying), invoiceNotes }` |
| GET | `/summary` | Açık alacak, vadesi geçmiş (tutar + adet), açık borç, bu ay faturalanan (KDV hariç, iade düşülmüş) / tahsilat / gider, taslak sayısı, hesap bakiyeleri |
| GET | `/rates?date=` | Belge tarihinden **önceki** son TCMB bülteni (yoksa aynı gün): `[{ currency, bulletinDate, forexBuying, forexSelling, suggested }]` |
| GET | `/aging?type=receivable\|payable` | Vadesi gelmemiş / 1–30 / 31–60 / 61–90 / 90+; toplamlar ve taraf bazında satırlar, para birimi bazında |
| GET | `/export?from&to` | `.xlsx`: Faturalar, Tahsilat ve ödemeler, Giderler (belge tarihine göre, varsayılan bu ay), Cari bakiyeler. Formül enjeksiyonu yok (metin hücreleri) |
| GET | `/clients/balances` | Müşteri × para birimi: borç, alacak, bakiye (+ = müşteri borçlu), vadesi geçmiş |
| GET | `/clients/{clientId}/statement` | Cari ekstre: tarih sıralı, yürüyen bakiye; para birimi bazında |
| GET · PUT | `/clients/{clientId}/billing` | `{ legalName, taxNumber (10 VKN / 11 TCKN hane), taxOffice, address, city, email }`; kayıt yoksa müşteri adıyla varsayılan döner (`isSaved=false`) |
| GET | `/invoices` | `page, pageSize, kind, status, clientId, quoteId, openOnly, overdueOnly, from, to, search` |
| GET | `/invoices/{id}` | Satırlar, KDV dökümü, TL karşılığı, tahsilatlar, iadeler, teklif/orijinal fatura numarası, ajans adı ve fatura alt notu |
| POST · PUT | `/invoices` · `/invoices/{id}` | `{ clientId, billing?, currency?, exchangeRate?, issueDate?, dueDate?, discountPercent?, notes?, lines: [{ productId?, description, quantity, unit, unitPrice, discountPercent?, vatRate }] }`. Taslak oluşturur/günceller; billing yoksa kayıtlı fatura bilgisi; dövizde kur yoksa TCMB önerisi, o da yoksa **422**. Kesilmiş fatura düzenlenemez (422), müşteri değişmez |
| POST | `/invoices/from-quote/{quoteId}` | Yalnızca kabul edilmiş teklif (422); satırlar, genel iskonto ve para birimi kopyalanır → taslak (201) |
| POST | `/invoices/{id}/issue` | Sıradaki numara (`FTR-YYYY-000001`, iade `IAD-…`), boşluksuz; satırsız/sıfır tutar, unvansız veya kalan tutarı aşan iade → 422. İlk kesimde müşteri fatura bilgisi kaydedilir |
| POST | `/invoices/{id}/cancel` `{ reason }` | Yönetici. Yalnızca kesilmiş; tahsilatı/iadesi varsa 422. İade iptal edilirse orijinal yeniden açılır |
| POST | `/invoices/{id}/return` | Kesilmiş satış faturasından iade taslağı (kalemler kopyalanır) → 201 |
| DELETE | `/invoices/{id}` | Yalnızca taslak (409) |
| GET | `/payments` · `/payments/{id}` | `kind, accountId, clientId, supplierId, includeCancelled, from, to` |
| POST | `/payments` | `{ kind (ClientCollection/ClientRefund/SupplierPayment/Transfer), accountId, targetAccountId?, clientId?, supplierId?, date?, amount, exchangeRate?, description?, allocations?: [{ documentId, amount }] }`. Para birimi = hesabınki. Tahsilat makbuz numarası alır; dağıtım: tahsilat → aynı müşteri + para birimindeki kesilmiş faturalar, ödeme → aynı tedarikçinin giderleri; açık tutarı veya ödeme tutarını aşamaz (422). Dağıtılmayan kısım avanstır. Virman: aynı para birimi, farklı hesap |
| POST | `/payments/{id}/cancel` `{ reason }` | Yönetici. Dağıtımlar geri alınır, numara korunur |
| GET · POST · PUT · DELETE | `/accounts[/{id}]` | Liste (bakiye = açılış + giriş − çıkış) editör; yazma yönetici. `{ name, type (Cash/Bank/CreditCard/Other), currency (sonradan değişmez), iban?, openingBalance, isActive }`; hareketi olan hesap silinemez (409) |
| GET | `/accounts/{id}/transactions` | Yürüyen bakiyeli hesap hareketleri |
| GET · POST · PUT · DELETE | `/suppliers[/{id}]` | `{ name, taxNumber?, taxOffice?, email?, phone?, address?, notes?, isActive }`; liste borç bakiyesiyle; gideri/ödemesi olan silinemez (409) |
| GET | `/suppliers/{id}/statement` | Tedarikçi ekstresi (bakiye + = ajansın borcu) |
| GET · POST · PUT · DELETE | `/expense-categories[/{id}]` | İlk listede 8 varsayılan kategori; ad tekil (409); kullanılan silinemez (409) |
| GET · POST · PUT · DELETE | `/expenses[/{id}]` | `{ categoryId, supplierId?, description, documentNumber?, expenseDate, dueDate?, currency?, exchangeRate?, netAmount, vatRate, payFromAccountId?, paidOn? }`. `payFromAccountId` tamamını hemen öder (hesap aynı para biriminde olmalı, 422). Ödenmiş gider silinemez (409); toplam ödenenin altına inemez, para birimi/tedarikçi değişemez (422) |

İstemci silme artık fatura veya tahsilat varsa da **409** döner.

#### Abonelikler ve otomasyon (`/api/v1/finance`, F4 – 2026-11-19, ADR-041)
Okuma/yazma editör; abonelik silme ve "şimdi çalıştır" yönetici.
| Metot | Yol | Açıklama |
|---|---|---|
| GET | `/subscriptions?status&clientId` | Dönem başına net/brüt tutar, sonraki fatura tarihi, son hata |
| GET | `/subscriptions/{id}` | + son 60 dönem faturası |
| POST · PUT | `/subscriptions` · `/subscriptions/{id}` | `{ clientId, title, period (Monthly/Yearly), currency?, startDate, endDate?, discountPercent?, autoIssue, notes?, lines: [fatura satırı] }` (1–50 satır). Müşteri değişmez; ilk faturadan sonra başlangıç, dönem ve para birimi değişmez (422) |
| POST | `/subscriptions/from-quote/{quoteId}` | `{ startDate, autoIssue }` → kabul edilmiş teklifin aylık ve yıllık kalemlerinden dönem başına bir abonelik (liste). Kabul edilmemiş / tekrarlayan kalemi olmayan → 422 |
| POST | `/subscriptions/{id}/pause` · `/resume` · `/end` `{ lastDay }` | Duraklat / devam (kaçırılan dönemler atlanır) / bitir |
| POST | `/subscriptions/{id}/invoice-now` | Vadesi gelmiş dönemin faturası (taslak veya kesilmiş); dönem gelmemişse veya kur yoksa 422 |
| DELETE | `/subscriptions/{id}` | Yönetici; faturası varsa 409 |
| GET | `/automation` | Son çalışma tarihi/özeti + hatırlatma/özet ayarları |
| POST | `/automation/run` | Yönetici. Bugünün otomasyonunu hemen çalıştırır (idempotent; Worker o gün tekrar çalıştırmaz) |

Ek alanlar: `PUT /settings` → `clientRemindersEnabled?`, `teamDigestEnabled?` (null = değişmez); `PUT /clients/{id}/billing` → `remindersDisabled?`; `GET /invoices/{id}` → `subscriptionId`, `periodStart`, `periodEnd`, `reminders[{ stage, sentAtUtc, recipient }]`.

#### e-Fatura / e-Arşiv (`/api/v1/finance`, F5 – 2026-11-19, ADR-040)
API yalnızca kuyruğa alır ve okur; gönderim Worker'dadır. Okuma editör; ayarlar ve e-Arşiv iptali yönetici.
| Metot | Yol | Açıklama |
|---|---|---|
| GET | `/e-invoice/settings` | Ayarlar + `hasSecret` + `missing` (göndermek için eksikler). **Sır asla dönmez** |
| PUT | `/e-invoice/settings` | Yönetici. `{ provider ("Simulator"), isEnabled, username?, secret? (yalnızca yazılır; null = mevcut kalır), clearSecret, senderAlias?, sellerLegalName, sellerTaxNumber (10/11 hane), sellerTaxOffice, sellerAddress, sellerDistrict?, sellerCity, sellerEmail?, sellerPhone?, eInvoicePrefix, eArchivePrefix (tam 3 harf/rakam, farklı), defaultProfile (Basic/Commercial), autoSendOnIssue }` |
| GET | `/e-documents?status=` | Son 200 e-belge |
| GET | `/invoices/{id}/e-document` | E-belge durumu; yoksa **204** |
| POST | `/invoices/{id}/e-document` | Kesilmiş faturayı kuyruğa alır (Queued). Ayar eksik veya fatura taslak/iptal → 422; zaten varsa 409; `Failed` olan aynı numara ve ETTN ile yeniden kuyruğa alınır |
| POST | `/invoices/{id}/e-document/cancel` | Yönetici. Yalnızca gönderilmiş e-Arşiv (iptal talebi, Worker yapar); e-Fatura → 422 |
| GET | `/invoices/{id}/e-document/xml` | Gönderilen UBL-TR XML (`<resmi numara>.xml`); hazırlanmadıysa 422 |

Durumlar: `Queued` → `Submitted` → `Delivered` (temel / e-Arşiv) · `Accepted`/`Rejected` (ticari) · `Failed` (kalıcı hata veya 8 deneme) · `Cancelled` (e-Arşiv). Gönderilmiş e-belgesi olan fatura `/invoices/{id}/cancel` ile iptal edilemez (422).

### Akış Stüdyosu (`/api/v1/automation`, 2026-11-22, ADR-044)
**Tüm uçlar yalnızca Sahip/Yönetici** (`AgencyAdmin`). Başka ajansın akışı 404. Akışlar Worker'da çalışır; API yalnızca tanımı saklar, test eder ve kuyruğa alır.
| Metot | Yol | Açıklama |
|---|---|---|
| GET | `/catalog` | Kullanılabilir olaylar ve alanları (`hidden` = yalnızca eylemlerin kullandığı kimlikler), ortak alanlar (`workflowName`, `runDate`), işleçler (alan türüne göre), eylemler ve ayarları, 4 hazır şablon |
| GET | `/workflows` | Liste: durum, yayındaki sürüm, `hasUnpublishedChanges`, tetikleyici özeti, sıradaki/son çalışma, son 7 gün çalışma ve hata sayısı |
| GET | `/workflows/{id}` | Ayrıntı: `draft` ve `published` tanımları, sürümler (yayınlayan), sıradaki çalışma |
| POST | `/workflows` | `{ name, description?, definition }` → 201, taslak (çalışmaz). Tanım katalogla doğrulanır; hatalar 400 `errors["definition.actions[0].title"]` biçiminde, **Türkçe** mesajlarla |
| PUT | `/workflows/{id}` | Taslağı günceller; yayındaki sürüm değişmez |
| POST | `/workflows/{id}/publish` | Taslağı yeniden doğrular (üyeler hâlâ etkin mi), yeni değişmez sürüm oluşturur ve akışı açar |
| POST | `/workflows/{id}/enable` · `/disable` | Aç/kapat (açmak için en az bir kez yayınlanmış olmalı → yoksa 422) |
| POST | `/workflows/{id}/test` | `{ data?: { alan: değer } }` → kuru çalıştırma: taslak + örnek veriler; koşul sonuçları ve doldurulmuş eylem önizlemeleri. **Yan etkisi yok, kaydedilmez** |
| POST | `/workflows/{id}/run` | `{ data? }` → **202** `{ eventId }`; yayındaki sürüm Worker tarafından çalıştırılır. Yalnızca görünür alanlar kabul edilir (her değer en fazla 500 karakter). Yayınlanmamışsa 422 |
| GET | `/workflows/{id}/runs?page=&pageSize=` | Çalışma geçmişi (en yeni önce): durum (`Running`/`Succeeded`/`Failed`/`ConditionsNotMet`/`RateLimited`), sürüm, adımlar (`Succeeded`/`Failed`/`Skipped` + mesaj), olay verisi (etiket/değer) |
| DELETE | `/workflows/{id}` | 204; sürümler ve geçmiş de silinir |

**Tanım (`definition`):**
`{ trigger: { kind: "Event"|"Schedule"|"Manual", eventType?, schedule?: { frequency: "Daily"|"Weekly"|"Monthly", hour, minute, dayOfWeek?, dayOfMonth? (1–28) } }, conditions?: { match: "All"|"Any", rules: [{ field, operator, value? }] } (en fazla 10), actions: [{ type, parameters: { anahtar: değer } }] (1–10) }`

**2. aşama (ADR-045):**
| Metot | Yol | Açıklama |
|---|---|---|
| GET | `/workflows/{id}/webhook` | `{ path, tokenHeader: "X-Yaka-Token", triggerToken, signingSecret }` — yalnızca Sahip/Yönetici; anahtar yoksa oluşturur |
| POST | `/workflows/{id}/webhook/rotate` | İki anahtarı da yeniler; eskiler hemen geçersiz |
| POST | `/api/v1/hooks/automation/{id}` | **Anonim**, başlık `X-Yaka-Token` zorunlu, isteğe bağlı `Idempotency-Key` (en fazla 100 karakter). Gövde: JSON nesnesi, ≤ 16 KB; yalnızca tetikleyicide tanımlı alanlar alınır. 202 `{ eventId }` · 404 (bilinmeyen akış **veya** yanlış anahtar) · 409 (yayında/açık değil ya da webhook tetikleyicili değil) · 400 (nesne değil) · 413 · 429 (IP başına dakikada 60) |
| GET | `/api/v1/approvals?status=pending\|all` | **Tüm üyeler.** Kendisine yöneltilen onay istekleri (yönetici: hepsi), en fazla 100; `canDecide` |
| GET | `/api/v1/approvals/pending-count` | `{ count }` — kullanıcının karar verebileceği bekleyen istekler |
| POST | `/api/v1/approvals/{id}/approve` · `/reject` | `{ comment? }` (≤ 500). Başkasına yöneltilmiş: üye için 404, yönetici için 403; karar verilmiş/süresi dolmuş: 422; eşzamanlı karar: 409 |

Yeni tanım alanları: `trigger.kind: "Webhook"` + `trigger.webhookFields: [{ key, label, type: "Text"|"Number" }]` (en fazla 20); dal adımı `{ type: "flow.branch", parameters: {}, conditions, then: [...], else: [...] }`. Hata yolları iç içedir: `definition.actions[1].then[0].title`. Çalışma durumları ek olarak `Waiting`, `AwaitingApproval`, `Stopped`; adım durumu `Waiting`; adımlarda `path` ("2 › Evet 1") ve `depth`; çalışmada `resumeAtUtc`.

Giden webhook isteği: `POST` JSON `{ workflow, workflowId, runId, trigger, sentAtUtc, message?, data: { görünür alanlar } }`, başlıklar `X-Yaka-Timestamp` (Unix saniye), `X-Yaka-Signature: sha256=<hex HMAC-SHA256(imza anahtarı, "{timestamp}.{gövde}")>`, `X-Yaka-Delivery: {runId}-{adım}`. 2xx dışındaki yanıt adımı "Hata" yapar.

Olaylar: `website.down`, `website.recovered`, `lead.created`, `quote.accepted`, `task.completed`, `invoice.issued` (invoiceNumber, clientName, grandTotal, openAmount*, currency, dueDate, paymentStatus*: Unpaid/PartiallyPaid/Paid/Cancelled — * bekleme/onaydan sonra güncellenir). Akış kontrolü: `flow.wait` (amount 1–999, unit Minutes/Hours/Days, en fazla 90 gün), `flow.approval` (approver Admins/Member, approverUserId, title, message, timeoutDays 1–30), `flow.branch`. `webhook.send` (url: https, 443; message). Eylemler: `notify.chat` (title, message), `email.members` (recipients: Admins/AllMembers/Member, userId, subject, body — yalnızca ajans üyelerine), `task.create` (title, description, priority, assigneeUserId, dueInDays 0–365), `crm.followup` (subject, body, ownerUserId, dueInDays; yalnızca müşteri içeren olaylarda). Metinlerde `{{alan}}` yer tutucusu kullanılabilir; bilinmeyen veya gizli alan 400 döner. Zamanlar Türkiye saatidir.
### Kodsuz özelleştirme (2026-11-22, ADR-046)
| Metot | Yol | Yetki | Açıklama |
|---|---|---|---|
| GET | `/api/v1/custom-fields?entityType=Client\|Project\|Task` | Üye | Alan tanımları `{ id, entityType, key, label, type, options, isRequired, sortOrder }` |
| POST · PUT · DELETE | `/api/v1/custom-fields[/{id}]` | Yönetici | `{ entityType, label, type: Text\|LongText\|Number\|Date\|Choice\|Checkbox, options?, isRequired, sortOrder? }`; anahtar sunucuda üretilir, tür/kayıt türü güncellemede değişmez; tür başına en fazla 30 (422) |
| GET | `/api/v1/custom-fields/values/{entityType}/{entityId}` | Üye | `{ fields, values: { anahtar: metin }, updatedAtUtc }`; kayıt bu ajansta yoksa 404 |
| PUT | `/api/v1/custom-fields/values/{entityType}/{entityId}` | Düzenleyici | `{ values }`; hatalar 400 `errors["values.<anahtar>"]`; tarih `yyyy-MM-dd`, onay kutusu `true/false` |
| GET · POST · PUT · DELETE | `/api/v1/forms[/{id}]` | Yönetici | `{ name, description?, fields: [{ key?, label, type (+Email, Phone), required, options?, placeholder? }] (1–20), successMessage?, createLead, leadMapping: { nameField, emailField?, phoneField?, companyField? }, isPublished }`; yanıt `publicToken`, `submissionCount` |
| POST | `/api/v1/forms/{id}/rotate-link` | Yönetici | Yeni bağlantı anahtarı; eskisi hemen 404 |
| GET | `/api/v1/forms/{id}/submissions?page=&pageSize=` | Yönetici | `{ id, submittedAtUtc, answers: [{ label, value, fileId? }], leadId }` (dosya yanıtında `value` = dosya adı, `fileId` dolu) |
| GET | `/api/v1/forms/{id}/submissions/{submissionId}/files/{fileId}` | Yönetici | Ek dosya; **her zaman indirme** (`Content-Disposition: attachment`), tür sunucuda içerikten belirlenir; başka ajansın/forma ait olmayan 404 (ADR-052) |
| GET | `/api/v1/public/forms/{token}` | **Anonim** | `{ name, description, fields, captchaSiteKey?, hasLogo }` (yalnızca yayındaki form; aksi 404). `captchaSiteKey` doluysa gönderirken reCAPTCHA yanıtı gerekir |
| POST | `/api/v1/public/forms/{token}` | **Anonim** | `{ values: { anahtar: metin\|sayı\|bool\|dosya-kimliği }, hp, captchaToken? }` → 200 `{ message }`; 400 alan hataları / CAPTCHA eksik-yanlış; 404; 413 (> 32 KB); 429 (IP başına dakikada 20 `RateLimiting:PublicFormPermitLimitPerMinute`, form başına saatte 60 `Customization:MaxSubmissionsPerFormPerHour`); 503 CAPTCHA servisine ulaşılamadı |
| POST | `/api/v1/public/forms/{token}/files` | **Anonim** | `multipart/form-data` (tek `file`), en fazla 5 MB; yalnızca PDF/PNG/JPG/DOCX/XLSX (içerik + uzantı eşleşmeli) → 200 `{ fileId, name }`; 400 tür/boyut; 404 (formda dosya sorusu yok); 429 (ajansta 200 bekleyen dosya); gönderilmeyen dosyalar 24 saat sonra silinir. Cevap olarak `fileId` (32 hex) gönderilir |
| GET | `/api/v1/public/forms/{token}/logo` | **Anonim** | Ajans logosu (PNG/JPEG) ya da 404; 5 dk önbellek |
| GET · POST · DELETE | `/api/v1/saved-views[?page=tasks\|clients\|leads]` | Üye | `{ page, name, state: {…}, isShared }`; paylaşma yalnızca yönetici (403); yanıtta `isMine`, `canDelete` |

Akış Stüdyosu (4. aşama, ADR-047): şablonlar `category` döner ("Site izleme", "Satış ve CRM", "Finans", "Ekip ve görevler"); 8 şablon. Tuval yalnızca web görünümüdür, API değişmedi.

Akış Stüdyosu: `GET /automation/catalog` artık `eventFields` (olay türü → ajans özel alanları, anahtarlar `cfClient…`, `cfTask…`) ve `forms` (`{ id, name, fields }`) döner; yeni olay `form.submitted` (tetikleyicide `formId` zorunlu; alanlar `formName` + formun soruları).

### Ayarlar (2026-11-24, ADR-048)
| Metot | Yol | Yetki | Açıklama |
|---|---|---|---|
| GET | `/api/v1/settings/appearance` | Üye | `{ accentColor: "#RRGGBB"\|null, defaultTheme: "dark"\|"light" }` — panel her girişte uygular |
| GET | `/api/v1/settings/me` | Üye | `{ isPlatformAdmin }` — "Platform" sekmesini göstermek için |
| GET | `/api/v1/settings` | Yönetici | `{ groups: [{ id, label, description }], items: [{ key, group, label, description, type: Int\|Choice\|Color, unit, options, min, max, default, value, isCustom }] }` — yalnızca ajans kapsamlı ayarlar; `min/max/default` platformun daralttığı etkin değerlerdir |
| PUT | `/api/v1/settings` | Yönetici | `{ values: { anahtar: değer\|null } }`; `null` ya da boş = varsayılana dön. Hata 400 `errors["values.<anahtar>"]` (Türkçe); bilinmeyen/platform anahtarı 400. Yanıt güncel liste |
| GET | `/api/v1/platform/settings/audit` | Platform yöneticisi | Platform varsayılan/sınır değişiklikleri (son 100, yeniden eskiye): `{ key, label, oldValue, newValue ("varsayılan 180 · alt 90 · üst 365" ya da null), changedAtUtc, changedBy }` (ADR-053) |
| GET | `/api/v1/settings/audit` | Yönetici | Son 100 ayar değişikliği, yeniden eskiye: `{ key, label, oldValue, newValue, changedAtUtc, changedBy }`; `null` = varsayılan (logo için "yok"). Yalnızca bu ajansın kayıtları (ADR-052) |
| GET · PUT · DELETE | `/api/v1/settings/logo` | GET: Üye · PUT/DELETE: Yönetici | Ajans logosu. PUT `multipart/form-data` (`file`): yalnızca PNG/JPG, en fazla 512 KB (SVG reddedilir), 204; 400 tür/boyut, 413. GET resim ya da 404 |
| GET · PUT | `/api/v1/platform/settings` | Platform yöneticisi (`Platform:AdminEmails`; diğerleri 403) | GET: tüm ayarlar `{ key, scope, type, codeMin, codeMax, codeDefault, defaultOverride, minOverride, maxOverride, … }`; PUT `{ items: [{ key, defaultValue?, min?, max? }] }` — hepsi boş = platform değerini sil; alt/üst sınır yalnızca ajans kapsamlı tam sayı ayarlarında ve kod sınırları içinde, alt ≤ üst; varsayılan sınırların içinde olmalı |

Anahtarlar (saat dilimi: `region.timeZone`, seçenekler `Europe/Istanbul` (varsayılan), `Europe/London`, `Europe/Berlin`, `Europe/Athens`, `Asia/Dubai`, `Asia/Baku`, `America/New_York`, `America/Los_Angeles`, `UTC`; `GET /settings/appearance` yanıtında `timeZone` da döner): `finance.runHour` (0–23, 8), `finance.overdueTaskDays` (1–60, 7), `finance.quoteWarningDays` (1–14, 3), `finance.renewalWarningDays` (1–90, 30), `automation.maxRunsPerHour` (1–500, 30), `forms.maxSubmissionsPerHour` (1–1000, 60), `forms.captcha` (`on` varsayılan / `off`; yalnızca platformda reCAPTCHA anahtarları tanımlıysa etkili), `forms.submissionRetentionDays` (30–730, 365), `appearance.accentColor` (#RRGGBB ya da boş), `appearance.defaultTheme` (`dark`/`light`); yalnızca platform: `automation.eventRetentionDays` (1–365, 30), `automation.runRetentionDays` (7–730, 90).

## Access token içeriği
| Claim | Anlamı |
|---|---|
| `sub` | Kullanıcı ID |
| `agency_id` | Tenant. **Sunucu tenant'ı yalnızca buradan alır.** |
| `role` | `Owner` / `Admin` / `Member` / `Viewer` |
| `jti`, `iat`, `nbf`, `exp`, `iss`, `aud` | Standart claim'ler |

## Sözleşme kuralları
- **Taban yol:** `/api/v1/...`. Kırıcı değişiklik yeni sürümle (`v2`) yapılır.
- **Kimlik doğrulama:** `Authorization: Bearer <access_token>`. İstekte `agencyId` header'ı veya query parametresi gönderilse de yok sayılır (testli).
- **İsimlendirme:** JSON `camelCase`, tarihler ISO 8601, ID'ler GUID, enum'lar string (`"Active"`).
- **Fazladan JSON alanları yok sayılır.** Body'de `agencyId` gönderilse bile kayıt çağıranın ajansına yazılır (testli).
- **Eşzamanlılık:** güncellemelerde şimdilik son yazan kazanır (teknik borç 9).
- **Entity'ler asla dönmez** (testli); her endpoint'in kendi DTO'su vardır.
- **Sayfalama:** `?page=1&pageSize=20` (en fazla 100). Yanıt: `{ items, page, pageSize, totalCount, totalPages }`.
- **Uzun işler:** `202 Accepted` + `Location: /api/v1/jobs/{id}`.

## Hata formatı (RFC 9457)
```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.1",
  "title": "Validation failed",
  "status": 400,
  "detail": "One or more validation errors occurred.",
  "errors": { "Email": ["'Email' must not be empty."] },
  "traceId": "00-…"
}
```

| Durum | Anlamı |
|---|---|
| 400 | Doğrulama hatası (`errors` alanı ile), bozuk JSON, hatalı query parametresi |
| 401 | Kimlik doğrulanmadı. Anonim istemciler bilinmeyen route'larda da 401 alır (route keşfine karşı). |
| 403 | Yetki yok veya tenant ihlali (detay verilmez) |
| 404 | Kaynak yok **veya başka bir ajansa ait** |
| 409 | Çakışma |
| 422 | İş kuralı ihlali |
| 429 | Rate limit aşıldı |
| 500 | Beklenmeyen hata; destek için `traceId` iletilir |
