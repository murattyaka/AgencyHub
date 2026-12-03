# PROJECT_ROADMAP

> Güncelleme: 2026-11-13 · Ürün vizyonu (V1–V6) ile hizalandı. Sprintler 2 haftalıktır; tarihler planlama varsayımıdır.

## Sürümler (ürün vizyonu)

| Sürüm | Kapsam | Sprint |
|---|---|---|
| **V0 – Temel** ✅ | Ajans/müşteri/proje/site yönetimi, kimlik doğrulama, çoklu ajans izolasyonu, web paneli | Sprint 1 |
| **V1 – İzleme** | Uptime (HTTP durum, yanıt süresi), SSL bitişi, DNS, kesinti kaydı ve **olası neden analizi**, bildirimler (e-posta → Teams/Telegram), **kural tabanlı Aksiyon Merkezi**, pasif güvenlik kontrolleri (SSL/TLS, güvenlik başlıkları) | Sprint 2–3 |
| **V2 – Analiz** | SEO crawler (meta, H1–H6, sitemap, robots, canonical, schema.org, Open Graph, kırık bağlantılar), Lighthouse / PageSpeed, Core Web Vitals, içerik envanteri, GA4 + Search Console entegrasyonu | Sprint 4–6 |
| **V3 – Güvenlik** ✅ | **Site sahipliği doğrulaması** (DNS TXT / dosya), aktif güvenlik taraması (OWASP, açık dizin, hassas dosya), eski yazılım/WordPress, değişiklik izleme | Sprint 7–8 |
| **V4 – Davranış** 🟡 altyapı | Microsoft Clarity ısı haritaları, ziyaretçi analizleri (ülke/şehir/cihaz, kaynaklar), KVKK/çerez kontrolü | Sprint 9 |
| **V5 – Yapay zekâ** ✅ (Claude anahtarı bekleniyor) | Akıllı öneriler, Aksiyon Merkezi önceliklendirmesi, haftalık yönetici raporu (PDF/Excel), çözüm asistanı | Sprint 10–11 |
| **V6 – Gelişmiş** 🟡 görevler | Görev yönetimi (atama, son tarih, değişiklik geçmişi), rakip analizi, maliyet/bakım takibi | Sprint 12+ |

## Akıllı Aksiyon Merkezi (tüm sürümleri kesen yetenek)
Her modülün bulgusu aynı aksiyon listesine düşer. Her aksiyonda şunlar bulunur: önem derecesi, sorunun açıklaması, dayanak veri, çözüm önerisi, tahmini iş süresi, sorumlu, durum ve çözüm sonrası yeniden analiz.
- **V1:** kural tabanlı (ör. "SSL bitimine 7 gün" → Kritik).
- **V5:** yapay zekâ ile önceliklendirme ve açıklama. Yapay zekâ onay olmadan değişiklik uygulamaz.

## Öncelikli farklılaştırıcılar (ürün vizyonu)
1. Siteye güncelleme geldiğinde önceki sürümle karşılaştırma (değişiklik izleme) – V3
2. Kesintide yalnızca bildirim değil, **olası neden + çözüm önerisi** – V1
3. Bulguları birleştirip işleri önem sırasına koyan aksiyon merkezi – V1 (kural) / V5 (yapay zekâ)

## Eklenecek gelişmiş özellikler (değerlendirmede)
| Özellik | Sürüm | Ön koşul / not |
|---|---|---|
| Domain bitişi, nameserver/DNS değişiklik takibi | V1–V2 | RDAP sorgusu |
| E-posta sağlığı (SPF, DKIM, DMARC, MX) | V2 | DNS sorguları |
| Google indeks takibi | V2 | Search Console OAuth |
| Görsel optimizasyonu (WebP/AVIF, lazy loading) | V2 | Lighthouse |
| Çoklu dil SEO kontrolü (TR/EN/AR, hreflang) | V2 | – |
| KVKK / çerez envanteri | V4 | Tarayıcı tabanlı tarama |
| Backlink analizi, anahtar kelime sıralaması, rakip takibi | V6 | **Ücretli veri sağlayıcı** (Google sonuç sayfası kazıma kullanım şartlarına aykırı) |
| WordPress eklenti açıkları | V3 | WPScan API lisansı |
| CPU/RAM/disk, yedekleme doğrulaması | V6 | Müşteri sunucusunda **ajan** |
| Yapay zekâ içerik asistanı | V5 | AI sağlayıcısı (P-2), KVKK |

