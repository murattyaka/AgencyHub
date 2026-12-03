# PROJECT_STATUS

> Son güncelleme: 2026-11-19 · Aşama: **Sprint 3 + V3–V6 tamam · Müşteri tarafı F1 (CRM) + F2 (Teklif) + F3 (Fatura, cari, kasa) + F4 (Otomasyon) tamam · F5 (e-Fatura/e-Arşiv) altyapısı simülatörle tamam, gerçek entegratör bekleniyor** · Proje adı: `AgencyHub` (geçici, ADR-008)

Bu dosyada yalnızca **doğrulanmış** durum yer alır. "Tamamlandı" ifadesi; kodun yazıldığı, build'in başarılı olduğu ve ilgili testlerin geçtiği anlamına gelir. Dış servis anahtarı gerektiren kısımlar ayrıca işaretlenmiştir.

## Özet

| Gösterge | Durum |
|---|---|
| Build | ✅ 0 uyarı, 0 hata (`TreatWarningsAsErrors`) |
| Testler | ✅ Backend **789 / 789** (Unit 479, Integration 221 gerçek SQL Server + yerel HTTP sunucuları, Architecture 89) — 2026-11-24 · Web **115 / 115** (Vitest) — 2026-11-24 (Saat dilimi / ADR-049'dan sonra) |
| Canlı doğrulama (Saat dilimi) | ✅ 2026-11-24: migration `WorkflowScheduleZone` uygulandı, API ve Worker yeniden başlatıldı. "Haftalık ekip hatırlatması" şablonu yayınlandı: sıradaki çalışma 30.11.2026 09:00 = **06:00 UTC** (Türkiye). Ayarlar'dan saat dilimi "ABD Doğu (New York)" yapılıp kaydedildi → Worker'ın periyodik turu akışı yeniden planladı: **14:00 UTC** (Pazartesi 09:00 EST), liste ve düzenleyicide "30.11.2026 09:00" ve "(New York saati)" göründü → dilim "Varsayılana dön" ile Türkiye'ye çevrilince tekrar **06:00 UTC**. Bulunup düzeltilen: yeniden planlama yalnızca o ajansın motor turu çalışınca yapılıyordu, bekleyen işi olmayan ajansın turu hiç başlamıyordu → zamanlayıcı, zamanlanmış akışı olan ajanslara 5 dakikada bir tur veriyor. **Canlıda denenmeyenler:** başka bir dilimde Finans günlük otomasyonu ve haftalık rapor (birim testlerle doğrulandı), yaz saati geçişi (birim testli). Zamanlanmış demo akış (Haftalık ekip hatırlatması) açık ve her Pazartesi 09:00 TSİ e-posta gönderecek; istemezseniz Akış Stüdyosu'ndan kapatın. |
| Canlı doğrulama (Ayarlar) | ✅ 2026-11-24: migration `InitialSettings` yerel veritabanına uygulandı (22 modülün tamamı güncel), API ve Worker yeniden başlatıldı; `appsettings.Development.json` demo hesabı platform yöneticisi yaptı. Panelden Ayarlar: 4 bölüm, her ayarda varsayılan ve aralık ipucu → "Günlük otomasyon saati" 30 girilince kayıtta "0 ile 23 arasında olmalı" → saat 9 ve ana renk #0F766E kaydedildi, "özel" etiketleri çıktı, **renk anında tüm panele uygulandı** (`--mat-sys-primary` = #0F766E, okunur metin rengi beyaz) → "Platform" sekmesi (yalnızca platform yöneticisine) 11 ayarı listeledi → "Form başvurularını saklama süresi" için varsayılan 200, üst sınır 300 kaydedildi → Parametreler sekmesinde ajans değeri 200 ve "30–300 arası" olarak göründü → platform değeri silince 365 ve 30–730''a döndü. Bulunup düzeltilen: sekmeler arası geçişte ajans değerleri yeniden yüklenmiyordu. **Canlıda denenmeyenler:** ayarlanmış finans otomasyonu saati ve saklama süreleriyle Worker'ın davranışı, varsayılan tema ayarı, kaydedilen ayarların çıkış–giriş sonrası kalıcılığı (testle doğrulandı). Demo ajansın ana rengi ve "günlük saat 9" şu an kayıtlı (geri almak için "Varsayılana dön"). |
| Canlı doğrulama (4. aşama) | ✅ 2026-11-23: API ve Worker yeni kodla yeniden başlatıldı. Akış Stüdyosu'nda galeri: 4 kategori, arama, her kartta "tetikleyici → adımlar" önizlemesi, 8 şablon. "Ödenmeyen faturayı takip et" tuvalde açıldı (Başlangıç → Bekle → Koşullu dal [Evet: e-posta, CRM | Hayır] → Bitiş). Sürükle-bırak 6 senaryoda doğrulandı (fare olaylarıyla): yol→diğer yol, ana akış→yol, palet→yol, palet→ana akış, yol→ana akış, "+" ve palet tıklaması; dal → yol bırakması reddedildi ve uyarı gösterildi. Kaydetmede boş "Onay" başlığı ve webhook adresi ilgili düğümlerde "! hata" olarak, ayrıntı yan panelde göründü. **Canlıda bulunup düzeltilenler:** (1) tuval şablonları sürükleme grubunun dışında tanımlandığı için listeler bağlanmıyordu; (2) iç içe listelerde CDK dıştaki ana akışı seçiyordu → bağlantılar iç yollar önce; (3) dal düğümü kendi yollarındaki adımlarla birlikte sürükleniyordu → dal düğümü sürüklenmez, ↑/↓ ile taşınır; (4) yollar arası taşımada ana akış araya giriyordu → dal satırında ana akış adım kabul etmez, imleç konumu CDK'dan önce okunur. Gerçek elle (dokunmatik/fare) sürükleme kullanıcı tarafından ayrıca denenmeli; testler sentetik fare olaylarıyla yapıldı. |
| Canlı doğrulama (3. aşama) | ✅ 2026-11-22: migration `InitialCustomization` yerel veritabanına uygulandı, API ve Worker yeni kodla yeniden başlatıldı. Panelden: Özel Alanlar → müşteriler için "Sektör" seçim listesi (akış anahtarı `{{cfClientSektor}}` gösterildi) → müşteri kartında "Özel alanlar" → Turizm → kaydedildi · Formlar → varsayılan sorularla yeni form → kaydedildi, `/f/…` bağlantısı oluştu → bağlantı açıldı, boş gönderimde 4 Türkçe hata → doldurulup gönderildi ("Teşekkürler, başvurunuz alındı.") → veritabanında başvuru, 64 karakterlik IP özeti ve CRM'de "Canlı Form Ziyaretçisi" adayı (kaynak Web sitesi) · Görevler → "Bana atananlar" → "Benim işlerim" görünümü kaydedildi. **Canlıda denenmeyenler:** form tetikleyicili akış ve özel alan koşullu akış (entegrasyon testiyle doğrulandı), oturumsuz bir tarayıcıdan form (sayfa oturumdan bağımsız; testte anonim istemciyle doğrulandı). |
| Canlı doğrulama (Akış Stüdyosu 2. aşama) | ✅ 2026-11-22: migration `WorkflowPauseApprovalsWebhooks` yerel veritabanına uygulandı, API ve Worker yeni kodla yeniden başlatıldı. Panelden "Ödenmeyen faturayı takip et" şablonu açıldı, tetikleyici "Elle" yapılınca uyumsuz koşullar ve CRM adımı otomatik temizlendi, kayıtta dal/alan hataları adımların altında Türkçe göründü. Düzeltilmiş akış (1 dakika bekle → dal → Evet: e-posta → onay iste → görev) test edildi (önizleme dal sonucunu ve yolları gösterdi), yayınlandı, "Şimdi çalıştır" → **gerçek Worker**: "Bekliyor" → 1 dk sonra dal Evet yolu, e-posta ve "[Yaka Yazılım] Onay bekleniyor" e-postası, çalışma "Onay bekliyor" → "Onaylarım" sayfasından notla onay → akış devam etti, "Başarılı", görev "Akış 2. aşama canlı deneme: … onayladı" açıldı. Bulunan: geliştirme sunucusu rota dosyası sayfa dosyasından önce derlenince takılmıştı (yeniden derlemeyle düzeldi, kod hatası değil). **Canlıda denenmeyenler:** gelen webhook'un dış bir sistemden çağrılması ve giden webhook'un gerçek bir alıcıya gönderimi (ikisi de entegrasyon testleriyle doğrulandı; giden gönderim yalnızca SSRF reddi ve imza düzeyinde). |
| Canlı doğrulama (Akış Stüdyosu) | ✅ 2026-11-22: `automation` şeması yerel veritabanına uygulandı, API ve Worker yeni kodla yeniden başlatıldı. Demo ajansta panelden: "Yeni adaya takip görevi" şablonu → "Kaynak = Web sitesi" koşulu → Test et (önizleme doğru, hiçbir şey oluşturulmadı) → Yayınla (sürüm 1) → CRM'den yeni aday → **gerçek Worker** akışı çalıştırdı (geçmişte "Başarılı") → Görevler sayfasında "Selin Akış Deneme ile iletişime geç". Entegrasyonlar sayfasında "Akış Stüdyosu mesajları" seçeneği görüldü. Bulunup düzeltilen: test sonucunda seçimli değerler İngilizce görünüyordu, şablon kartları altı çizili bağlantı gibiydi. Teams/Telegram eylemi canlıda denenmedi (kanal anahtarı yok); e-posta, CRM, zamanlama ve elle çalıştırma entegrasyon testleriyle doğrulandı. |
| Canlı doğrulama (müşteri kartı) | ✅ 2026-11-19: Kullanıcının API'si (7014) ve Worker'ı güncel kodla yeniden başlatıldı; müşteri kartı, CRM, görevler, projeler, uptime, aksiyonlar ve finans sayfaları demo veriyle dolu görüldü. Yeni 4 demo site SEO listesine Worker'ın periyodik eşitlemesinden sonra düşer (tasarım gereği). |
| Web build | ✅ Uyarısız. Yeni sayfalar tembel yüklenir. |
| Artık test veritabanı | ✅ 0 (`AgencyHub_Test_*`) |
| Demo veri + menü (2026-11-19) | ✅ `scripts/seed-demo-data.ps1` demo ajansa yüklendi (toplam: 9 müşteri, 11 ürün, 5 teklif, 15 fatura, 20 tahsilat/ödeme, 13 gider, 5 tedarikçi, 5 hesap, 5 abonelik, 5 aday, 5 fırsat). Finans özeti: açık alacak ₺185.400, 3 vadesi geçmiş fatura. İlk çalıştırmada betik bir PowerShell takma adı çakışması (`Cat` = `Get-Content`) yüzünden giderlerde durdu; düzeltildi, kalan bölüm tamamlandı, devam çalıştırmasının ürettiği 5 kullanılmayan kopya tedarikçi silindi; tekrar çalıştırma koruması doğrulandı. Açılır-kapanır kenar menü tarayıcıda denendi (gruplar, aktif nokta, otomatik açılma). |
| Canlı doğrulama (F4) | ✅ Demo ajansta panelden: TKL-2026-0001 "Abonelik başlat" → aylık bakım aboneliği (ilk dönem 01.12.2026, ₺3.000/dönem; kasım bakımı FTR-2026-000001'de olduğu için çift faturalama yok) → elle yıllık hosting aboneliği (canlı toplam ₺7.200) → "Şimdi faturala" → taslak fatura, açıklamada dönem 19.11.2026 – 18.11.2027, sonraki fatura 19.11.2027 → Finans özeti "Şimdi çalıştır" → özet Türkçe, ekip özeti yerel .eml'e yazıldı. Bulunup düzeltilen: gecikmiş fatura yokken özetin konusu "0 vadesi geçmiş fatura" diyordu → bekleyen taslakları anlatıyor. **Worker zamanlayıcısı canlıda çalıştırılmadı** (kullanıcının eski Worker'ı çalışıyor); Worker'ın yeni modüllerle DI doğrulaması, erişilemeyen bir veritabanıyla kısa başlatılarak kontrol edildi. Müşteri hatırlatmaları demo ajansta kapalı (varsayılan). |
| Canlı doğrulama (F5) | 🟡 Demo ajansta panelden: e-Fatura ayarları (simülatör, satıcı bilgileri, test anahtarı) → "gönderime hazır"; ağ yanıtında sır yok (`hasSecret: true`) → FTR-2026-000001 "e-Belge olarak gönder" → **Gönderim sırasında** (ETTN üretildi). **Worker adımı canlıda çalıştırılmadı:** kullanıcının çalışan Worker'ı (PID 2592) eski kod; ikinci bir Worker izleme/tarama işlerini ikileyeceği için başlatılmadı. Hazırlama, numara, gönderim, durum, yeniden deneme ve iptal entegrasyon testlerinde gerçek SQL Server'a karşı çalıştı. Demo faturanın e-belgesi kuyrukta; yeni Worker başlatılınca simülatörle gönderilecek. Eksik ayar listesi İngilizce görünüyordu → Türkçeleştirildi. |
| Canlı doğrulama (F3) | ✅ Demo ajansta panelden: banka hesabı (açılış ₺5.000) → kabul edilmiş TKL-2026-0001 "Faturaya dönüştür" → taslak (vade +15 gün, VKN/vergi dairesi girildi) → kes (**FTR-2026-000001**, ₺67.800, KDV dökümü, teklif bağlantısı) → ₺30.000 kısmi tahsilat (**TAH-2026-000001**, açık ₺37.800) → "şimdi ödendi" gider ₺1.200 → özet: açık alacak ₺37.800, banka ₺33.800, yaşlandırma doğru → cari ekstre (₺67.800 / ₺30.000 / ₺37.800) → makbuz sayfası. Bulunup düzeltilen: kenar menüde /finance alt sayfalarında "Finans Özeti" de aktif görünüyordu. Denenmeyenler: yazdırma penceresi, Excel'in tarayıcıdan indirilmesi (API testli), gerçek TCMB çağrısı (Worker çalıştırılmadı; ayrıştırıcı testli). |
| Canlı doğrulama (F2) | ✅ Demo ajansta panelden: katalog ürünü (aylık bakım) → yeni teklif (birincil kişi otomatik, fırsat bağlandı, katalogdan satır, canlı toplam ₺67.800) → kaydet (TKL-2026-0001) → e-postayla gönder (.eml: mesaj, aylık satır, toplam doğru) → fırsat "Teklif" → kabul → fırsat "Kazanıldı" (₺56.500 KDV hariç), müşteri kartında teklif ve satış geçmişi. Tarayıcı yazdırma penceresi denenmedi. |
| Canlı doğrulama (F1) | ✅ Demo ajansta panelden: aday ekleme → müşteriye dönüştürme → müşteri kartı (kişi + ₺85.000 fırsat) → gecikmiş arama planlama (yerel saat doğru) → huni sürükle-bırak (%10 → %25) → aktivite tamamlama. Kullanıcının çalışan API'si (eski kod) durdurulmadı; doğrulama yeni build ile ayrı portta (7015/4201) yapıldı. |
| Canlı doğrulama | ✅ Davet → e-posta → kabul → üye listesi · Aksiyon → görev → atama e-postası → pano · Güvenlik Merkezi: gerçek DNS sorgusu + doğrulama dosyası kontrolü · Alan adı: gerçek RDAP (example.com bitiş 13.08.2027), Cloudflare NS, SPF/DMARC · Rapor (3 site, 46 aksiyon) · Kural tabanlı Danışman · Trafik sayfası |
| Canlı doğrulanamayanlar | ⚠️ Claude ile analiz (Anthropic API anahtarı), Google GA4/Search Console (OAuth istemcisi), Clarity (proje anahtarı), Teams/Telegram gönderimi (webhook/bot), PageSpeed (anahtar), MFA'nın tarayıcıda tıklanarak denenmesi (entegrasyon testleriyle doğrulandı), CI iş akışı (henüz çalıştırılmadı) |
| Git | 🟡 Yerel `main` dalında 2 commit var: `fb7464a` (Sprint 1) ve `248bd97` (web, tüm iş modülleri, Akış Stüdyosu, özelleştirme, Ayarlar, saat dilimi; 506 dosya). **Push edilmedi** (uzak depo `origin` = github.com/murattyaka/AgencyHub; GitHub'da hâlâ yalnızca Sprint 1 var). CI iş akışı henüz çalıştırılmadı. |

## Bu turun iş durumu

| ID | İş | Durum | Doğrulama |
|---|---|---|---|
| ST-01 | **Ayarlar (ADR-048):** yeni `Settings` modülü — 11 parametre (finans otomasyonu saati ve uyarı günleri, akış/form sınırları ve saklama süreleri, ana renk, varsayılan tema; platform saklama süreleri), ajans ayarları sayfası, platform yöneticisi sekmesi (varsayılan + alt/üst sınır), `Platform:AdminEmails`; tüketiciler bağlandı (Finans, Akış motoru, formlar, tema) | ✅ | 16 birim + 3 entegrasyon testi, 4 web testi; canlıda doğrulama + sınır + platform yansıması |
| AS-04 | **Akış Stüdyosu 4. aşama (ADR-047):** sürükle-bırak görsel akış tuvali (Liste/Tuval geçişi, palet, "+" ekleme, yan panel, kural kontrolü, hatalı düğüm işareti), ortak `StepForm`, kategorili ve önizlemeli şablon galerisi, 2 yeni şablon | ✅ | 1 birim testi (şablonlar) + güncellenen entegrasyon testi, 9 web testi (flow-ops, galeri, özet); canlıda 6 sürükle-bırak senaryosu |
| AS-03 | **Kodsuz özelleştirme / 3. aşama (ADR-046):** yeni `Customization` modülü — müşteri/proje/görev özel alanları (yönetim sayfası + kayıtlarda panel), herkese açık form oluşturucu (`/f/…`, CRM adayı, spam korumaları, başvuru listesi, bağlantı yenileme), kayıtlı görünümler (Görevler), Akış Stüdyosu'nda "Form gönderildi" tetikleyicisi ve özel alan koşulları | ✅ | 31 birim + 4 entegrasyon testi (+ güncellenen 2), 5 web testi; canlıda alan → değer → form → başvuru → CRM adayı → görünüm |
| AS-02 | **Akış Stüdyosu 2. aşama (ADR-045):** bekleme (güncel veriyle devam), onay adımı + "Onaylarım" sayfası (tüm üyeler), Evet/Hayır dalı, anahtarlı gelen webhook tetikleyicisi (tanımlı alanlar), HMAC imzalı ve SSRF korumalı giden webhook, "Fatura kesildi" olayı + fatura yenileyicisi, 2 yeni şablon; düzenleyici bileşenlere ayrıldı | ✅ | 36 birim + 5 entegrasyon testi (+ güncellenen 2), 4 yeni web testi; canlıda bekle → dal → onay → görev |
| AS-01 | **Akış Stüdyosu 1. aşama (ADR-044):** kodsuz iş akışları — tetikleyici (5 modül olayı, günlük/haftalık/aylık zamanlama, elle), koşullar (alan/işleç/değer, tümü/herhangi biri), 4 eylem (Teams/Telegram, ekibe e-posta, görev, CRM takibi), `{{alan}}` yer tutucuları, taslak → değişmez sürüm, kuru çalıştırma, çalışma geçmişi, 4 hazır şablon, saatlik sınır, saklama süreleri; web'de liste + düzenleyici | ✅ | 25 birim + 8 entegrasyon testi, 8 web testi; canlıda aday → görev akışı |
| S3-01 | **Kullanıcılar:** e-posta daveti (7 gün, tek kullanımlık, belirteç URL fragment'ında), rol değiştirme, pasifleştirme/etkinleştirme, son sahibin korunması, admin'in sahip yönetememesi, rol/pasifleştirmede o ajanstaki oturumların kapatılması | ✅ | 7 entegrasyon testi + MembershipPolicy birim testleri; canlı davet akışı |
| S3-02 | **MFA (TOTP, RFC 6238):** kurulum, doğrulama, 10 kurtarma kodu (hash), girişte ikinci adım, tekrar oynatma koruması, kilitleme sayacı, kapatmada parola + kod, parola değişince tüm oturumların kapanması | ✅ | RFC test vektörleri + 5 entegrasyon testi. QR kod yok (npm paketi kurulamadı, manuel anahtar + otpauth bağlantısı) |
| S3-03 | **Teams / Telegram bildirimleri:** kanal yönetimi (şifreli, salt yazılır), test mesajı, kesinti/düzelme ve haftalık rapor olayları | ✅ kod · ⚠️ canlı gönderim yok | SSRF/izinli host testleri, yük biçimi testleri, API testleri |
| S3-04 | **Alan adı ve e-posta sağlığı:** RDAP bitiş tarihi, nameserver değişikliği, SPF/DMARC/MX | ✅ | Birim + akış testi; canlı RDAP/DNS |
| S3-05 | **Kanarya kontrolü (P-12):** ağ düzeyi hatalar, Worker kanaryaya ulaşamıyorsa sayılmıyor | ✅ | Entegrasyon testi (kanarya kapalı/açık) |
| S3-06 | **CI:** GitHub Actions (backend + SQL Server servis konteyneri, web) | 🟡 yazıldı | **Çalıştırılmadı** (repo push edilmedi) |
| V3-01 | **Güvenlik Merkezi:** site sahipliği doğrulaması (DNS TXT / dosya, haftalık yeniden kontrol), zararsız aktif tarama (~20 GET, imza tabanlı), CMS/PHP sürüm kontrolü, değişiklik izleme (yeni script kaynağı → onay), risk skoru | ✅ | 45 birim + 2 akış testi (zafiyetli yerel site, soft-404); canlı doğrulama denemesi |
| V4-01 | **Trafik:** Google OAuth (salt okuma), GA4 + Search Console + Clarity toplama, günlük zamanlayıcı, panel | ✅ altyapı · ⚠️ canlı veri yok | Sahte Google ile uçtan uca OAuth/toplama testi, ayrıştırıcı testleri |
| V5-01 | **Raporlar:** yönetici raporu (JSON, Excel, yazdır/PDF), e-posta + kanal, haftalık otomatik gönderim (ajans onayıyla) | ✅ | Birim + API testleri; canlı rapor |
| V5-02 | **AI Danışmanı (Claude):** ajans onayı + anahtar varsa Claude Opus 5.5 (yapılandırılmış JSON), yoksa şeffaf kural tabanlı plan; geçmiş, 10 dk bekleme | ✅ kod · ⚠️ Claude canlı denenmedi | Sahte AI ile API testleri (onaysız çağrı yok, hata → kural tabanlı) |
| V6-01 | **Görevler:** pano, atama, son tarih, öncelik, değişiklik geçmişi, yorum, süre kaydı, maliyet, proje bazında özet, aksiyondan göreve dönüştürme | ✅ | 4 birim + 6 entegrasyon testi; canlı akış |
| F1-01 | **CRM – adaylar:** CRUD, kaynak/durum/sorumlu/değer, kaybetme (neden) + yeniden açma, müşteriye dönüştürme (yeni/mevcut müşteri, birincil kişi, fırsat, geçmiş taşıma) | ✅ | CrmApiTests, CrmDomainTests; canlı |
| F1-02 | **CRM – satış hunisi:** aşamalar, olasılık, ağırlıklı tahmin, kazanma oranı, para birimi bazında toplamlar, aşama geçmişi, sürükle-bırak pano | ✅ | CrmApiTests, CrmDomainTests; canlı sürükle-bırak |
| F1-03 | **CRM – aktiviteler:** arama/toplantı/e-posta/not/hatırlatma, görünümler (planlı, geciken, bugün, yaklaşan, geçmiş), tamamlama | ✅ | CrmApiTests, crm-api.spec; canlı |
| F1-04 | **CRM – ilgili kişiler + müşteri 360° kartı** (CRM + proje/site/aksiyon özeti); CRM geçmişi olan müşteri silinemez | ✅ | CrmApiTests; canlı |
| F2-01 | **Katalog:** ürün/hizmet, KDV hariç fiyat, KDV, birim, aylık/yıllık, aktif/pasif, kullanılmış ürün silinemez | ✅ | SalesApiTests; canlı |
| F2-02 | **Teklif:** otomatik numara, satır/genel iskonto, KDV dökümü, tekrarlayan toplamlar, ayarlar (ön ek, geçerlilik, koşullar), canlı toplam | ✅ | QuoteTests, SalesApiTests, sales-api.spec; canlı |
| F2-03 | **Teklif akışı:** e-postayla gönderim, kabul/ret, revizyonlar, fırsata yansıma, müşteri kartında teklifler | ✅ | SalesApiTests; canlı |
| F2-04 | **Yazdırma / PDF** (tarayıcıdan) | 🟡 | Belge görünümü + yazdırma CSS'i; yazdırma penceresi denenmedi |
| F3-01 | **Fatura:** taslak, tekliften fatura, boşluksuz iç seri (FTR/IAD), kesme, iptal (yönetici), iade faturası, müşteri fatura bilgisi, yazdırılabilir belge | ✅ | FinanceApiTests, FinanceDomainTests; canlı |
| F3-02 | **Tahsilat/ödeme:** makbuz numarası (TAH), çoklu faturaya dağıtım + otomatik dağıtım, avans, müşteriye iade, tedarikçi ödemesi, virman, iptal | ✅ | FinanceApiTests, finance-api.spec; canlı |
| F3-03 | **Cari ve kasa:** müşteri bakiyeleri + ekstre, tedarikçi ekstresi, kasa/banka bakiyeleri ve hareketleri | ✅ | FinanceApiTests; canlı |
| F3-04 | **Gider:** kategoriler (varsayılanlar), tedarikçi, KDV, şimdi öde, kısmi ödeme | ✅ | FinanceApiTests, FinanceDomainTests; canlı |
| F3-05 | **Yaşlandırma, özet, Excel aktarımı** | ✅ | FinanceApiTests, FinanceDomainTests; canlı (Excel indirme hariç) |
| F4-01 | **Abonelikler:** elle / tekliften, aylık-yıllık, taslak veya otomatik kesim, şimdi faturala, duraklat/devam/bitir, geriye dönük tamamlama | ✅ | AutomationTests, AutomationApiTests; canlı |
| F4-02 | **Müşteri ödeme hatırlatmaları** (4 kademe, tekil, müşteri bazında kapatma) | ✅ · ⚠️ gerçek SMTP yok | AutomationApiTests |
| F4-03 | **Ekip özeti + CRM takip görevleri** (geciken fatura, süresi dolacak teklif, abonelik yenileme) | ✅ | AutomationApiTests; canlı (özet) |
| F4-04 | **Günlük zamanlayıcı** (Worker, 08:00 TR, ajans başına bir kez) + yönetici "şimdi çalıştır" | ✅ · ⚠️ Worker canlıda çalıştırılmadı | API tetiklemesi canlı; DI doğrulaması |
| F5-01 | **e-Belge ayarları:** ajans başına entegratör hesabı (şifreli, yalnızca yazılır), satıcı bilgileri, seriler, senaryo, otomatik gönderim | ✅ | EDocumentApiTests, EInvoicingTests; canlı |
| F5-02 | **UBL-TR 1.2 üretimi** (e-Fatura/e-Arşiv, iade, döviz, TCKN kişi, %0 KDV istisnası, satır iskontoları) | ✅ · ⚠️ GİB şematronu yok | EInvoicingTests |
| F5-03 | **Worker kuyruğu:** tür seçimi, GİB numarası, gönderim, durum sorgulama, artan bekleme, kalıcı hata + yeniden gönderim, e-Arşiv iptali, fatura iptal engeli | ✅ · ⚠️ canlı Worker çalıştırılmadı | EDocumentApiTests (gerçek SQL Server) |
| F5-04 | **Gerçek entegratör** | ⏳ | Entegratör seçimi + test hesabı (P-16) |
| F3-06 | **TCMB kuru:** Worker saatlik çekme, önceki bülten önerisi, elle değiştirme | ✅ kod · ⚠️ gerçek TCMB çağrısı denenmedi | Ayrıştırıcı (XXE dahil) birim testleri, kur seçimi entegrasyon testi |

## Modül durumu

| Modül | Durum | Not |
|---|---|---|
| BuildingBlocks | ✅ | + DNS sorgulayıcı (TXT/MX/NS), `GetProbeAsync`, `WebhookClient`, `TrustedApiClient` POST, Claude istemcisi (`IAiTextGenerator`), `WebClientOptions` |
| API Host | ✅ | 20 modül |
| Automation – Akış Stüdyosu (1. aşama) | ✅ | API (taslak, yayın, test, elle çalıştırma, geçmiş) + Worker motoru (`AddAutomationEngine`); olayları Monitoring/Crm/Sales/Work `Automation.Contracts.IAutomationEventPublisher` ile bildirir; eylemler Integrations/Identity/Work/Crm sözleşmeleri üzerinden |
| Finance (F3, F5) | ✅ | API + Worker'da kur ve e-belge motorları (`AddFinanceEngine`); Client/Sales/Identity sözleşmeleri; `ExchangeRates` kiracısız platform tablosu |
| Sales (F2) | ✅ | Yalnızca API; Client/Crm/Identity sözleşmelerini kullanır; `Sales.Contracts.IQuoteDirectory` sağlar |
| Crm (F1) | ✅ | Yalnızca API; Client/Project/Website/Actions sözleşmelerini kullanır |
| Worker Host | ✅ | + Güvenlik, Alan adı, Trafik, Haftalık rapor zamanlayıcıları, kanarya; API ile aynı Data Protection anahtar halkası |
| Web (Angular) | ✅ | + Kullanıcılar, Hesabım, Davet, Görevler, Güvenlik Merkezi, Entegrasyonlar, Raporlar, AI Danışmanı, Trafik. "Yakında" sayfası kalmadı. |
| Identity | ✅ | + davet, rol yönetimi, MFA, profil, parola |
| Monitoring | ✅ | + kanarya, Teams/Telegram |
| Security (V3) | ✅ | |
| Domains | ✅ | |
| Integrations | ✅ | |
| Insights (V5) | ✅ | |
| Traffic (V4) | ✅ altyapı | |
| Work (V6) | ✅ | + `Work.Contracts.IWorkItemWriter` (akışlar görev açar); Worker'da da kayıtlı; "görev tamamlandı" olayını yayınlar |
| SEO, Performance, Actions, Agency, Client, Project, Website | ✅ | Önceki sürümler |

## Test durumu

| Proje | Bu turda eklenen kapsam | Sonuç |
|---|---|---|
| UnitTests | TOTP (RFC 6238), üyelik politikası, e-posta MIME, görev geçmişi, güvenlik kuralları (imzalar, soft-404, PHP EOL, CMS), değişiklik izleme, DNS mesajı, webhook izin listesi, Teams/Telegram yükleri, alan adı/e-posta kuralları, RDAP, rapor/Excel, AI yanıt ayrıştırma, haftalık zamanlama, GA4/SC/Clarity ayrıştırıcıları | 283 / 283 |
| Api.IntegrationTests | Üyeler ve MFA (13), Görevler (6), Güvenlik akışı (2), Kanallar (3), Alan adı akışı (1), Raporlar/Danışman (5), Trafik/OAuth (3), Kanarya (1), anonim uç nokta listesi | 168 / 168 |
| ArchitectureTests | 16 modül; Domain katmanı kontrolü tam ad alanı eşleşmesine çevrildi | 65 / 65 |
| **Akış Stüdyosu (2026-11-22)** | Unit +25 (WorkflowLogicTests: tüm şablonların geçerliliği, bilinmeyen/gizli yer tutucular, alan türüne göre koşullar, CRM eyleminin müşteri gerektirmesi, seçili üye kuralı, zamanlama doğrulaması, eylem sınırları ve bilinmeyen ayarlar; Türkçe büyük/küçük harf duyarsız karşılaştırma, sayı karşılaştırmaları, tümü/herhangi biri; şablonda etiket, sayı biçimi, tek geçişli doldurma ve uzunluk sınırı; olay verisinin kolon sınırı; günlük/haftalık/aylık sonraki çalışma; tetikleyici özetleri) · Integration +7 (AutomationApiTests: yetki + Türkçe doğrulama hataları, aday → atanmış görev + koşul + tekrar çalıştırmada tekillik + taslak/yayın ayrımı, teklif kabulü → e-posta + CRM takibi, elle + zamanlanmış çalışma + saatlik sınır, başarısız adımda kalanların atlanması + yan etkisiz test + ayrılan üyeyle yeniden yayının reddi, acil görev tamamlanınca bildirim, ajanslar arası izolasyon) + MonitoringFlowTests'e site çökmesi olayının kuyruğa yazılması · Architecture +4 (Automation modülü) · Web +8 | 382 / 208 / 81 / 89 |
| **F4 (2026-11-19)** | Unit +15 (AutomationTests: dönem takvimi + ay sonu, bitiş/yıllık, duraklatma, kilitli alanlar, hatırlatma kademeleri (9), e-posta kodlama, fatura–abonelik bağı) · Integration +5 (AutomationApiTests: taslak dönem faturası + tekillik, geriye dönük otomatik kesim + idempotentlik, tekliften abonelik, hatırlatma/özet/CRM görevleri + kapatma, duraklat/devam/bitir) · Web +1 | 349 / 200 / 77 / 78 |
| **F5 (2026-11-19)** | Unit +12 (EInvoicingTests: UBL başlık/taraf/toplam, iskonto dağılımı, iade + e-Arşiv + döviz + TCKN + %0 KDV, metin kaçışı, simülatör doğrulaması, bekleme/hata, numara sabitliği, entegratör numarası, ayarlar, ad bölme) · Integration +5 (EDocumentApiTests: sır güvenliği ve yetki, e-Fatura teslim + iptal engeli, e-Arşiv + iptal, geçici/kalıcı hata + yeniden gönderim, ön koşullar + tenant izolasyonu) · Web +1 | 334 / 195 / 77 / 77 |
| **F3 (2026-11-18)** | Unit +20 (FinanceDomainTests: hesaplama, kesme/iptal, tahsilat/iade sınırları, vade, kur, ödeme türleri, gider, numara biçimi, yaşlandırma, ekstre, TCMB ayrıştırıcı + XXE) · Integration +8 (FinanceApiTests: fatura yaşam döngüsü, iade, tekliften fatura, gider/hesap/virman/yaşlandırma/Excel, döviz + TCMB bülteni, tenant izolasyonu, eşzamanlı boşluksuz numara, geçersiz girişler) · Architecture +4 (Finance + Sales.Contracts) · Web +4 | 322 / 190 / 77 / 76 |
| **F2 (2026-11-18)** | Unit +8 (QuoteTests: hesaplama, yuvarlama, durumlar, revizyon, süre, e-posta kodlama, doğrulayıcılar) · Integration +6 (SalesApiTests: yaşam döngüsü + fırsat, revizyonlar, ayarlar, eşzamanlı numara, tenant izolasyonu, kurallar) · Architecture +4 (Sales + Crm.Contracts) · Web +3 | 302 / 182 / 73 / 72 |
| **F1 (2026-11-18)** | Unit +11 (CRM domain, doğrulayıcılar, para birimi toplamları) · Integration +8 (CrmApiTests: dönüştürme, huni, aktiviteler, kişiler, roller, kaybetme/yeniden açma, tenant izolasyonu, müşteri 360°) · Architecture +4 (Crm modülü) · Web +4 (para/tarih yardımcıları) | 294 / 176 / 69 / 69 |
| Web | MFA girişi, anonim uç noktalar, görev geçmişi metinleri, metrik biçimi, Google yönlendirme koruması | 65 / 65 |

## Teknik borçlar
1–19. Önceki liste (coverage, OTel metrikleri, log maskeleme, refresh token ömrü/temizliği, JWT rotasyonu, kilitleme DoS, optimistic concurrency, modüller arası silme, kayıt telafisi, Suspended ajans, CAPTCHA, LIKE araması, İngilizce doğrulama mesajları, 100 kayıt seçim listesi, Playwright, oturum geri yükleme zaman aşımı, ESLint) — değişmedi.
20. **Tek Worker varsayımı** – dağıtık kilit yok (artık 9 zamanlayıcı).
21. ~~Tek konumdan izleme~~ → **Kısmen çözüldü:** kanarya kontrolü var; ikinci izleme konumu yok.
22. **Kontrol sonuçlarının hacmi:** uptime özet tabloları ve partition **yapılmadı**.
23. Bildirim tercihleri (kişi/site bazlı) yok; kanallar ajans bazlı.
25–33. Önceki liste (worker-bin, test DB, ECharts boyutu, PSI kotası, tarama kapsamı, benzer içerik, dış bağlantılar, Crawl-delay, sayfa verisi saklama).
34. **MFA QR kodu yok:** `qrcode` npm paketinin kurulumu izin sistemi tarafından engellendi; manuel anahtar + `otpauth://` bağlantısı var.
35. **Platform yöneticisi MFA sıfırlama yok:** kullanıcı birden çok ajansa üye olabildiğinden ajans yöneticisi MFA sıfırlayamaz; kurtarma kodları tek yol.
36. Rol değişikliğinden sonra mevcut access token en fazla 15 dk eski rolü taşır (refresh iptal edilir).
37. **Kayıtlı alan adı (eTLD+1)** Public Suffix List olmadan küçük bir listeyle bulunuyor.
38. Güvenlik zamanlayıcısı her turda tüm güvenlik profillerini okuyor (10.000 sitede SQL filtresine taşınmalı); risk skoru en çok 500 açık aksiyonla hesaplanıyor.
39. WordPress eklenti/tema açıkları (WPScan lisansı, P-10) ve DKIM (seçici bilinmiyor) kontrol edilmiyor.
40. **Rapor yüklemesi ~8 sn:** metrik sağlayıcıları sırayla ve ağır sorgularla çalışıyor; önbellek/özet tablo gerekli.
41. PDF, tarayıcı yazdırma ile üretiliyor (sunucu tarafı PDF yok – Türkçe karakterli font gömme gerekiyor).
42. Clarity Data Export API günde 10 istek sınırlı; ısı haritaları API'de yok (Clarity'ye bağlantı veriliyor).
43. Alan adı kontrolü her site için ayrı (aynı alan adına sahip siteler tekrar sorgulanıyor).
44. `CriticalFinding` kanal olayı tanımlı ama henüz tetiklenmiyor.
45. **Aday dönüştürme tek transaction değil** (ADR-013/037): müşteri oluşturulduktan sonra CRM kaydı başarısız olursa boş bir müşteri kalır (telafi adımı yok).
46. Huni her aşamada en çok 50 kart gösterir (toplamlar tam); müşteri 360° kartı açık aksiyonları en çok 500 kayıttan sayar.
47. Seçim listeleri (müşteri, sorumlu) ilk 100 kaydı yükler (teknik borç 14 ile aynı).
49. **Teklif e-postası:** gönderim sınırı ve Reply-To yok; e-posta istek içinde eşzamanlı gönderiliyor (SMTP yavaşsa istek uzar).
50. Teklif numarası ayrıldıktan sonra kayıt başarısız olursa numarada boşluk kalır (teklifte kabul edildi). Faturada çözüldü: numara belgeyle aynı save içinde alınıyor (ADR-039).
51. Teklif düzenleyicide katalog ve müşteri listeleri ilk 100 kaydı yükler.
52. **Kur farkı hesaplanmıyor:** dövizli faturanın tahsilatı farklı kurla yapılınca TL farkı kaydedilmiyor (kur farkı faturası yok).
53. Stopaj/KDV tevkifatı, çok satırlı gider ve faturanın e-postayla gönderimi yok; resmi e-Fatura/e-Arşiv F5'te.
54. Finansal işlemler için ayrı denetim günlüğü yok (CreatedBy/UpdatedBy + iptal nedeni var).
55. Cari bakiye, yaşlandırma ve Excel sorguları bellekte gruplanıyor (binlerce faturada SQL tarafına/özet tablosuna taşınmalı); tahsilat formu açık belgelerin ilk 100'ünü yükler.
56. Tahsilat formundaki dağıtım tablosunun ham `input`'ları koyu temada açık renkli görünüyor (görsel).
57. Faturası olmayan müşteri silinirse `finance.ClientBillings` kaydı kalır.
58. **e-Belge numara boşluğu riski:** GİB numarası Worker'ın ilk hazırlığında ayrılır; hiç kabul edilmeden `Failed` bırakılan belge seride boşluk bırakır (yeniden gönderim aynı numarayı kullanır). Numarayı kendisi veren entegratörde sorun yok.
59. UBL, GİB şematron/XSD ile doğrulanmıyor; %0 KDV istisna kodu sabit 351 (gerçek istisnalar için satır bazında seçim gerekli).
60. Simülatör belgeleri bellekte tutar (Worker yeniden başlarsa durum sorgusu "teslim edildi" döner).
61. Worker e-belge hatası mesajları İngilizce (entegratörden geldiği gibi gösterilir).
62. Kullanıcı Worker'ı yalnızca tek örnek varsayıyor (teknik borç 20); iki Worker aynı e-belgeyi aynı anda işlerse rowversion biri bırakır, ama entegratöre çift istek gidebilir (ETTN idempotentliğine güveniliyor).
63. **Abonelik:** kıst hesap yok (bitiş tarihini içeren son dönem tam fiyatla faturalanır); iptal edilen dönem faturası otomatik yeniden oluşmaz (elle fatura gerekir); fiyat artışı için abonelik elle düzenlenir.
64. Otomasyon e-postaları eşzamanlı gönderiliyor, kuyruk ve ajans başına sınır yok; SMTP hatasında o günün hatırlatması ertesi güne kalır.
65. Hatırlatma kademeleri ve saat (08:00) sabit; ajans bazında ayarlanamıyor.
66. Worker artık Crm ve Sales veri servislerini de yüklüyor (yalnızca otomasyon için); Worker başlangıcı biraz ağırlaştı.
67. **Akış Stüdyosu olayları outbox değil:** olay, iş kaydı kaydedildikten sonra ayrı yazılır; arada süreç çökerse olay kaybolabilir (ADR-044'te kabul edildi). Eylemler yeniden denenmez; yarıda kalan çalıştırma "Hata" olur ve bazı eylemler yapılmış olabilir.
68. Akış Stüdyosu tek Worker varsayıyor (teknik borç 20); iki Worker aynı olayı işlerse `(WorkflowId, EventId)` tekilliği ikinciyi durdurur, ama zamanlama satırı ikisinde de güncellenebilir.
69. Akış eylemleri yeni olay üretmez (döngü yok); 2. aşamada eklenirse derinlik sınırı gerekir. Akış ayarlarında üye silinirse yayın reddedilir ama yayındaki sürüm çalışırken o adım hata verir (bilinçli).
71. **Giden webhook:** geçici hatalarda yeniden denenir (`Automation:WebhookMaxAttempts`, varsayılan 3); tüm denemeler bitince adım "Hata" olur. Alıcı başına hız sınırı yok.
72. Güncel veri yenileyici (bekleme/onaydan sonra) yalnızca "Fatura kesildi" olayında var; diğer olaylarda veriler olay anındaki haliyle kalır.
73. Gelen webhook IP sınırı `RemoteIpAddress`'e göre; reverse proxy arkasında `ForwardedHeaders` yapılandırılmazsa tüm istekler tek IP sayılır (teknik borç 59 ile aynı konu).
74. Onay e-postası başarısız olursa yeniden denenmez (istek "Onaylarım"da yine görünür); menüde bekleyen onay sayısı rozeti yok (API `pending-count` hazır).
75. Özel alan değerleri kayıt silinince temizlenmez (yetim `FieldValues` satırı); özel alanla liste filtreleme/sıralama yok.
76. Herkese açık formlarda Google reCAPTCHA v2 (ADR-052) platform anahtarları tanımlıysa devrede (user-secrets; **anahtar tanımlanana kadar CAPTCHA istenmez**, gerçek anahtarla canlı denenmedi). iframe ile gömme yalnızca `/f/*` için açık (`web.config` ayrı `location`; IIS'te canlı doğrulanmadı), panel sayfaları `DENY`. Dosya yükleme sunucu diskinde (virüs taraması yok; DOCX/XLSX içeriği denetlenmez).
77. Kayıtlı görünümler yalnızca Görevler sayfasında; API Müşteriler ve Adaylar için de hazır.
78. Özel alan değerleri akış olayına olay anında yazılır; bekleme/onaydan sonra yeniden okunmaz.
79. Tuvalde dal düğümü sürüklenmez (iç içe CDK sürüklemesi sınırı); ↑/↓ ile taşınır. Serbest konum, yakınlaştırma ve mini harita yok.
80. Tuval sürükle-bırak testleri sentetik fare olaylarıyla yapıldı; otomatik (e2e) tuval testi yok.
81. **Ayarlar bilerek sınırlı:** tarih/sayı biçimi, haftanın ilk günü, logo, JWT/hız sınırı/e-posta/Worker aralıkları ve hatırlatma kademeleri parametrik değil (ADR-048'de gerekçeli).
83. **Saat dilimi (ADR-049) kısmen:** e-Fatura (yasal, Türkiye), izleme bildirimlerindeki "TSİ", `FinanceService`/`SalesService` içindeki "bugün" varsayımı ve sayfalardaki Angular `| date` boruları (tarayıcı dilimi) Türkiye/tarayıcı davranışında; web ve otomasyonlar ajansın dilimini kullanır, yani Türkiye dışı bir ajansta API'nin varsayılan iş günü ile ekranlar arasında kenar saatlerde fark olabilir. Dilim değişince yeniden planlama en geç ~5 dakika sürer; bekleyen "Bekle" adımları yeniden hesaplanmaz.
82. Ayar arayüzünde gösterilen varsayılan kod varsayılanıdır; operatör appsettings'te farklı değer verdiyse yalnızca ayar hiç girilmemişken uygulanır. Ayar değişiklikleri ve logo için denetim günlüğü var (ADR-052, Ayarlar › Değişiklik geçmişi); platform ayarı değişiklikleri günlüğe yazılmaz. Platform yöneticisi listesi yapılandırma dosyasıdır; production'da boş (platform sekmesi kapalı).
70. Görev tamamlandı olayı yalnızca `PUT /tasks/{id}` ile durum değişince yayınlanır; başka yoldan kapanan görevler (ör. ileride toplu işlem) tetiklemez.
48. Worker loglarında EF uyarısı: `Take` sıralamasız kullanılıyor (Traffic veya Domains zamanlayıcısı) – incelenmedi.

## Bilinen hatalar
- Bilinen bir uygulama hatası yok.
- Bu turda düzeltilenler (hepsi testle veya canlıda yakalandı):
  - Kurtarma koduyla MFA kapatma/kod yenileme 500 veriyordu (aynı kayıt hem güncellenip hem toplu siliniyordu).
  - E-posta gönderici HTML gövdeyi `text/plain` etiketliyordu; istemciler HTML göstermiyordu (izleme e-postaları dahil).
  - Aktif üye sorgusu SQL'e çevrilemiyordu (record projeksiyonundan sonra sıralama).
  - Güvenlik kurallarında phpinfo ve yapılandırma yedeği soft-404 sayfalarında yanlış alarm verebilirdi (test yazılırken bulundu, kurallar sıkılaştırıldı).

## Engeller
1. Git for Windows PATH'te değil.
2. **P-11 SMTP** (production e-posta).
3. P-1 Redis (dağıtık kilit).
4. P-7 kayıt modeli.
5. **P-13 PageSpeed anahtarı.**
6. **Anthropic API anahtarı** (`Ai:AnthropicApiKey`) – Claude ile analiz için; ajans ayrıca Raporlar sayfasından onay vermeli.
7. **Google OAuth istemcisi** (`Google:ClientId`, `Google:ClientSecret`) – GA4/Search Console için.
8. Clarity proje API anahtarları (site bazında, panelden).
9. `qrcode` npm paketi için onay (MFA QR kodu).
10. **P-16 kalan ön muhasebe kararları:** gerçek e-Fatura/e-Arşiv entegratörü + test hesabı (F5 adaptörü için), stok, muhasebe programına doğrudan aktarım, online tahsilat, kapsam (tüm ajanslar mı).

## Sonraki öncelikler
1. Push ve CI'nin ilk koşusu (commit 248bd97 yerelde hazır)
1a. Akış Stüdyosu yol haritası tamam (1–4). Kalanlar: 2b, 3b ve 4b (CAPTCHA kararı, formda dosya yükleme, iframe gömme; görev panosunda seçilen özel alan kartlarda gösteriliyor). Görünümler Görevler/Müşteriler/Adaylar'da, giden webhook yeniden denemesi ve müşteri, proje ve görev listesinde özel alanla filtreleme tamam (canlı tarayıcıda denenmedi). Testler: backend 879/879, web 136/136 (alan adı olayı, çıktı sırası denetimi, antivirüs kancası, platform ayar geçmişi, dal sürükleme ve tuval çizgisi de tamam; canlı: aday yenileyicisi, dışa aktarma, dal sürükleme) (reCAPTCHA, iframe gömme, form dosya yükleme, logo ve ayar geçmişi de tamam; canlı: gömülü görünüm, dosya yükleme/gönderme, logo, geçmiş, form silme) (aday ve görev yenileyicileri de tamam, canlı denenmedi) (akış dışa/içe aktarma, sürüm farkı, eylem sonucunu sonraki adımda kullanma, tuvalde yakınlaştırma + harita + serbest düğüm konumu da tamam, son ikisi canlı denendi; proje özel alan filtresi/sütunu canlı denendi).
1b. F5 gerçek entegratör adaptörü (entegratör seçimi + test hesabı, P-16) · production SMTP (P-11; müşteri hatırlatmaları ve özet için gerekli)
2. Anahtarların tanımlanıp Claude / Google / Clarity / PSI / Teams-Telegram'ın canlı doğrulanması
3. Teknik borç 20, 22, 38, 40 (dağıtık kilit, uptime özet tabloları, zamanlayıcı ölçeği, rapor önbelleği)
4. Playwright e2e (MFA girişi dahil)
5. Platform yöneticisi paneli (MFA sıfırlama, ajans askıya alma)
