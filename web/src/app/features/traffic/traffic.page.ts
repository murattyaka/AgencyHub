import { DatePipe, DecimalPipe, PercentPipe } from '@angular/common';
import { Component, computed, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatSelectModule } from '@angular/material/select';
import { forkJoin } from 'rxjs';
import { toApiError } from '../../core/api/api-error';
import { GoogleProperty, NamedCount, TrafficApi, TrafficSite, TrafficStatus, isGoogleConsentUrl } from '../../core/api/traffic-api';
import { AuthService } from '../../core/auth/auth.service';
import { Notifier } from '../../shared/notifier.service';

const RESULT_MESSAGES: Record<string, string> = {
  connected: 'Google hesabı bağlandı. Şimdi sitelere GA4 mülkü ve Search Console sitesi seçin.',
  denied: 'Google izni verilmedi; bağlantı kurulmadı.',
  failed: 'Google bağlantısı tamamlanamadı. Tekrar deneyin.',
  invalid: 'Bağlantı isteği geçersiz veya süresi dolmuş (10 dk). Tekrar deneyin.',
};

@Component({
  selector: 'app-traffic-page',
  imports: [DatePipe, DecimalPipe, PercentPipe, FormsModule, MatButtonModule, MatFormFieldModule, MatInputModule, MatSelectModule, MatProgressBarModule],
  styleUrls: ['../analysis/analysis.scss'],
  styles: `
    .connect {
      display: flex;
      gap: 12px;
      align-items: center;
      flex-wrap: wrap;
    }
    .grid {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(260px, 1fr));
      gap: 12px;
    }
    .bars {
      list-style: none;
      padding: 0;
      margin: 0;
      display: grid;
      gap: 6px;
    }
    .bars li {
      display: grid;
      grid-template-columns: 1fr auto;
      gap: 2px 8px;
      font: var(--mat-sys-body-small);
    }
    .bars .bar {
      grid-column: 1 / -1;
      height: 6px;
      border-radius: 3px;
      background: var(--ah-primary, #2457e6);
      opacity: 0.75;
    }
    .mapping {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(220px, 1fr));
      gap: 0 12px;
    }
    table.q {
      width: 100%;
      border-collapse: collapse;
      font: var(--mat-sys-body-small);
    }
    table.q td,
    table.q th {
      padding: 4px 6px;
      border-bottom: 1px solid var(--ah-border);
      text-align: right;
    }
    table.q td:first-child,
    table.q th:first-child {
      text-align: left;
    }
  `,
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <h1>Trafik ve Kullanıcı Davranışları</h1>
          <div class="subtitle">Google Analytics 4, Search Console ve Microsoft Clarity verileri tek ekranda. Veriler günde bir kez (son 28 gün) alınır; yalnızca okuma izni kullanılır.</div>
        </div>
      </header>

      @if (resultMessage(); as m) {
        <div class="notice" role="status">{{ m }}</div>
      }

      @if (status(); as s) {
        <div class="panel">
          <h2 class="panel-title">Google bağlantısı</h2>
          @if (!s.googleConfigured) {
            <p class="muted">
              Sunucuda Google OAuth istemcisi tanımlı değil (Google:ClientId ve Google:ClientSecret). Yönetici bunu Google Cloud Console'da oluşturup sunucu ayarına
              girdikten sonra hesap bağlanabilir. Clarity bağlantısı bundan bağımsız çalışır.
            </p>
          } @else if (s.googleConnected) {
            <div class="connect">
              <span>Bağlı · {{ s.connectedAtUtc | date: 'dd.MM.yyyy' }}</span>
              @if (s.lastError) {
                <span class="warn">{{ s.lastError }}</span>
              }
              @if (auth.canAdmin()) {
                <button mat-button type="button" (click)="connect()">Yeniden bağla</button>
                <button mat-button type="button" (click)="disconnect()">Bağlantıyı kaldır</button>
              }
            </div>
          } @else if (auth.canAdmin()) {
            <div class="connect">
              <button mat-flat-button type="button" (click)="connect()">Google hesabını bağla</button>
              <span class="muted">GA4 ve Search Console'a salt okuma izni istenir.</span>
            </div>
          } @else {
            <p class="muted">Google hesabını ajans yöneticisi bağlayabilir.</p>
          }
        </div>
      }

      @if (loading()) {
        <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" />
      }

      <div class="layout">
        <div class="panel sites">
          <h2 class="panel-title">Siteler</h2>
          <ul>
            @for (site of sites(); track site.websiteId) {
              <li>
                <button type="button" class="site analysis" [class.selected]="site.websiteId === selectedId()" (click)="select(site)">
                  <span class="main">
                    <span class="name">{{ site.name }}</span>
                    <span class="host">{{ site.capturedAtUtc ? (site.ga4?.sessions ?? '—') + ' oturum' : sourcesLabel(site) }}</span>
                  </span>
                </button>
              </li>
            }
          </ul>
        </div>

        @if (selected(); as site) {
          <div class="detail">
            @if (auth.canAdmin()) {
              <div class="panel">
                <h3 class="panel-title">Veri kaynakları</h3>
                <div class="mapping">
                  <mat-form-field appearance="outline">
                    <mat-label>GA4 mülkü</mat-label>
                    @if (ga4().length > 0) {
                      <mat-select [(ngModel)]="form.ga4">
                        <mat-option [value]="null">—</mat-option>
                        @for (p of ga4(); track p.id) {
                          <mat-option [value]="p.id">{{ p.name }}</mat-option>
                        }
                      </mat-select>
                    } @else {
                      <input matInput [(ngModel)]="form.ga4" placeholder="properties/123456789" />
                    }
                  </mat-form-field>
                  <mat-form-field appearance="outline">
                    <mat-label>Search Console sitesi</mat-label>
                    @if (searchConsole().length > 0) {
                      <mat-select [(ngModel)]="form.sc">
                        <mat-option [value]="null">—</mat-option>
                        @for (p of searchConsole(); track p.id) {
                          <mat-option [value]="p.id">{{ p.name }}</mat-option>
                        }
                      </mat-select>
                    } @else {
                      <input matInput [(ngModel)]="form.sc" placeholder="sc-domain:ornek.com" />
                    }
                  </mat-form-field>
                  <mat-form-field appearance="outline">
                    <mat-label>Clarity proje kimliği</mat-label>
                    <input matInput [(ngModel)]="form.clarityProject" />
                  </mat-form-field>
                  <mat-form-field appearance="outline">
                    <mat-label>{{ site.clarityConnected ? 'Clarity API anahtarı (kayıtlı – değiştirmek için girin)' : 'Clarity API anahtarı' }}</mat-label>
                    <input matInput type="password" autocomplete="off" [(ngModel)]="form.clarityToken" />
                  </mat-form-field>
                </div>
                <p class="kpi-caption">Clarity anahtarı: Clarity → Settings → Data Export → Generate new API token. Anahtar şifreli saklanır ve bir daha gösterilmez.</p>
                <button mat-stroked-button type="button" (click)="save(site)">Kaydet</button>
              </div>
            }

            <div class="panel">
              <div class="detail-head">
                <div>
                  <h2 class="panel-title">{{ site.name }}</h2>
                  <span class="kpi-caption">{{ site.capturedAtUtc ? 'Son veri: ' + (site.capturedAtUtc | date: 'dd.MM.yyyy HH:mm') : 'Henüz veri alınmadı' }}</span>
                </div>
                @if (auth.canEdit()) {
                  <button mat-stroked-button type="button" [disabled]="refreshing()" (click)="refresh(site)">{{ refreshing() ? 'Alınıyor…' : 'Şimdi güncelle' }}</button>
                }
              </div>
              @if (site.errors) {
                <p class="warn">{{ site.errors }}</p>
              }

              @if (site.ga4; as g) {
                <h3 class="panel-title">Google Analytics 4 (son 28 gün)</h3>
                <dl class="facts">
                  <div><dt>Oturum</dt><dd>{{ g.sessions | number: '1.0-0' }}</dd></div>
                  <div><dt>Aktif kullanıcı</dt><dd>{{ g.activeUsers | number: '1.0-0' }}</dd></div>
                  <div><dt>Etkileşim oranı</dt><dd>{{ g.engagementRate | percent: '1.0-1' }}</dd></div>
                  <div><dt>Ort. oturum süresi</dt><dd>{{ g.averageSessionSeconds | number: '1.0-0' }} sn</dd></div>
                </dl>
                <div class="grid">
                  @for (b of [{ t: 'Ülke', d: g.countries }, { t: 'Cihaz', d: g.devices }, { t: 'Trafik kaynağı', d: g.channels }, { t: 'En çok görüntülenen sayfalar', d: g.topPages }]; track b.t) {
                    <div>
                      <strong>{{ b.t }}</strong>
                      <ul class="bars">
                        @for (row of b.d; track row.name) {
                          <li>
                            <span>{{ row.name }}</span><span>{{ row.value | number: '1.0-0' }}</span>
                            <span class="bar" [style.width.%]="share(row, b.d)"></span>
                          </li>
                        } @empty {
                          <li class="muted">Veri yok</li>
                        }
                      </ul>
                    </div>
                  }
                </div>
              }

              @if (site.searchConsole; as sc) {
                <h3 class="panel-title">Google Search Console (28 gün)</h3>
                <dl class="facts">
                  <div><dt>Tıklama</dt><dd>{{ sc.clicks | number: '1.0-0' }}</dd></div>
                  <div><dt>Gösterim</dt><dd>{{ sc.impressions | number: '1.0-0' }}</dd></div>
                  <div><dt>TO (CTR)</dt><dd>{{ sc.ctr | percent: '1.1-1' }}</dd></div>
                  <div><dt>Ort. sıra</dt><dd>{{ sc.position | number: '1.1-1' }}</dd></div>
                </dl>
                @if (sc.topQueries.length > 0) {
                  <table class="q">
                    <thead><tr><th>Sorgu</th><th>Tıklama</th><th>Gösterim</th><th>Sıra</th></tr></thead>
                    <tbody>
                      @for (q of sc.topQueries; track q.query) {
                        <tr><td>{{ q.query }}</td><td>{{ q.clicks }}</td><td>{{ q.impressions }}</td><td>{{ q.position | number: '1.1-1' }}</td></tr>
                      }
                    </tbody>
                  </table>
                }
              }

              @if (site.clarity; as c) {
                <h3 class="panel-title">Microsoft Clarity (son 3 gün)</h3>
                <dl class="facts">
                  <div><dt>Oturum</dt><dd>{{ c.sessions ?? '—' }}</dd></div>
                  <div><dt>Ort. kaydırma derinliği</dt><dd>{{ c.averageScrollDepth === null ? '—' : (c.averageScrollDepth | number: '1.0-0') + '%' }}</dd></div>
                  <div><dt>Öfke tıklaması</dt><dd>{{ c.rageClickPercent === null ? '—' : (c.rageClickPercent | number: '1.0-1') + '% oturum' }}</dd></div>
                  <div><dt>Ölü tıklama</dt><dd>{{ c.deadClickPercent === null ? '—' : (c.deadClickPercent | number: '1.0-1') + '% oturum' }}</dd></div>
                </dl>
              }
              @if (site.clarityProjectId) {
                <p class="kpi-caption">
                  Tıklama ve kaydırma ısı haritaları ile oturum kayıtları Clarity'de görüntülenir:
                  <a [href]="'https://clarity.microsoft.com/projects/view/' + site.clarityProjectId + '/heatmaps'" target="_blank" rel="noopener noreferrer">Clarity'de ısı haritalarını aç</a>.
                  Kayıt ve ısı haritaları için ziyaretçi çerez onayı (KVKK) sitenizde alınmalıdır.
                </p>
              }
              @if (!site.ga4 && !site.searchConsole && !site.clarity) {
                <p class="muted">Bu site için henüz veri yok. Kaynakları seçip “Şimdi güncelle”ye basın.</p>
              }
            </div>
          </div>
        }
      </div>
    </section>
  `,
})
export class TrafficPage {
  private readonly api = inject(TrafficApi);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);

  /** ?google=connected|denied|failed|invalid after the OAuth redirect. */
  readonly google = input<string>();

  protected readonly status = signal<TrafficStatus | null>(null);
  protected readonly sites = signal<TrafficSite[]>([]);
  protected readonly selectedId = signal<string | null>(null);
  protected readonly selected = computed<TrafficSite | null>(() => this.sites().find((s) => s.websiteId === this.selectedId()) ?? null);
  protected readonly ga4 = signal<GoogleProperty[]>([]);
  protected readonly searchConsole = signal<GoogleProperty[]>([]);
  protected readonly loading = signal(true);
  protected readonly refreshing = signal(false);
  protected readonly resultMessage = computed(() => RESULT_MESSAGES[this.google() ?? ''] ?? null);
  protected form = { ga4: null as string | null, sc: null as string | null, clarityProject: null as string | null, clarityToken: '' };

  constructor() {
    this.load();
  }

  protected sourcesLabel(site: TrafficSite): string {
    const parts = [site.ga4PropertyId ? 'GA4' : null, site.searchConsoleSite ? 'Search Console' : null, site.clarityConnected ? 'Clarity' : null].filter(Boolean);
    return parts.length > 0 ? parts.join(' + ') : 'kaynak bağlı değil';
  }

  protected share(row: NamedCount, rows: NamedCount[]): number {
    const max = Math.max(...rows.map((r) => r.value), 1);
    return Math.round((row.value / max) * 100);
  }

  protected select(site: TrafficSite): void {
    this.selectedId.set(site.websiteId);
    this.form = { ga4: site.ga4PropertyId, sc: site.searchConsoleSite, clarityProject: site.clarityProjectId, clarityToken: '' };
  }

  protected connect(): void {
    this.api.connect().subscribe({
      next: ({ url }) => {
        if (isGoogleConsentUrl(url)) {
          window.location.assign(url);
        }
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  protected disconnect(): void {
    this.api.disconnect().subscribe({ next: () => this.load(), error: (e: unknown) => this.notifier.error(toApiError(e)) });
  }

  protected save(site: TrafficSite): void {
    this.api
      .setSources(site.websiteId, {
        ga4PropertyId: this.form.ga4 || null,
        searchConsoleSite: this.form.sc || null,
        clarityProjectId: this.form.clarityProject || null,
        clarityToken: this.form.clarityToken || null,
      })
      .subscribe({
        next: () => {
          this.notifier.success('Kaynaklar kaydedildi.');
          this.load();
        },
        error: (e: unknown) => this.notifier.error(toApiError(e)),
      });
  }

  protected refresh(site: TrafficSite): void {
    this.refreshing.set(true);
    this.api.refresh(site.websiteId).subscribe({
      next: () => {
        this.refreshing.set(false);
        this.load();
      },
      error: (e: unknown) => {
        this.notifier.error(toApiError(e));
        this.refreshing.set(false);
      },
    });
  }

  private load(): void {
    forkJoin({ status: this.api.status(), sites: this.api.sites() }).subscribe({
      next: ({ status, sites }) => {
        this.status.set(status);
        this.sites.set(sites);
        this.loading.set(false);
        const current = this.selected() ?? sites[0];
        if (current) {
          this.select(sites.find((s) => s.websiteId === current.websiteId) ?? current);
        }
        if (status.googleConnected && this.auth.canAdmin() && this.ga4().length === 0) {
          this.api.properties().subscribe({
            next: (p) => {
              this.ga4.set(p.ga4);
              this.searchConsole.set(p.searchConsole);
            },
            error: () => undefined,
          });
        }
      },
      error: (e: unknown) => {
        this.notifier.error(toApiError(e));
        this.loading.set(false);
      },
    });
  }
}