## Sprint 2 – V1 çekirdeği ✅ (2026-11-13)
Aşağıdaki maddelerin tamamı yapıldı; ayrıntı PROJECT_STATUS'ta. Açık kalanlar: production SMTP (P-11), Teams/Telegram, özet tabloları, kanarya kontrolü.

## V2 – SEO, İçerik, Performans motorları 🟡 (2026-11-13)
Yapıldı (ayrıntı PROJECT_STATUS): kendi SEO tarayıcımız (robots, sitemap, 19 SEO kuralı, şeffaf skor), içerik envanteri ve zayıf/kopya içerik, PageSpeed Insights ile mobil/masaüstü Core Web Vitals (laboratuvar + gerçek kullanıcı), panel sayfaları, genel sağlık skoru.
V2'de kalanlar:
1. PageSpeed API anahtarı ile canlı doğrulama (P-13); ölçek için ajans bazlı anahtar veya yerel Lighthouse
2. GA4 + Search Console entegrasyonu (OAuth, şifreli token saklama) ve Google indeks durumu
3. Kırık dış bağlantı ve görsel kontrolü, yönlendirme zincirleri, hreflang
4. Benzer (birebir olmayan) içerik tespiti, güncelliğini yitirmiş içerik
5. JavaScript ile oluşturulan sayfalar için tarayıcı tabanlı tarama (Playwright, egress proxy)

## Sprint 3 + V3–V6 sayfaları ✅ (2026-11-13)
Yapıldı (ayrıntı PROJECT_STATUS): kullanıcı daveti ve rol yönetimi, MFA, Teams/Telegram, alan adı bitişi (RDAP) + nameserver takibi + SPF/DMARC/MX, kanarya kontrolü, CI iş akışı (çalıştırılmadı) · Güvenlik Merkezi (sahiplik doğrulaması, zararsız aktif tarama, değişiklik izleme, risk skoru) · Trafik (GA4, Search Console, Clarity altyapısı) · Raporlar (Excel, yazdırma/PDF, e-posta, haftalık) ve AI Danışmanı (Claude, onaylı) · Görevler (atama, geçmiş, süre, maliyet).

Kalanlar (öncelik sırasıyla):
1. Commit/push, CI'nin ilk koşusu; anahtarlarla canlı doğrulama (Claude, Google OAuth, Clarity, PSI, Teams/Telegram, SMTP)
2. Uptime özet tabloları + partition, dağıtık kilit (çoklu Worker), rapor önbelleği
3. Platform yöneticisi paneli (MFA sıfırlama, ajans askıya alma), kişi/site bazlı bildirim tercihleri, `CriticalFinding` kanal olayı
4. Playwright e2e, MFA QR kodu (paket onayı)
5. V3 ek: WordPress eklenti açıkları (WPScan lisansı, P-10), DKIM, sunucu tarafı PDF
6. V4 ek: KVKK/çerez envanteri (tarayıcı tabanlı tarama), Search Console indeks durumu
7. V6 ek: site sorumluları, analiz arşivi, rakip analizi (ücretli veri sağlayıcı)

