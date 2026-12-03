# CHANGELOG

Biçim: [Keep a Changelog](https://keepachangelog.com/tr/1.1.0/). Sürümleme: SemVer (ilk yayın 0.1.0).

## [Unreleased]

### Eklendi – 2026-12-03 (kalanlar: alan adı olayı, çıktılar, antivirüs, platform geçmişi, tuval – ADR-053)
- **"Alan adı bitiyor" tetikleyicisi (`domain.expiring`):** Alan Adları modülünün RDAP bitiş tarihi artık Akış Stüdyosu'na da gidiyor (önceki "veri kaynağı yok" notum yanlıştı). Bitişe 30 gün (ajans ayarı `domains.expiryWarningDays`, 1–90) ya da daha az kalınca her bitiş tarihi için bir kez; yenileme tarihi kaydırınca olay yeniden kurulur. Alanlar: alan adı, kalan gün, bitiş tarihi, kayıt kuruluşu.
- **Daha fazla eylem çıktısı:** `createdTaskDue` (oluşturulan görevin son tarihi) ve `crmFollowUpCreated` (CRM takibi yeni mi açıldı, yoksa zaten var mıydı; dalda kullanılabilir). Görev kimliği şablonlarda işe yaramadığı için eklenmedi.
- **Çıktı sırası denetimi:** Bir sonuç alanı (`createdTaskTitle`, `createdTaskDue`, `emailRecipientCount`, `crmFollowUpCreated`) üreten adımdan önce kullanılırsa akış kaydedilmez ve editör hangi adımın önce gelmesi gerektiğini söyler (eskiden sessizce boş yazılırdı). Bekleme ve dal yolları sayılır. **Davranış değişikliği:** ADR-050'deki "aynı e-postanın kendi alıcı sayısı boş" kullanımı artık hata.
- **Antivirüs kancası (ADR-053):** `Storage:Antivirus:Host` tanımlıysa form ekleri ClamAV'a (clamd INSTREAM) taranıp öyle saklanır; virüs bulunursa 400, tarayıcıya ulaşılamazsa **kapalı başarısız** 503 (dosya saklanmaz). Tanımlı değilse tarama yok (varsayılan). Adres yalnızca yapılandırmadan gelir (SSRF yok).
- **Platform ayarı geçmişi:** yeni global tablo `settings.PlatformSettingAudit` (migration `AddPlatformSettingAudit`); platform yöneticisinin varsayılan/sınır değişiklikleri kaydedilir, Ayarlar › Platform altında listelenir (`GET /api/v1/platform/settings/audit`).
- **Tuval:** serbest taşınan düğümü ana akışa bağlayan kesik çizgi; dal düğümü artık ◆ tutamacından sürüklenerek taşınır (içindeki adımlar sürüklemeyi başlatmaz).
- Test: backend 879/879 (yeni: alan adı olayı, platform geçmişi, çıktı sırası, ClamAV istemcisi ve tarama entegrasyonu), web 136/136. **Canlı:** aday yenileyicisi (bekleme sırasında aday durumu/değeri değişti, e-posta "İletişime geçildi" yazdı), akış dışa aktarma (indirmeden içerik doğrulandı), dal sürükleme, bağlantı çizgisi, çıktı sırası hatası (gerçek API'den 400). Site ve görev yenileyicisi canlıda ayrıca denenmedi (aynı motor yolu).

### Eklendi – 2026-12-01 (form güvenliği, dosyalar, logo ve ayar geçmişi – ADR-052)
- **Google reCAPTCHA v2:** herkese açık formlarda "Ben robot değilim"; doğrulama sunucuda sabit Google adresine `TrustedApiClient` ile yapılır, eksik/yanlış yanıt 400, servise ulaşılamazsa 503 (fail-closed). Anahtarlar (`Captcha:SiteKey/SecretKey`) yalnızca user-secrets/ortam değişkeni; yoksa CAPTCHA istenmez. Yeni ajans ayarı `forms.captcha` (açık/kapalı). `web.config` CSP'ye yalnızca `google.com/recaptcha` ve `gstatic.com/recaptcha` eklendi.
- **iframe gömme:** `/f/<token>?embed=1` sade görünüm (kart çerçevesiz, altbilgisiz) ve yüksekliği `postMessage` ile üst sayfaya bildirir; form editörü artık iframe + isteğe bağlı yükseklik betiği + düğme kodu verir. `frame-ancestors *` **yalnızca** `/f/*` yolunda (`web.config` `location`); panel ve API `DENY` olarak kaldı.
- **Formda dosya yükleme:** yeni soru türü "Dosya" (PDF, PNG, JPG, DOCX, XLSX; ≤ 5 MB). Tür içerikten (imza baytları) ve uzantıyla doğrulanır; dosyalar sunucu diskinde (`Storage:RootPath`, ajans başına klasör); gönderilmeyen yüklemeler 24 saatte silinir (ajansta en çok 200). Yönetici başvuruda dosyayı indirir; başvuru/form silinince dosya da silinir. Akışlarda dosya sorusu dosya adı olarak görünür.
- **Ajans logosu:** Ayarlar'dan PNG/JPG (≤ 512 KB, SVG yok) yüklenir; herkese açık form sayfasında görünür.
- **Ayar değişiklik geçmişi:** yeni tablo `settings.SettingAudit` (migration `AddSettingAudit`); her ajans ayarı değişikliği ve logo yükleme/kaldırma kim/ne zaman/eski → yeni olarak kaydedilir; Ayarlar › "Değişiklik geçmişi" sekmesi (yalnızca yönetici).
- Test: backend 859/859 (yeni: reCAPTCHA doğrulayıcı ve fake ile uç test, FileSniffer, dosya/logo/geçmiş entegrasyon testleri), web 136/136 (iframe kodu, dosya türü, logo adresi, geçmiş yardımcıları). Canlı: gömülü form, dosya yükleme + gönderme, yönetici listesinde indirme düğmesi, logo (panel + herkese açık sayfa), geçmiş, form silme (geçici test formu/logosu temizlendi).
- Not: yanlışlıkla üzerine yazılan `settings-api.spec.ts`, git'ten geri yüklenip yeni testler eklendi (mevcut testler korunuyor).

### Eklendi – 2026-12-01 (görev yenileyicisi)
- "Görev tamamlandı" tetikleyicisine **görev durumu (güncel)** alanı (`{{taskStatus}}`: Yapılacak / Devam ediyor / İncelemede / Tamamlandı / İptal edildi) eklendi; **öncelik** ve **başlık** da bekleme ya da onaydan sonra yeniden okunur (`TaskAutomationRefresher`). Örnek: "görev tamamlandı, 1 gün bekle, hâlâ Tamamlandı ise teşekkür e-postası gönder". Veritabanı değişmedi.
- **Teklif için yenileyici yapılmadı (bilinçli):** Kabul edilmiş teklif bir daha değişemiyor (yalnızca gönderilmiş/reddedilmiş teklif revize edilebilir), tutarlar da sabit; yani yenilenecek bir değer yok.
- Test: yeni entegrasyon testi (bekleme sırasında görev yeniden açılır, başlığı ve önceliği değişir; e-posta güncel değerleri yazar). Backend 828/828.

### Eklendi – 2026-11-30 (aday yenileyicisi)
- "Yeni aday eklendi" tetikleyicisine **aday durumu (güncel)** alanı (`{{leadStatus}}`: Yeni / İletişime geçildi / Nitelikli / Müşteriye dönüştü / Kaybedildi) eklendi; **tahmini değer** ve **sorumlu** de bekleme ya da onaydan sonra CRM'den yeniden okunur (`LeadAutomationRefresher`). Örnek: "2 gün bekle, aday hâlâ Yeni ise görev aç". Aday silindiyse eski değerler kalır. Veritabanı değişmedi.
- Test: yeni entegrasyon testi (bekle → bir aday arayı/değeri değişir → dal doğru yolu seçer, e-posta güncel değeri yazar). Backend 827/827.

### Eklendi – 2026-11-30 (tuvalde yakınlaştırma ve harita)
- Akış tuvaline yakınlaştırma (%50–%150; − / % / + düğmeleri ve Ctrl + fare tekerleği) ve yan panele "Harita" eklendi: tüm adımlar küçük bir özet olarak görünür, birine tıklayınca adım seçilir ve tuvalde görünür hale getirilir. Yakınlaştırma düzeyi tarayıcıda hatırlanır. Yalnızca arayüz değişikliği; akış tanımı ve veritabanı değişmedi.
- **Serbest konumlu düğümler (ADR-051):** Araç çubuğundaki "✥ Serbest taşı" açıkken her düğümdeki ✥ tutamacı sürüklenerek düğüm otomatik yerinden kaydırılır; "Düzeni sıfırla" hepsini geri alır. Konum akış tanımında adımın isteğe bağlı `offsetX/offsetY` alanlarında (±2000 px) saklanır, kayıt, dışa/içe aktarma ve sürümlerle birlikte gider; **çalışma sırasını etkilemez**, sürüm farkı ekranında değişiklik sayılmaz. (0,0)'a dönen düğüm hiçbir şey saklamaz. Veritabanı şeması değişmedi (tanım zaten JSON).
- Test: yeni birim (konum sınırı), entegrasyon (kaydet/oku, 0'ın saklanmaması, sınır aşımı 400) ve web (taşıma, sıfırlama, adım listeler arası taşınınca konumun korunması) testleri. Backend 826/826, web 132/132.
- Tarayıcıda doğrulandı: %80'de adımı Evet yolundan Hayır yoluna sürükleme çalışıyor; harita tıklaması adımı seçiyor; serbest taşıma kaydedilip sayfa yenilenince yerinde duruyor, sıfırlayınca siliniyor.

### Eklendi – 2026-11-29 (site durumu yenileyicisi)
- **Akış Stüdyosu: "Site durumu (güncel)" alanı:** "Site erişilemiyor" ve "Site yeniden erişilebilir" tetikleyicilerine `{{siteStatus}}` alanı (Erişilebilir / Erişilemiyor) eklendi. Olay anında sabit değerle dolar; bekleme ya da onaydan sonra İzleme modülünden güncel hâliyle yeniden okunur (`SiteAutomationRefresher`). Böylece "site düştü → 10 dakika bekle → hâlâ erişilemiyorsa görev aç" akışı kurulabilir. Site artık izlenmiyorsa eski değer korunur. Veritabanı değişikliği yok. Testler: backend 821/821 (izleme akış testi genişletildi).

### Eklendi – 2026-11-29 (eylem sonucu)
- **Akış Stüdyosu: eylem sonucunu sonraki adımda kullanma:** "Görev oluştur" adımı `{{createdTaskTitle}}` ("Oluşturulan görev"), "E-posta gönder" adımı `{{emailRecipientCount}}` ("E-postanın alıcı sayısı") alanını doldurur; sonraki adımların metinlerinde ve dal koşullarında kullanılabilir. Değer, adım çalışana kadar boştur; aynı türden birden fazla adımda en sonuncusu geçerlidir; bekleme/onaydan sonra da korunur. Yeni alanlar ortak alanlardır (Çalışma tarihi gibi); form alan anahtarlarında ayrılmış sözcük oldu. Veritabanı değişikliği yok. Testler: backend 821/821, web 130/130.

### Düzeltildi – 2026-11-29
- **Müşteriler ve Projeler tabloları boş görünüyordu:** özel alan sütunu için eklenen `columns` hesaplanmış değeri şablonda çağrılmadığından (`columns` yerine `columns()`) Material tablo çizilemiyordu; liste "0 kayıt" gösteriyordu. Canlı denemede yakalandı ve düzeltildi; birim testleri bu hatayı yakalamıyordu.

### Eklendi – 2026-11-29
- **Ayar: "Fatura gecikme tetikleyicisi penceresi"** (`finance.overdueEventWindowDays`, varsayılan 7, 1–30 gün): "Fatura vadesi geçti" tetikleyicisinin ne kadar eski gecikmeleri kapsayacağı ajans başına ayarlanır. Testler değişmedi, ayar sayısı testleri 12/14'e güncellendi.
- **Ayar: "SSL sertifikası uyarısı (Akış Stüdyosu)"** (`monitoring.sslWarningDays`, varsayılan 30, 1–90 gün; Ayarlar › Bildirim ve hatırlatmalar): "SSL sertifikası bitiyor" tetikleyicisinin eşiği artık ajans başına ayarlanır (ADR-048). Aksiyon Merkezi'ndeki SSL bulgularının sabit 30/7 gün eşikleri değişmedi. İzleme modülü `Settings.Contracts`'a bağımlı oldu. Testler: backend 820/820.
- **Yeni tetikleyici "Fatura vadesi geçti" (`invoice.overdue`):** Günlük finans çalışması, vadesi son 7 gün içinde geçmiş ve hâlâ açık tutarı olan satış faturalarını Akış Stüdyosu'na bildirir (fatura alanları + gecikme günü, müşterinin özel alanları dahil). Her fatura için bir kez bildirilir (olay anahtarında tarih yok); 7 günlük pencere, yükseltme veya Worker kesintisi sonrası eski borçların akışları boğmasını önler. Bekleme/onaydan sonra kalan tutar ve ödeme durumu güncel okunur (`invoice.issued` ile aynı okuyucu). Mevcut CRM tahsilat görevi ve e-posta hatırlatmaları değişmedi. Testler: backend 819/819 (yeni birim testi + katalog testi).
- **Yeni tetikleyici "SSL sertifikası bitiyor" (`ssl.expiring`):** Worker sertifikayı okuduğunda geçerli sertifikanın bitmesine 30 gün veya daha az kaldıysa Akış Stüdyosu'na olay gönderilir (alanlar: site adı, adres, kalan gün, bitiş tarihi). Olay anahtarında bitiş tarihi olduğu için her sertifika için bir kez bildirilir; yenilenen sertifika yeniden bildirebilir. Süresi dolmuş sertifika bu olayı üretmez (mevcut "ssl.expired" bulgusu kapsar). Eşik şimdilik sabit 30 gün. Testler: backend 818/818 (4 yeni birim testi + katalog testi güncellendi).
- **Sürüm farkı görüntüleme (Akış Stüdyosu):** Yayınlanmış bir akışın kayıtlı taslağında değişiklik varsa editörde "Yayındaki sürümden farklar" listesi çıkar (tetikleyici, koşullar, eklenen/kaldırılan/değişen adımlar, dal içindekiler dahil). Parametre değerleri gösterilmez, yalnızca hangi alanın değiştiği yazılır. Yalnızca web; API değişmedi. Henüz kaydedilmemiş editör değişiklikleri listeye girmez. Testler: web 130/130; canlı tarayıcıda denenmedi.
- **Akışları dışa/içe aktarma (Akış Stüdyosu):** Akış listesinde "Dışa aktar" akışın taslağını `*.flow.json` olarak indirir (kimlik, çalışma geçmişi ve webhook gizli anahtarları dosyaya girmez); "İçe aktar" dosyayı her zaman yayınlanmamış taslak olarak oluşturur, tanımı sunucu doğrular (başka ajansa ait form vb. reddedilir). Yalnızca web; API değişmedi. Dosya 256 KB ile sınırlı, biçim ve sürüm işaretçisi denetlenir. Testler: web 126/126; canlı tarayıcıda denenmedi.
- **Görev panosunda özel alan gösterimi:** Araç çubuğundaki "Sütun" seçicisiyle seçilen görev özel alanı her kartta gösterilir (mevcut sütun uç noktası kullanılır; yeni API yok). Testler: web 121/121 (yeni test eklenmedi, tür denetimi temiz), canlı tarayıcıda denenmedi.

### Eklendi – 2026-11-28 (özel alan filtresi)
- **Kayıt silinince özel alan değerleri de silinir** (müşteri, proje, görev; `ICustomValueCleaner`). Silme ile temizlik ayrı işlemlerdir; temizlik başarısız olursa artık var olmayan kayda ait değer kalabilir ama hiçbir yerde görünmez.
- **Özel alan sütunu:** Müşteriler ve Projeler tablolarında "Sütun" seçicisiyle bir özel alan ek sütun olarak gösterilir. Yeni uç: `GET /api/v1/custom-fields/values/{entityType}?key=&ids=a,b,c` (en fazla 100 kayıt; yalnızca kendi ajansın kayıtları, değeri olmayanlar yanıtta yok).
- **Görev listesinde de özel alanla filtreleme** (`GET /api/v1/tasks?fieldKey=&fieldValue=`, Görevler sayfasında seçici; kayıtlı görünümler alanı saklar).
- **Proje listesinde de özel alanla filtreleme** (`GET /api/v1/projects?fieldKey=&fieldValue=`, Projeler sayfasında aynı seçici); seçici ortak `app-custom-field-filter` bileşeni oldu, Müşteriler de onu kullanıyor.
- **Müşteri listesinde özel alanla filtreleme:** `GET /api/v1/clients?fieldKey=&fieldValue=`; Müşteriler sayfasında "Özel alan" + değer seçicisi (seçenek/onay kutusu alanlarında liste, diğerlerinde metin). Kayıtlı görünümler alanı da saklar. Modüller arası erişim `ICustomFieldFinder` (Customization.Contracts) ile; değerler JSON olduğundan eşleşme bellekte yapılır (en fazla 1000 eşleşme, 20.000 kayıt taranır). Metin eşleşmesi kültürden bağımsızdır (Türkçe "I/ı" tuzağı).

### Eklendi – 2026-11-28
- **Kayıtlı görünümler Müşteriler ve Adaylar listelerinde** (arama + durum, adaylarda sahip). Kayıtlı JSON uygulanırken doğrulanır (`view-state.ts`); geçersiz değerler yok sayılır.
- **Giden webhook yeniden denemesi:** geçici hatalarda (bağlantı/zaman aşımı, HTTP 408/429/5xx) en fazla `Automation:WebhookMaxAttempts` (varsayılan 3, üst sınır 5) deneme, aralar `Automation:WebhookRetryDelaySeconds` (varsayılan 2 sn) ile katlanarak artar; aynı teslimat kimliği kullanılır. SSRF nedeniyle reddedilen adresler asla yeniden denenmez. 18 yeni birim testi.

### Eklendi – 2026-11-24 (Saat dilimi, ADR-049)
- **Saat dilimi ayarı** (Ayarlar → Görünüm ve bölge): Türkiye (varsayılan), Londra, Berlin, Atina, Dubai, Bakü, New York, Los Angeles ve UTC. Zamanlanmış akışlar, `{{runDate}}` ve bekleme/onay mesajlarındaki saatler, görev bitiş tarihleri, günlük finans otomasyonu (bugün, çalışma saati, takip görevi saati), haftalık rapor, web'de "bugün" ve tarih/saat gösterimi ajansın saat dilimine göre çalışır; yaz saati geçişleri yerel saati korur.
- Dilim değişince zamanlanmış akışların sıradaki çalışması yeni dilimde yeniden planlanır (en geç birkaç dakika içinde). Migration `WorkflowScheduleZone` (`Workflows.ScheduleZoneId`).

### Değişti – 2026-11-24
- Ayarlar sayfasındaki "saat dilimi değiştirilemez" notu kalktı. e-Fatura (yasal olarak Türkiye saati), izleme bildirimleri ("TSİ") ve sunucudaki varsayılan iş günü varsayımları Türkiye'de kaldı.
### Eklendi – 2026-11-24 (Ayarlar, ADR-048)
- **Ayarlar sayfası** (Yönetim → Ayarlar, yönetici): parametreler konulara göre gruplanır; her değerin açıklaması, varsayılanı ve izin verilen aralığı görünür, "Varsayılana dön" ile geri alınır, yalnızca değişenler kaydedilir. "Ajans bilgileri" sekmesinde ajans adı.
  - Bildirim ve hatırlatmalar: günlük finans otomasyonu saati, gecikmiş fatura takip günü, teklif ve abonelik yenileme uyarı günleri.
  - Akış Stüdyosu ve formlar: akış başına saatlik çalışma sınırı, form başına saatlik başvuru sınırı, başvuru saklama süresi.
  - Görünüm: ana renk ve varsayılan tema (üyenin kendi tema seçimi önceliklidir).
  - Finans varsayılanları: vade, önekler, KDV Finans ve Satış ayarlarında kalır; sayfa bağlantı verir.
- **Platform sekmesi** (`Platform:AdminEmails` listesindeki kullanıcılar): her ayar için tüm ajanslara uygulanan varsayılan ve ajansların seçebileceği alt/üst sınır; akış olayı ve çalışma geçmişi saklama süreleri.
- Yeni modül `Settings` (`settings` şeması, migration `InitialSettings`), sözleşmeler `Settings.Contracts`.

### Değişti – 2026-11-24
- Menüde "Ajans Ayarları" yerine "Ayarlar". Günlük finans otomasyonu saati artık ajans başına okunur (varsayılan 08:00 aynı). Tema servisi artık tercihi yalnızca üye kendisi değiştirince kaydeder.
- Değişmeyenler (bilerek): saat dilimi Türkiye saati kalır; JWT, hız sınırı, e-posta sunucusu ve Worker aralıkları appsettings'te kalır.
### Eklendi – 2026-11-23 (Akış Stüdyosu, 4. aşama)
- **Görsel akış tuvali** (ADR-047): "Ne yapılsın?" bölümü varsayılan olarak tuvalde açılır (Başlangıç → adımlar → Bitiş, Evet/Hayır sütunları). Sürükle-bırakla sıralama ve yollar arası taşıma, paletten sürükleyerek ya da "+" ile adım ekleme, adıma tıklayınca yan panelde ayarlar, hatalı düğümlerde "! hata" işareti. "Liste" görünümüne tek tıkla geçilir; seçim hatırlanır.
- **Şablon galerisi:** kategoriler, arama ve her şablonda akış önizlemesi; 2 yeni şablon ("Site düzelince ekibe haber ver", "Acil görev bitince yöneticilere haber ver").

### Değişti – 2026-11-23
- Adım ayarları formu ortak bileşene ayrıldı (`app-step-form`); liste görünümü ve tuval aynı formu kullanır. Şablonlarda `category` alanı.

### Eklendi – 2026-11-22 (Kodsuz özelleştirme, Akış Stüdyosu 3. aşama)
- **Özel Alanlar** (ADR-046, menü: Yönetim → Özel Alanlar, yönetici): müşteri, proje ve görevlere kısa/uzun metin, sayı, tarih, seçim listesi ve onay kutusu alanları. Değerler müşteri kartında, proje ve görev pencerelerinde "Özel alanlar" bölümünden girilir.
- **Formlar** (menü: Yönetim → Formlar, yönetici): kodsuz form oluşturucu (en fazla 20 soru), herkese açık bağlantı `/f/…`, gönderim sonrası mesaj, başvuru listesi, isteğe bağlı CRM adayı, bağlantı yenileme, site için düğme kodu. Spam korumaları: IP ve form başına sınır, bal küpü alanı, boyut sınırı; IP saklanmaz.
- **Kayıtlı görünümler:** Görevler sayfasında filtreleri adla kaydetme, seçme, silme; yöneticiler ekiple paylaşabilir.
- **Akış Stüdyosu:** yeni tetikleyici "Form gönderildi" (form seçilir, cevaplar alan olur); müşteri ve görev özel alanları koşullarda ve `{{…}}` metinlerinde kullanılabilir.
- Yeni modül `Customization` (`custom` şeması, migration `InitialCustomization`), sözleşmeler `Customization.Contracts`, `Work.Contracts.IWorkItemDirectory`, `Crm.Contracts.ICrmLeadWriter`.

### Eklendi – 2026-11-22 (Akış Stüdyosu, 2. aşama)
- **Akış kontrolü adımları** (ADR-045): "Bekle" (1 dakika – 90 gün), "Onay iste" (yöneticilerden biri veya seçili üye, 1–30 gün süre; reddedilir ya da süresi dolarsa akış durur), "Koşullu dal (Evet / Hayır)" (bir soruya göre iki yol; dal içinde dal yok). Akış başına en fazla 30 adım.
- **Onaylarım** sayfası (menü: Aksiyon → Onaylarım, tüm üyeler): kendisine yöneltilen onay isteklerini not ekleyerek onaylama/reddetme; onaycılara e-posta.
- **Webhook gönder** eylemi: olay verisini JSON olarak HTTPS ile dış sisteme gönderir; HMAC-SHA256 imzalı; yerel/özel ağ adresleri engelli.
- **Webhook tetikleyicisi**: dış sistem akışı `POST /api/v1/hooks/automation/{id}` ve `X-Yaka-Token` anahtarıyla başlatır; kullanıcı gelen alanları tanımlar. Düzenleyicide adres, anahtarlar, örnek `curl` komutu ve "Anahtarları yenile".
- **Yeni olay "Fatura kesildi"**: bekleme/onaydan sonra kalan tutar ve ödeme durumu güncel haliyle okunur. Yeni şablonlar: "Ödenmeyen faturayı takip et", "Büyük teklifte yönetici onayı" (toplam 6).
- Çalışma geçmişinde yeni durumlar (Bekliyor, Onay bekliyor, Durduruldu), devam zamanı ve dal yolları ("2 › Evet 1"); test önizlemesi dal sonucunu gösterir.
- Migration `WorkflowPauseApprovalsWebhooks` (Runs: NextStep, ResumeAtUtc, HeartbeatAtUtc; Workflows: şifreli webhook anahtarları; yeni `automation.Approvals` tablosu).

### Değişti – 2026-11-22
- Bir adım hata verdiğinde sonraki adımlar artık geçmişte "Atlandı" diye listelenmez; çalışma mesajı "Sonraki adımlar çalıştırılmadı." ile biter.
- Düzenleyicinin koşul ve adım bölümleri yeniden kullanılabilir bileşenlere ayrıldı (`app-condition-editor`, `app-step-list`).

### Eklendi – 2026-11-22 (Akış Stüdyosu, 1. aşama)
- **Akış Stüdyosu** (ADR-044, menü: Aksiyon → Akış Stüdyosu, yalnızca yönetici): kod yazmadan "tetikleyici → koşullar → eylemler" iş akışı.
  - Tetikleyiciler: site erişilemiyor / yeniden erişilebilir, yeni aday, teklif kabul edildi, görev tamamlandı; günlük/haftalık/aylık zamanlama (Türkiye saati); elle çalıştırma.
  - Koşullar: alan / karşılaştırma / değer, "tümü" veya "herhangi biri"; Türkçe büyük/küçük harf duyarsız.
  - Eylemler: Teams/Telegram bildirimi, ekibe e-posta (yalnızca ajans üyelerine), görev oluşturma (olaydaki siteye bağlanır, atanan kişiye e-posta), CRM takip görevi.
  - Metinlerde `{{alan}}` yer tutucuları ve "Alan ekle" düğmeleri; taslak → değişmez yayın sürümü; yan etkisiz "Test et"; "Şimdi çalıştır"; aç/kapat; çalışma geçmişi (adım adım); 4 hazır şablon.
  - Güvenlik: kod/ifade çalıştırma yok, akış başına saatlik sınır, olay başına tek çalışma, ajans izolasyonu, olay verisi 30 / geçmiş 90 gün saklanır.
- Yeni modül `Automation` (`automation` şeması, migration `InitialAutomation`) ve sözleşmeler `Automation.Contracts` (olay yayıncısı), `Work.Contracts` (görev oluşturma). Worker artık Görev ve Akış modüllerini de yükler.
- Teams/Telegram kanallarına yeni bildirim türü: "Akış Stüdyosu mesajları".

### Değişti – 2026-11-20 (ürün adı)
- **Görünen ürün adı "Yaka Yazılım"** (ADR-043): sekme başlıkları, kenar menü, giriş/kayıt/davet sayfaları, MFA hesap adı (TOTP issuer), e-posta konu öneki ve metinleri, varsayılan gönderen adı, Teams/Slack bildirimleri ve Excel indirme adları (`yaka-yazilim-muhasebe.xlsx`, `yaka-yazilim-rapor-…xlsx`). Namespace, veritabanı, cookie, DataProtection ve site doğrulama belirteci gibi teknik kimlikler "AgencyHub" kaldı. Testler: TOTP URI'sinde Türkçe adın kodlanması (unit), `pageTitle` (web).

### Değişti – 2026-11-20 (logo)
- **Yaka Yazılım logosu** (yakayazilim.com.tr): kenar menü başlığındaki geçici ikon, giriş/kayıt/davet sayfalarının başlığı ve tarayıcı simgeleri (favicon 16/32/48, 192 px, Apple 180 px) amblemle değiştirildi. Görseller repoda (`web/public`), dış kaynaktan yüklenmez. Ürün adı metni "AgencyHub" kaldı (ADR-042).

### Düzeltildi – 2026-11-20 (e-posta hatası otomasyonu düşürüyordu)
- Posta klasörü yazılamadığında (`UnauthorizedAccessException`) günlük finans otomasyonu tümüyle "başarısız" sayılıyor, son çalışma kaydedilmiyordu. E-posta teslim hataları artık ortak `EmailFailure.IsDeliveryFailure` ile sınıflanıyor (SMTP, IO, erişim reddi, yapılandırma); hatırlatma/özet "başarısız" olarak sayılır, abonelik faturalama ve CRM görevleri tamamlanır. Aynı filtre teklif e-postası ve görev bildiriminde de kullanılıyor. Testler: entegrasyon (e-posta kesintisinde çalışma tamamlanır) + birim (hata sınıflaması, yazılamayan klasör).
- Geliştirme: Worker `.local/worker-bin`'den çalışırken göreli posta yolu depo dışına çıkıyordu; başlatırken `Email__PickupDirectory=..\mail` verilir (DEPLOYMENT_GUIDE).

### Düzeltildi / Eklendi – 2026-11-19 (müşteri kartı + demo veri tamamlama)
- **Müşteri kartı "Müşteri bulunamadı" diyordu:** kod hatası değildi; 7014'te CRM/Teklif/Finans modüllerinden önceki derlemeyle çalışan API bu uç noktalara 404 dönüyordu. API ve Worker güncel kodla yeniden başlatıldı (kullanıcı onayıyla).
- **Müşteri kartında Finans bölümü** (yalnızca düzenleyiciler): para birimi bazında bakiye, son 5 fatura (gecikme gün sayısıyla), aktif abonelik sayısı; Cari ekstre ve müşteri seçili "Yeni fatura" bağlantıları.
- `isInvoicePaid` / `invoiceStatusText` ortak yardımcıları (fatura listesi ve müşteri kartı aynı "Ödendi" kuralını kullanır) + test.
- **Demo betiği genişledi:** 5 proje, 4 izlenen site (IANA `example.org/.net` alanları), 10 görev (farklı durum/öncelik, zaman kaydı ve yorumlarla), müşteri aktiviteleri ve kazanılmış fırsat. Satış/finans verisi yüklü ajansta yalnızca eksik bölümleri ekler; yarıda kalan çalıştırma tekrarlanabilir.
- Betik düzeltmesi: PS 5.1'de `Invoke-RestMethod` JSON diziyi tek nesne döndürdüğü için görev sorumlusu dizi olarak gidiyor ve API 400 dönüyordu (`Get-List` ile açılıyor; alan adı `userId`).

### Eklendi – 2026-11-19 (demo veri + menü)
- **`scripts/seed-demo-data.ps1`:** yerel demo ajansa API üzerinden gerçekçi veri yükler (5 müşteri + fatura bilgileri ve ilgili kişiler, 10 ürün/hizmet, 4 aday, 4 fırsat ve aktiviteler, 4 teklif, 4 kasa/banka hesabı, 8 kesilmiş fatura (ödenmiş, kısmi, vadesi geçmiş, yaklaşan, USD) + iade + taslak, tahsilat/avans/iade ödemesi, 5 tedarikçi, 12 gider, virman, 3 abonelik). Tarihler bugüne göre; yalnızca localhost ve `.test` hesabı; ikinci çalıştırmada veri eklemez; e-posta göndermez.

### Değişti – 2026-11-19 (menü)
- **Kenar menü grupları açılıp kapanır:** yalnızca bulunduğunuz sayfanın grubu otomatik açılır; açık gruplar tarayıcıda hatırlanır; kapalı grupta aktif sayfa varsa başlıkta nokta görünür. İlk açılışta yalnızca Portföy açık.
- Fatura listesi alt başlığı e-Fatura durumuna göre güncellendi.

### Eklendi – 2026-11-19 (F4 · Otomasyon)
- **Abonelikler** (migration `AddSubscriptionsAndReminders`; ADR-041): aylık/yıllık tekrarlayan hizmet, tekliften (aylık/yıllık kalemler) veya elle; dönem başına tek fatura (taslak ya da otomatik kesim), şimdi faturala, duraklat/devam/bitir, ay sonu kayması olmadan dönem takvimi, geriye dönük tamamlama (en çok 12 dönem).
- **Günlük otomasyon** (`FinanceAutomation`, Worker `FinanceAutomationScheduler`, TR 08:00 sonrası ajans başına bir kez; yönetici "Şimdi çalıştır"): abonelik faturaları, müşteriye ödeme hatırlatmaları (vadeden 3 gün önce, vade, 7 ve 30 gün gecikme; varsayılan kapalı, müşteri bazında kapatılabilir), sahip/yöneticilere günlük özet, CRM takip görevleri (geciken fatura, süresi dolacak teklif, abonelik yenileme).
- Yeni sözleşmeler: `Crm.Contracts.ICrmFollowUpWriter` (CRM migration `AddActivitySourceKey`), `Identity.Contracts.IActiveAgencyDirectory` (Agency uygular), `IQuoteDirectory.ListExpiringAsync`, teklif satırında `Recurrence`.
- Web: Abonelikler sayfası + düzenleme diyaloğu, Finans özetinde Otomasyon kartı, Finans ayarlarında hatırlatma/özet seçenekleri, teklifte "Abonelik başlat", fatura sayfasında dönem ve gönderilen hatırlatmalar, cari ekstrede müşteri bazında hatırlatma kapatma, menüde "Abonelikler".
- Testler: Unit +15, Integration +5, Web +1.

### Değişti – 2026-11-19 (F4)
- Fatura kesme mantığı `InvoiceIssuer` sınıfına taşındı (API ve Worker ortak; davranış aynı).
- Worker artık `AddCrmModule` ve `AddSalesModule` ile CRM ve Satış veri servislerini yükler (uç nokta yok).

### Eklendi – 2026-11-19 (F5 · e-Fatura / e-Arşiv altyapısı)
- **Finance modülünde e-belge** (migration `AddEDocuments`; ADR-040): ajans başına entegratör ayarları (şifre/API anahtarı Data Protection ile şifreli, yalnızca yazılır), satıcı bilgileri, GİB serileri (`EFT2026000000001`), TEMEL/TİCARİ senaryo, kesilince otomatik gönderim.
- UBL-TR 1.2 üretici (`UblTrWriter`): e-Fatura/e-Arşiv, iade referansı, döviz kuru, VKN/TCKN (kişi adı), KDV dökümü, %0 KDV istisna kodu, satır iskontoları.
- Sağlayıcı arayüzü `IEInvoiceProvider` + **simülatör** (ağsız; kapıda doğrulama, teslim/kabul/ret, hata senaryoları).
- Worker: `EDocumentScheduler` + `EDocumentSender` (alıcı sorgulama → tür, numara, UBL → gönderim → durum sorgulama; artan bekleme, 8 deneme, kalıcı hata, aynı numarayla yeniden gönderim, e-Arşiv iptali).
- API: `/e-invoice/settings`, `/e-documents`, `/invoices/{id}/e-document` (+ `/cancel`, `/xml`).
- Web: Finans özetinde "e-Fatura ayarları", fatura sayfasında e-belge kartı (gönder, durum, XML indir, e-Arşiv iptal), fatura listesinde resmi numara + durum.
- Testler: Unit +12, Integration +5, Web +1.

### Değişti – 2026-11-19 (F5)
- Gönderilmiş e-belgesi olan fatura sistem içinde iptal edilemez (önce e-Arşiv iptali; e-Fatura için GİB / iade faturası). Kuyrukta bekleyen, hiç gönderilmemiş e-belge fatura iptalinde silinir.

### Eklendi – 2026-11-18 (F3 · Fatura, cari, kasa)
- **Finance modülü** (`AgencyHub.Modules.Finance`, şema `finance`, migration `InitialFinance`; ADR-039):
  - Satış faturası: taslak, tekliften fatura (`POST /invoices/from-quote/{quoteId}`, yalnızca kabul edilmiş teklif), kesme anında boşluksuz iç numara (`FTR-YYYY-000001`), iptal (yönetici; numara korunur), iade faturası (`IAD-…`, orijinali aşamaz), müşteri fatura bilgisi (VKN/TCKN, vergi dairesi, adres) ilk kesimde kaydedilir.
  - Tahsilat ve ödemeler: makbuz numarası (`TAH-…`), birden çok faturaya dağıtım, avans, müşteriye iade ödemesi, tedarikçi ödemesi, hesaplar arası virman, iptal.
  - Kasa/banka hesapları (para birimi sabit, açılış bakiyesi, hareket dökümü), tedarikçiler, gider kategorileri (8 varsayılan), giderler (KDV, "şimdi ödendi").
  - Cari bakiyeler ve ekstreler (müşteri, tedarikçi), yaşlandırma (alacak/borç), finans özeti, muhasebeci için Excel (4 sayfa).
  - TCMB kurları: Worker'da saatlik çekme (`ExchangeRateScheduler`, `TrustedApiClient`, DTD yasak); belge tarihinden önceki bülten önerilir.
- **Sales.Contracts** (`IQuoteDirectory`) – tekliften fatura için.
- **Web:** Finans menüsü (yalnızca düzenleyici ve üstü): Finans özeti, Faturalar (düzenleyici + yazdırılabilir fatura), Tahsilat ve ödemeler (+ makbuz sayfası), Giderler, Cari hesaplar + ekstre, Kasa ve banka, Tedarikçiler; teklif sayfasında "Faturaya dönüştür".
- Testler: Unit +20, Integration +8, Architecture +4, Web +4.

### Değişti – 2026-11-18 (F3)
- `XlsxWriter` Insights modülünden `AgencyHub.Infrastructure.Export`'a taşındı (davranış aynı; tarih hücreleri `yyyy-MM-dd`).
- `TrustedApis:AllowedHosts` varsayılanına `www.tcmb.gov.tr` eklendi.
- Müşteri silme, fatura veya tahsilat varsa da 409 döner.
- Kenar menü: alt sayfası olan öğeler için tam eşleşme (`exact`), rol bazlı `editorOnly` öğeler.

### Eklendi – 2026-11-18 (F2 · Katalog + Teklif)
- **Sales modülü** (`AgencyHub.Modules.Sales`, şema `sales`; ADR-038):
  - **Katalog:** ürün/hizmet, kod (ajans içinde tekil), birim, KDV hariç fiyat, para birimi, KDV (%0/1/10/20), aylık/yıllık faturalama, aktif/pasif.
  - **Teklifler:** otomatik numara (`TKL-2026-0001`, ön ek ayarlanabilir), katalogdan veya serbest satırlar, satır ve genel iskonto, satır bazında KDV ve KDV dökümü, aylık/yıllık tekrarlayan toplamlar, geçerlilik tarihi ve varsayılan koşullar.
  - **Akış:** taslak → gönder (e-postayla veya yalnızca işaretle) → kabul/ret (içeriden); gönderilmiş teklif için revizyon (`-R1`); revizyon taslağı silinince önceki sürüm geri gelir.
  - **CRM bağlantısı:** yeni `Crm.Contracts` (`IOpportunityDirectory`); teklif gönderilince fırsat "Teklif" aşamasına geçer ve tutarı güncellenir, kabulde "Kazanıldı"; kararlar satış geçmişine yazılır.
  - Teklifi olan müşteri silinemez.
- **Panel:** "Satış" menü grubu – CRM ve Satış Hunisi, Teklifler (liste, KPI, ayarlar), teklif düzenleyici (canlı toplamlar), yazdırılabilir teklif belgesi (Yazdır / PDF), Ürün ve Hizmetler. Müşteri kartında teklifler bölümü; huni kartında "Teklif hazırla".
- Yazdırmada menüler gizleniyor (raporlar dahil tüm sayfalar).
- Testler: 8 yeni birim, 6 yeni entegrasyon, 4 yeni mimari, 3 yeni web testi.

### Eklendi – 2026-11-18 (F1 · CRM)
- **CRM modülü** (`AgencyHub.Modules.Crm`, şema `crm`: Leads, Opportunities, Activities, Contacts; ADR-037):
  - **Adaylar:** kaynak, durum (Yeni/İletişime geçildi/Nitelikli), sorumlu, tahmini değer; kaybetme (neden zorunlu) ve yeniden açma; tek adımda müşteriye dönüştürme (yeni veya mevcut müşteri, birincil ilgili kişi, isteğe bağlı fırsat, aktivite geçmişinin taşınması).
  - **Satış hunisi:** 4 açık aşama + Kazanıldı/Kaybedildi, aşamaya göre olasılık (elle değiştirilebilir), ağırlıklı tahmin, bu ay kazanılan/kaybedilen ve kazanma oranı; tutarlar para birimi bazında; aşama değişiklikleri geçmişe yazılır.
  - **Aktiviteler:** arama, toplantı, e-posta, not, hatırlatma; planlı/geciken/bugün/yaklaşan/tüm geçmiş görünümleri, tamamlama, "bana ait".
  - **İlgili kişiler:** müşteri başına tek birincil kişi; kişi silinince aktiviteler korunur.
  - **Müşteri 360° kartı:** kişiler, fırsatlar, planlı aktiviteler, geçmiş, projeler → siteler → açık/kritik aksiyon sayıları.
  - API: `/api/v1/crm/*` (ayrıntı API_DOCUMENTATION).
- **Client sözleşmeleri:** `IClientDirectory.GetSummariesAsync`, `IClientProvisioning`, `IClientReferenceCheck` (müşteri silme öncesi modül kontrolleri). **Project sözleşmesi:** `IProjectDirectory.ListForClientAsync`.
- **Panel:** "CRM ve Satış" menüsü – Satış hunisi (sürükle-bırak), Adaylar, Aktiviteler; Müşteriler listesinden "Müşteri kartı" (`/clients/:id`).
- Testler: 11 yeni birim, 8 yeni entegrasyon, 4 yeni mimari (modül keşfi), 4 yeni web testi.

### Değişti – 2026-11-18
- CRM kaydı (fırsat, kişi, aktivite) olan müşteri silinemez (409); panel mesajı arşivlemeyi öneriyor.

### Eklendi – 2026-11-13 (Sprint 3 · V3 · V4 · V5 · V6)
- **Kullanıcılar ve yetkiler:** e-posta daveti (7 gün, tek kullanımlık, belirteç yalnızca hash olarak saklanır ve bağlantının `#` kısmında taşınır), davet kabulü (yeni hesap veya mevcut hesabın parolasıyla), rol değiştirme, pasifleştirme/etkinleştirme. Kurallar: kişi kendini değiştiremez, yönetici sahipleri yönetemez/atayamaz, son aktif sahip korunur. Rol değişikliği ve pasifleştirme kişinin o ajanstaki oturumlarını kapatır.
- **İki adımlı doğrulama (TOTP, RFC 6238):** kurulum, 10 tek kullanımlık kurtarma kodu, girişte ikinci adım (`/api/v1/auth/login/mfa`), kod tekrar oynatma koruması, hatalı kodlar kilitleme sayacına sayılır. Hesabım sayfası: profil, parola değiştirme (tüm oturumları kapatır), MFA yönetimi.
- **Görevler (V6):** yeni `Work` modülü – pano, tür/öncelik/durum, atama (atanan kişiye e-posta), son tarih, değişiklik geçmişi, yorum, süre kaydı, maliyet, proje bazında bakım/maliyet özeti; Aksiyon Merkezi'nde "Göreve dönüştür".
- **Güvenlik Merkezi (V3):** yeni `Security` modülü – site sahipliği doğrulaması (DNS TXT veya `/.well-known/agencyhub-verification.txt`, haftalık yeniden kontrol), yalnızca doğrulanmış sitelerde zararsız aktif tarama (açık .git/.env/yedek dosyaları, .htpasswd, .DS_Store, phpinfo, server-status, hata günlükleri, dizin listeleme, WordPress kullanıcı listesi ve XML-RPC), sunucu/PHP sürüm ifşası ve PHP destek sonu, WordPress güncelliği, ana sayfa değişiklik izleme ve onaylanmamış yeni script kaynağı uyarısı, risk skoru.
- **Alan adı ve e-posta sağlığı:** yeni `Domains` modülü – RDAP ile bitiş tarihi, nameserver değişiklik takibi, SPF/DMARC/MX kontrolleri (günlük).
- **Bildirim kanalları:** yeni `Integrations` modülü – Microsoft Teams (Workflows/Adaptive Card) ve Telegram; kesinti, düzelme ve haftalık rapor olayları; test mesajı.
- **Raporlar ve AI Danışmanı (V5):** yeni `Insights` modülü – yönetici raporu (JSON, Excel, yazdır/PDF), e-posta ve kanallara gönderim, haftalık otomatik gönderim; Claude (Opus 5.5) ile önceliklendirilmiş iyileştirme planı (ajans onayı ve sunucu anahtarı gerekir), aksi halde şeffaf kural tabanlı plan; geçmiş analizler.
- **Trafik (V4):** yeni `Traffic` modülü – Google OAuth (salt okuma) ile GA4 ve Search Console, Microsoft Clarity Data Export; günlük toplama; Trafik sayfası.
- **Kanarya kontrolü:** Worker'ın kendi ağı koptuğunda ağ düzeyi hatalar kesinti sayılmaz.
- **Altyapı:** kendi DNS sorgulayıcımız (TXT/MX/NS, UDP + TCP), `SafeHttpClient.GetProbeAsync`, `WebhookClient` (izinli host son ekleri, yalnızca HTTPS:443), `TrustedApiClient` POST desteği, `IAiTextGenerator` (Anthropic SDK 13.8.0), `WebClient:BaseUrl`, API ve Worker'da ortak Data Protection anahtar halkası.
- **CI:** `.github/workflows/ci.yml` (henüz çalıştırılmadı). Test veritabanı SQL kimlik doğrulamasını da destekliyor.

### Düzeltildi – 2026-11-13
- E-posta HTML gövdesi `text/plain` olarak etiketleniyordu; artık düz metin + HTML alternatifleri doğru gönderiliyor.
- Kurtarma koduyla MFA kapatma/kod yenileme eşzamanlılık hatası (500) veriyordu.
- Aktif üye listesi sorgusu SQL'e çevrilemiyordu.
- Mimari testi `DomainsModule` sınıfını yanlışlıkla Domain katmanı sanıyordu (ad alanı eşleşmesi kesinleştirildi).
### Eklendi – 2026-11-13 (V2 · SEO, İçerik, Performans)
- **Altyapı:** `SafeHttpClient.GetDocumentAsync` (HTML/XML/metin gövdesini en fazla 2 MB okur; SSRF korumaları aynı) ve `TrustedApiClient` (yalnızca HTTPS ve `TrustedApis:AllowedHosts`; ağ hataları istisna olarak sızmaz). `X-Robots-Tag` başlığı da yakalanıyor.
- **SEO modülü** (`AgencyHub.Modules.Seo`, şema `seo`: Sites, Crawls, Pages, Issues):
  - Aynı host ile sınırlı BFS tarayıcı (50 sayfa, derinlik 3, 300 ms aralık), robots.txt ve XML sitemap (DTD yasak) desteği.
  - AngleSharp ile sayfa analizi: title, meta description, H1–H6 hiyerarşisi, canonical, noindex (meta + başlık), lang, viewport, Open Graph, schema.org, görsel alt metni, iç bağlantılar.
  - 19 SEO + 2 içerik kuralı; şeffaf skor formülü (ADR-026); bulgular Aksiyon Merkezi'ne `seo` ve `content` kaynağıyla.
  - Worker'da haftalık tarama zamanlayıcısı; yeni site hemen taranır; yarıda kalan taramalar açılışta "başarısız" olarak işaretlenir.
  - API: `GET /api/v1/seo/overview`, `/sites`, `/sites/{id}/issues?category=`, `/sites/{id}/pages`; `POST /sites/{id}/crawl-now` (editör).
- **Performans modülü** (`AgencyHub.Modules.Performance`, şema `performance`: Sites, Runs):
  - Google PageSpeed Insights v5, mobil + masaüstü; Lighthouse skoru, LCP/CLS/TBT/FCP/Speed Index/TTFB, CrUX gerçek kullanıcı LCP/INP/CLS, ilk 8 iyileştirme fırsatı (Türkçe başlıklar).
  - 8 bulgu kuralı (mobil öncelikli; gerçek kullanıcı verisi varsa laboratuvar verisine üstün gelir) → Aksiyon Merkezi `performance` kaynağı.
  - Günlük zamanlayıcı, siteler arası 20 sn ara, kota hatasında (429) 60 dk geri çekilme; son hata panelde gösterilir.
  - Opsiyonel API anahtarı `Performance:PageSpeedApiKey` (başlıkta gönderilir, URL'de yer almaz).
  - API: `GET /api/v1/performance/overview`, `/sites`, `/sites/{id}/history?days=`; `POST /sites/{id}/run-now` (editör).
- **Panel:** SEO Analizleri, İçerik Analizi (ortak bileşen) ve Performans sayfaları; skor geçmişi grafiği (ECharts); Genel Bakış'ta genel sağlık skoru, Core Web Vitals ve Teknik SEO kartları canlı; kurulum adımlarına "İlk SEO taraması" ve "İlk performans testi".
- Testler: 43 yeni birim, 11 yeni entegrasyon, 8 yeni mimari (modül keşfi), 2 yeni web testi.

### Düzeltildi – 2026-11-13 (V2)
- Sayfa metni sayılırken bitişik blok elemanların kelimeleri birleşiyordu; metin düğümleri artık boşlukla birleştiriliyor.

### Eklendi – 2026-11-13 (Sprint 2 · V1 çekirdeği)
- **SSRF katman 2** (`AgencyHub.Infrastructure.Outbound`):
  - `PublicInternetAddressPolicy`: iç ağ, loopback, link-local/metadata, CGNAT, belgeleme ve IPv6 içinde gömülü IPv4 (mapped, NAT64, 6to4) aralıklarını engeller.
  - `OutboundConnector`: DNS'i bağlantı anında çözer ve yalnızca politikadan geçen IP'ye bağlanır; DNS rebinding işe yaramaz.
  - `SafeHttpClient`: elle doğrulanan yönlendirme (en fazla 5), port izin listesi; proxy, cookie ve otomatik açma kapalı; yalnızca başlık okuma, zaman aşımı, hata türü sınıflandırması.
  - `TlsCertificateProbe`: sertifika bitişi, sağlayıcı, TLS sürümü ve geçerlilik.
- **Monitoring modülü** (`monitoring` şeması: `MonitoredSites`, `CheckResults`, `Incidents`):
  - HTTP kontrolü; 2 ardışık hata = kesinti; kesinti sırasında 60 sn'de bir tekrar kontrol.
  - Kural tabanlı **olası neden + çözüm önerisi**: DNS, reddedilen bağlantı, zaman aşımı, TLS, yönlendirme döngüsü, 401/403 (WAF), 404, 500, 502/504, 503 (uygulama havuzu)…
  - 6 saatte bir SSL/TLS kontrolü, güvenlik başlıkları analizi, 30 gün saklama.
  - API: `GET /api/v1/monitoring/overview|sites|sites/{id}/checks|incidents`, `POST …/sites/{id}/check-now`.
- **Worker:** `MonitoringScheduler` (`BackgroundService`):
  - Aktif web sitelerini dakikada bir senkronize eder.
  - Vadesi gelen kontrolleri sınırlı paralellikle (10) ve her biri kendi tenant scope'unda çalıştırır.
  - Saatlik saklama temizliği yapar.
- **E-posta bildirimi:** kesinti ve düzelme e-postaları ajansın Sahip/Yöneticilerine. Geliştirmede `.local/mail` klasörüne `.eml` olarak yazılır.
- **Aksiyon Merkezi modülü** (`actions` şeması: `ActionItems`):
  - `IFindingSink` ile bulgular aksiyona dönüşür; tekrar tespit edilen güncellenir, düzelen otomatik çözülür, geri gelen yeni aksiyon açar.
  - API: `GET /api/v1/actions`, `GET /api/v1/actions/summary`, `PUT /api/v1/actions/{id}/status`.
- Kural setleri:
  - Uptime: erişilemiyor (kritik), yavaş yanıt (> 3 sn).
  - SSL: süresi dolmuş, ≤7 gün kaldı (kritik), ≤30 gün kaldı (yüksek), geçersiz, eski TLS, HTTPS yok.
  - Güvenlik başlıkları: HSTS, CSP, nosniff, clickjacking, Referrer-Policy, sürüm ifşası.
- **Panel:**
  - Uptime ve Bildirimler sayfası: özet, site listesi, detay, Apache ECharts yanıt süresi grafiği (24 sa / 7 gün / 30 gün), kesinti geçmişi, "Şimdi kontrol et".
  - Aksiyon Merkezi sayfası: önem derecesi filtresi, kanıt, öneri, tahmini süre, durum.
  - Genel bakış: izlenen siteler, uptime, SSL ve açık aksiyon kartları ile site durumları canlı veriden.
- Identity: `AddIdentityModule` (çekirdek) ve `AddIdentityAuthentication` (API) olarak ayrıldı; `IAgencyMemberDirectory`.
- Website: `IWebsiteMonitoringTargets` (platform seviyesi; yalnızca zamanlayıcı kullanır).
- Mimari test: modüller `System.Net.Http`/`System.Net.Sockets` kullanamaz; dış istekler yalnızca SafeHttpClient ile yapılır.
- 96 yeni backend testi, 7 yeni web testi.

### Düzeltildi – 2026-11-13
- Aksiyonlar önem derecesine göre yanlış sıralanıyordu (metin kolonu alfabetik sıralanıyordu).
- Grafik çizgisi `light-dark()` tema renklerini çözemiyordu.

### Eklendi – 2026-11-12 (Panel tasarımı)
- Yeni panel görünümü (ürün vizyonundaki tasarım):
  - Koyu lacivert tema varsayılan; üst bardan açık temaya geçilebilir ve tercih hatırlanır.
  - Gruplu ve ikonlu yan menü: Portföy, Analiz, Aksiyon, Yönetim (17 öğe).
  - Genel Bakış:
    - Gösterge şeridi: genel sağlık, izlenen siteler, uptime, güvenlik, açık aksiyonlar.
    - Site sağlık listesi ve kurulum ilerlemesi (gerçek veriden).
    - Modül önizleme kartları: Uptime, Güvenlik/SSL, Core Web Vitals, Teknik SEO.
  - Planlanan 12 modül için "Yakında" sayfaları: sürüm, kapsam ve notlar.
- Paylaşılan bileşenler: gömülü SVG ikon seti, 0–100 skor göstergesi (veri yoksa "Analiz bekleniyor").
- `PROJECT_ROADMAP.md`: ürün vizyonu V1–V6, Akıllı Aksiyon Merkezi ve ek özellikler.

### Düzeltildi – 2026-11-12
- Birden fazla sekme veya aynı IP'yi paylaşan kullanıcılar, token yenileme isteği 429 aldığında oturumdan çıkarılıyordu:
  - Refresh/logout için ayrı rate limit (30/dk/IP).
  - Arayüz artık yalnızca 401'de oturumu sonlandırıyor (ADR-021).
- Yan menü uzun olduğunda alttaki öğeler kullanıcı kartının altında kalıyordu; menü artık kaydırılabilir.

### Eklendi – 2026-11-11 (S1-08 Web arayüzü)
- `web/`: Angular 22.2 (standalone, signals, zoneless) + Angular Material 22.2; arayüz Türkçe, tarihler `tr` yerel ayarında.
- Sayfalar:
  - Giriş ve ajans kaydı (kayıttan sonra otomatik giriş).
  - Genel bakış (müşteri, proje ve site sayıları).
  - Müşteriler, Projeler ve Web siteleri: sunucu tarafı sayfalama, arama, filtre, ekleme/düzenleme dialog'ları, onaylı silme.
  - Ajans ayarları.
- Oturum:
  - Access token yalnızca bellekte; refresh HttpOnly cookie ile sessizce yapılıyor ve açılışta geri yükleniyor.
  - Token süresi dolmadan proaktif yenileme yapılıyor.
  - Eşzamanlı refresh'ler tek isteğe indiriliyor; 401 alınınca bir kez refresh edilip istek tekrarlanıyor.
- Rol bazlı arayüz: Viewer salt okur; Member ekler ve düzenler; Owner/Admin siler ve ajans ayarlarını görür. Asıl kontrol API'de.
- Güvenlik:
  - Token yalnızca aynı origin'deki `/api` isteklerine eklenir.
  - `returnUrl` açık yönlendirmeye karşı korunur.
  - Production build'de inline script yok (CSP `script-src 'self'`).
  - Harici font veya CDN kullanılmıyor.
  - IIS için `web.config`: SPA yönlendirme ve güvenlik başlıkları.
- Geliştirme proxy'si: `/api` → `https://localhost:7014`, tek origin olduğu için CORS gerekmiyor.
- 30 birim testi (Vitest): oturum servisi, interceptor, hata eşleme, açık yönlendirme koruması.
- Yerel demo hesabı için `.local/` klasörü (git dışı).

### Eklendi – 2026-11-11 (S1-06 / S1-07 Agency, Client, Project, Website)
- Yeni modüller: `Agency`, `Client` (+Contracts), `Project` (+Contracts), `Website` (+Contracts); şemalar `agency`, `client`, `project`, `website`; her biri için `Initial*` migration'ı.
- Agency:
  - `POST /api/v1/agencies/register`: ajans ve ilk Owner kullanıcı; anonim, rate limit'li, `AgencyRegistration:Enabled` ile açılıp kapanır, varsayılan kapalı.
  - `GET` / `PUT /api/v1/agency`.
- Client, Project ve Website için CRUD: `GET` liste (sayfalama, arama, filtre), `GET /{id}`, `POST`, `PUT /{id}`, `DELETE /{id}`. Alt kayıtları olan üst kayıt silinemez (409).
- Rol matrisi: Viewer okur; Member oluşturur ve günceller; Owner/Admin ayrıca siler. Yeni `AgencyEditor` policy'si.
- `WebsiteUrlPolicy`, SSRF'e karşı ilk katman:
  - Yalnızca http/https ve standart portlar; URL'de kimlik bilgisi olamaz.
  - IP literal, `localhost`, iç ağ alan adları, tek etiketli host ve query içeren URL'ler reddedilir.
  - URL normalleştirme (küçük harf, IDN → punycode, sondaki `/` kaldırılır); ajans içinde URL tekil.
- Modüller arası sözleşmeler: `IClientDirectory`, `IProjectDirectory`, `IWebsiteDirectory` (tenant kapsamlı).
- Ortak altyapı: `AddModuleDbContext<T>`, `ModuleDesignTimeDbContextFactory<T>`, `ToPagedResultAsync`.
- `scripts/update-database.ps1`: geliştirme veritabanına tüm modül migration'larını uygular.
- Testler: 89 yeni test (cross-tenant izolasyonu, rol matrisi, URL politikası, kayıt telafisi, girdi doğrulama); mimari testler tüm modüllere genellendi.

### Değişti – 2026-11-11
- Bozuk JSON ve hatalı query parametreleri 500 yerine 400 ProblemDetails döner (`BadHttpRequestException` eşlemesi).
- JSON'da enum'lar string olarak taşınır (`"Active"`).
- Identity modülü ortak `AddModuleDbContext` kaydını kullanıyor.

### Eklendi – 2026-11-11 (S1-05 Identity)
- `AgencyHub.Modules.Identity` ve `AgencyHub.Modules.Identity.Contracts` projeleri.
- `identity` şeması ve tabloları: `Users`, `AgencyMemberships`, `RefreshTokens` (migration `InitialIdentity`).
- Endpoint'ler: `POST /api/v1/auth/login`, `POST /api/v1/auth/refresh`, `POST /api/v1/auth/logout`, `GET /api/v1/auth/me`.
- Kimlik doğrulama:
  - JWT access token (HS256, 15 dk).
  - Refresh token: HttpOnly + Secure + SameSite=Strict cookie, tek kullanımlık, rotasyonlu, yalnızca SHA-256 hash'i saklanıyor. Yeniden kullanımda token ailesinin tamamı iptal ediliyor.
- Brute-force koruması:
  - 5 hatalı denemede 15 dk hesap kilidi.
  - Tüm başarısız girişlerde aynı 401 yanıtı.
  - Bilinmeyen kullanıcılar için de parola hash maliyeti ödeniyor (zamanlama ile kullanıcı tespitine karşı).
- `IIdentityProvisioning` sözleşmesi (diğer modüller için kullanıcı ve üyelik oluşturma); parola politikası en az 12 karakter.
- Yetkilendirme:
  - Fallback policy: tüm endpoint'ler ajansa bağlı, kimliği doğrulanmış kullanıcı gerektirir.
  - `AgencyMember` ve `AgencyAdmin` policy'leri.
- JWT ayarları açılışta doğrulanıyor: anahtar ≥32 byte, `DEV-ONLY-` anahtarlar yalnızca Development'ta, ömür sınırları.
- `AuthenticationFailedException` → 401 eşlemesi.
- Rate limit değerleri konfigürasyona taşındı (`RateLimiting:*`).
- `/health/ready` artık Identity veritabanını kontrol ediyor.
- Test altyapısı: test koşusu başına izole SQL Server veritabanı (`AgencyHub_Test_<guid>`); 41 yeni test.
- `dotnet-ef` yerel araç olarak eklendi (`dotnet-tools.json`).

### Değişti – 2026-11-11
- Anonim istemciler bilinmeyen route'larda 404 yerine 401 alıyor (fallback policy; route'lar keşfedilemez).
- Serilog request logging en dış katmana alındı: 401/404 gibi işlenmiş hatalar artık "500 + exception" olarak loglanmıyor.
- Serilog `preserveStaticLogger: true`: her host kendi logger'ını kullanıyor.
- CORS `AllowCredentials` (refresh cookie için); origin'ler açıkça listelenmeli.
- `AgencyId` için otomatik index, `AgencyId` ile başlayan bir index zaten varsa eklenmiyor.
- Test projeleri xUnit v3 + Microsoft.Testing.Platform üzerinde.

### Eklendi – 2026-11-11
- Solution iskeleti (`AgencyHub.slnx`): SharedKernel, Infrastructure, Api, Worker ve üç test projesi.
- Merkezi build ayarları (`Directory.Build.props`: nullable, `TreatWarningsAsErrors`, `latest-recommended` analyzer'lar) ve merkezi paket yönetimi (`Directory.Packages.props`).
- Tenant altyapısı:
  - `ITenantOwned`, `ITenantContext` / `ITenantContextSetter`, scope başına tek tenant kuralı.
  - `TenantAwareDbContext`: tüm `ITenantOwned` entity'lere otomatik, isimli (`"Tenant"`) global query filter ve `AgencyId` index'i.
  - `TenantSaveChangesInterceptor`: AgencyId atama, başka tenant'a yazma, tenant değiştirme ve tenant bağlamı olmadan yazma girişimlerinin engellenmesi.
  - `AuditableEntityInterceptor`: Created/Updated alanları ve Created alanlarının üzerine yazılmasının engellenmesi.
- API host:
  - RFC 9457 ProblemDetails ile merkezi hata yönetimi (`GlobalExceptionHandler`). 500 yanıtlarında mesaj ve stack trace sızmıyor.
  - Tenant'ın yalnızca doğrulanmış token claim'inden çözülmesi (`TenantResolutionMiddleware`).
  - Güvenlik header'ları; `Server` header'ı kaldırıldı.
  - Rate limiting (IP başına global 300/dk; `authentication` policy 5/dk).
  - `/health/live` ve `/health/ready`, Serilog, OpenTelemetry tracing (OTLP opsiyonel), CORS, HSTS.
  - OpenAPI yalnızca Development ortamında açık.
- Worker host: Windows Service desteği ve Serilog.
- Testler: 54 test (unit, integration, architecture). xUnit v3 + Microsoft.Testing.Platform.
- Dokümantasyon: 10 proje dokümanı.