## Müşteri tarafı: CRM + ön muhasebe (2026-11-18 başladı)
| Faz | Kapsam | Durum |
|---|---|---|
| **F1 – CRM** | Adaylar (kaynak, durum, sorumlu, tahmini değer, kaybetme nedeni), adaydan müşteriye dönüştürme, satış hunisi (sürükle-bırak, olasılık, ağırlıklı tahmin, kazanma oranı), aktiviteler (arama, toplantı, e-posta, not, hatırlatma; geciken/bugün/yaklaşan), ilgili kişiler, müşteri 360° kartı (CRM + projeler + siteler + açık aksiyonlar) | ✅ 2026-11-18 |
| **F2 – Katalog + Teklif** | Ürün/hizmet kataloğu (birim, KDV, aylık/yıllık), teklif (satır + genel iskonto, KDV dökümü, otomatik numara), revizyonlar, e-postayla gönderim, içeriden kabul/ret, fırsata bağlama, yazdırılabilir belge | ✅ 2026-11-18 |
| **F3 – Fatura + cari + kasa** | Satış faturası (tekliften veya serbest, boşluksuz iç seri), iade faturası, iptal, kısmi tahsilat + makbuz, cari ekstre ve bakiyeler, kasa/banka + virman, gider + kategori + tedarikçi, yaşlandırma, TCMB kuru, Excel aktarımı | ✅ 2026-11-18 |
| **F4 – Otomasyon** | Abonelikler (tekliften veya elle; taslak ya da otomatik kesim), müşteriye ödeme hatırlatmaları, ekibe günlük özet, CRM takip görevleri (geciken fatura, süresi dolacak teklif, abonelik yenileme) | ✅ 2026-11-19 |
| **F5 – e-Fatura / e-Arşiv** | Sağlayıcıdan bağımsız altyapı: UBL-TR 1.2, e-Fatura/e-Arşiv seçimi, GİB numara serileri, Worker kuyruğu (gönderim, durum, yeniden deneme, e-Arşiv iptali), ajans başına şifreli entegratör hesabı, simülatör | ✅ altyapı 2026-11-19 · ⏳ gerçek entegratör adaptörü (P-16) |

**Akış Stüdyosu – kodsuz iş akışları (ADR-044)**
| Aşama | Kapsam | Durum |
|---|---|---|
| **1. Motor + form tabanlı düzenleyici** | Tetikleyiciler (site erişilemiyor/düzeldi, yeni aday, teklif kabulü, görev tamamlandı, zamanlama, elle), koşullar, 4 eylem (Teams/Telegram, ekibe e-posta, görev, CRM takibi), `{{alan}}` yer tutucuları, taslak → sürüm, test, çalışma geçmişi, 4 hazır şablon | ✅ 2026-11-22 |
| **2. Gelişmiş akış (ADR-045)** | Onay adımı + "Onaylarım", bekleme (güncel veriyle devam), Evet/Hayır dalı, anahtarlı gelen webhook, imzalı ve SSRF korumalı giden webhook, "Fatura kesildi" olayı, 2 yeni şablon | ✅ 2026-11-22 |
| 2b. Kalanlar | Eylem sonucunu sonraki adımda kullanma ✅ 2026-11-29 (görev başlığı, e-posta alıcı sayısı; ileride daha fazla çıktı eklenebilir), daha fazla olay (alan adı bitiyor ✅ 2026-12-03; fatura gecikti, SSL bitiyor ✅ 2026-11-29), diğer olaylar için güncel veri okuyucuları (fatura ✅, site durumu ✅ 2026-11-29, aday ✅ 2026-11-30, görev ✅ 2026-12-01; teklif için gerek yok: kabul edilen teklif değişmiyor) | ⏳ (giden webhook yeniden denemesi ✅ 2026-11-28) |
| **3. Kodsuz özelleştirme (ADR-046)** | Müşteri/proje/görev özel alanları, herkese açık form oluşturucu (CRM adayı, spam korumaları), kayıtlı görünümler (Görevler), "Form gönderildi" tetikleyicisi, özel alanların akışlarda kullanımı | ✅ 2026-11-22 |
| 3b. Kalanlar | ✅ 2026-12-01 (ADR-052): formda dosya yükleme (sunucu diski), Google reCAPTCHA v2, formların iframe ile gömülmesi (yalnızca `/f/*`). Virüs taraması ✅ 2026-12-03 (isteğe bağlı ClamAV, ADR-053). Kalan: gerçek reCAPTCHA anahtarıyla ve IIS başlıklarıyla canlı doğrulama | ✅ (özel alanla filtre/sütun, görev panosunda özel alan gösterimi, kayıtlı görünümler, silinen kaydın değerlerinin temizlenmesi ✅ 2026-11-29) |
| **4. Görsel tuval (ADR-047)** | Sürükle-bırak akış tuvali (Liste/Tuval geçişi, palet, yan panel, kural kontrolü), kategorili ve önizlemeli şablon galerisi | ✅ 2026-11-23 |
| **Ayarlar (ADR-048)** | Parametrik ajans ayarları (hatırlatma/otomasyon saati ve süreleri, akış/form sınırları, ana renk, varsayılan tema), platform ayarları (varsayılan ve sınırlar, saklama süreleri), platform yöneticisi yapılandırması | ✅ 2026-11-24 |
| Ayarlar – kalanlar (logo ✅ ve ayar değişiklik geçmişi ✅ 2026-12-01, ADR-052; platform ayarı değişiklikleri günlükte henüz yok) | Saat dilimi ✅ (ADR-049; kalan: izleme bildirimleri, sunucudaki varsayılan iş günü, `| date` boruları), tarih/sayı biçimi, hatırlatma kademeleri, daha fazla değerin kataloga bağlanması (SEO/izleme eşikleri, haftalık rapor günü) | ⏳ |
| 4b. Kalanlar | Dal düğümünü sürükleme ✅ 2026-12-03, bağlantı çizgisi (kesik çizgi) ✅ | ✅ (akışları dışa/içe aktarma, sürüm farkı görüntüleme ✅ 2026-11-29; yakınlaştırma + harita + serbest düğüm konumu ✅ 2026-11-30) |

1. aşama kalanları: outbox ile atomik olay yazımı, çok Worker kilidi, sürüm farkı görüntüleme, akışları dışa/içe aktarma, Teams/Telegram eyleminin canlı doğrulanması.

F4 kalanları: kıst hesap, abonelik fiyat artışı (endeksleme), ayarlanabilir hatırlatma kademeleri, e-posta gönderim kuyruğu/sınırı, SMS/WhatsApp, çok Worker için dağıtık kilit.

F5 kalanları: gerçek entegratör adaptörü + test hesabıyla canlı doğrulama, GİB şematron/XSD doğrulaması, gelen e-faturalar, resmi PDF görüntü ve müşteriye e-posta, mükellef sorgulama ekranı.

F3 kalanları: kur farkı hesabı/faturası, stopaj ve KDV tevkifatı, çok satırlı gider, faturayı e-postayla gönderme, banka ekstresi içe aktarma, finansal denetim günlüğü, gerçek TCMB çağrısının Worker'da canlı doğrulanması.

F2 kalanları: müşteriye özel onay bağlantısı, sunucu tarafı PDF eki, teklif şablonları/logo, e-posta Reply-To ve gönderim sınırı.

F1 kalanları: e-posta/takvim senkronu yok, aday için web formu (iframe/endpoint) yok, CRM raporları (kaynak bazlı dönüşüm, satış temsilcisi performansı) yok, toplu içe aktarma (Excel/CSV) yok.

## Sprint 2 planı (tamamlandı)
1. Worker + zamanlayıcı (Hangfire veya `BackgroundService`, P-3), job'larda tenant bağlamı
2. `SafeHttpClient`: SSRF katman 2 (bağlanılan IP doğrulaması, yönlendirme kontrolü, limitler)
3. Uptime kontrolleri (HTTP durum kodu, yanıt süresi), SSL bitişi, DNS çözümleme
4. Olay (kesinti) kaydı ve kural tabanlı olası neden analizi
5. E-posta bildirimi
6. Kural tabanlı Aksiyon Merkezi; panelin "Uptime", "Güvenlik / SSL" ve "Açık aksiyonlar" kartlarının gerçek veriyle dolması (ECharts ile uptime grafiği)

## Bağımlılıklar
- V1–V3, Sprint 2'deki `SafeHttpClient` ve Worker altyapısına bağlıdır.
- V3 aktif taramaları, site sahipliği doğrulamasına bağlıdır.
- V5, V1–V4'te biriken veriye ve P-2 kararına bağlıdır.
