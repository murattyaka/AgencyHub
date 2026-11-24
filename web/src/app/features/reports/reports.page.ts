import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatSlideToggleModule } from '@angular/material/slide-toggle';
import { toApiError } from '../../core/api/api-error';
import { ExecutiveReport, InsightSettings, InsightsApi, ReportSite, metricText } from '../../core/api/insights-api';
import { AuthService } from '../../core/auth/auth.service';
import { findingSourceLabels, severityLabels } from '../../shared/labels';
import { Notifier } from '../../shared/notifier.service';

const COLUMNS = [
  { key: 'uptime.30d', label: 'Uptime 30g' },
  { key: 'response.last', label: 'Yanıt' },
  { key: 'performance.mobile', label: 'Mobil perf.' },
  { key: 'performance.desktop', label: 'Masaüstü perf.' },
  { key: 'seo.score', label: 'SEO' },
  { key: 'content.score', label: 'İçerik' },
  { key: 'security.risk', label: 'Güvenlik' },
];

@Component({
  selector: 'app-reports-page',
  imports: [DatePipe, MatButtonModule, MatProgressBarModule, MatSlideToggleModule],
  styles: `
    .actions-bar {
      display: flex;
      gap: 8px;
      flex-wrap: wrap;
    }
    .kpis {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(130px, 1fr));
      gap: 12px;
      margin: 16px 0;
    }
    .kpi {
      border: 1px solid var(--ah-border);
      border-radius: 12px;
      padding: 12px 14px;
    }
    .kpi b {
      display: block;
      font-size: 1.5rem;
    }
    .kpi span {
      color: var(--ah-muted);
      font-size: 0.85rem;
    }
    .table-wrap {
      overflow-x: auto;
      border: 1px solid var(--ah-border);
      border-radius: 12px;
    }
    table {
      width: 100%;
      border-collapse: collapse;
      font-size: 0.9rem;
    }
    th,
    td {
      padding: 8px 10px;
      border-bottom: 1px solid var(--ah-border);
      text-align: right;
      white-space: nowrap;
    }
    th:first-child,
    td:first-child {
      text-align: left;
    }
    h2 {
      font-size: 1.05rem;
      margin: 24px 0 8px;
    }
    ol.top li {
      margin-bottom: 8px;
    }
    .muted-line {
      color: var(--ah-muted);
      font-size: 0.85rem;
    }
    .settings {
      border: 1px solid var(--ah-border);
      border-radius: 12px;
      padding: 14px 16px;
      margin-top: 24px;
      display: grid;
      gap: 10px;
    }
    @media print {
      .no-print {
        display: none !important;
      }
      .table-wrap {
        overflow: visible;
        border: none;
      }
    }
  `,
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <h1>Raporlar</h1>
          <div class="subtitle">Tüm sitelerin uptime, performans, SEO ve güvenlik durumu ile öncelikli işler tek raporda.</div>
        </div>
        <div class="actions-bar no-print">
          <button mat-stroked-button type="button" (click)="downloadExcel()" [disabled]="!report()">Excel indir</button>
          <button mat-stroked-button type="button" (click)="print()" [disabled]="!report()">Yazdır / PDF</button>
          @if (auth.canAdmin()) {
            <button mat-flat-button type="button" (click)="send()" [disabled]="sending()">Şimdi e-postayla gönder</button>
          }
        </div>
      </header>

      @if (!report()) {
        <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" />
      }

      @if (report(); as r) {
        <p class="muted-line">{{ r.agencyName }} · {{ r.generatedAtUtc | date: 'dd.MM.yyyy HH:mm' }}</p>
        <div class="kpis">
          <div class="kpi"><b>{{ r.sites }}</b><span>web sitesi</span></div>
          <div class="kpi"><b>{{ r.openActions }}</b><span>açık aksiyon</span></div>
          <div class="kpi"><b>{{ r.critical }}</b><span>kritik</span></div>
          <div class="kpi"><b>{{ r.high }}</b><span>yüksek</span></div>
          @for (m of r.agencyMetrics; track m.key) {
            <div class="kpi"><b>{{ text(m) }}</b><span>{{ m.label.toLocaleLowerCase('tr') }}</span></div>
          }
        </div>

        <h2>Siteler</h2>
        <div class="table-wrap">
          <table>
            <thead>
              <tr>
                <th>Site</th>
                @for (c of columns; track c.key) {
                  <th>{{ c.label }}</th>
                }
                <th>Açık aksiyon</th>
              </tr>
            </thead>
            <tbody>
              @for (s of r.siteRows; track s.websiteId) {
                <tr>
                  <td>{{ s.name }}</td>
                  @for (c of columns; track c.key) {
                    <td>{{ cell(s, c.key) }}</td>
                  }
                  <td>{{ s.openActions }}{{ s.criticalActions > 0 ? ' (' + s.criticalActions + ' kritik)' : '' }}</td>
                </tr>
              }
            </tbody>
          </table>
        </div>

        <h2>Öncelikli işler</h2>
        @if (r.topActions.length === 0) {
          <p class="muted">Açık aksiyon yok.</p>
        } @else {
          <ol class="top">
            @for (a of r.topActions; track a.id) {
              <li>
                <strong>{{ severity[a.severity] }}</strong> · {{ a.websiteName }} · {{ a.title }}
                <span class="muted-line">({{ source(a.source) }})</span>
                <div class="muted-line">{{ a.recommendation }}</div>
              </li>
            }
          </ol>
        }
      }

      @if (auth.canAdmin() && settings(); as s) {
        <div class="settings no-print">
          <strong>Rapor ve yapay zekâ ayarları</strong>
          <mat-slide-toggle [checked]="s.weeklyReportEnabled" (change)="save($event.checked, s.aiEnabled)">
            Her pazartesi sabahı raporu yöneticilere e-postayla ve “Haftalık rapor” kanallarına gönder
          </mat-slide-toggle>
          @if (s.lastReportSentAtUtc) {
            <span class="muted-line">Son gönderim: {{ s.lastReportSentAtUtc | date: 'dd.MM.yyyy HH:mm' }}</span>
          }
          <mat-slide-toggle [checked]="s.aiEnabled" (change)="save(s.weeklyReportEnabled, $event.checked)">
            Yapay zekâ danışmanının analiz verilerini Anthropic (Claude) ile işlemesine izin ver
          </mat-slide-toggle>
          <span class="muted-line">
            Gönderilen veri: site adları ve adresleri, ölçüm sonuçları ve bulgu metinleri. Kişi adları ve e-posta adresleri gönderilmez.
            KVKK kapsamında yurt dışına veri aktarımı olduğunu müşterilerinizle olan sözleşmenizde değerlendirin.
            @if (!s.aiConfigured) {
              Sunucuda yapay zekâ anahtarı tanımlı değil; izin verilse de kural tabanlı plan üretilir.
            }
          </span>
        </div>
      }
    </section>
  `,
})
export class ReportsPage {
  private readonly api = inject(InsightsApi);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);

  protected readonly columns = COLUMNS;
  protected readonly severity = severityLabels;
  protected readonly report = signal<ExecutiveReport | null>(null);
  protected readonly settings = signal<InsightSettings | null>(null);
  protected readonly sending = signal(false);
  protected readonly hasData = computed(() => (this.report()?.siteRows.length ?? 0) > 0);

  constructor() {
    this.api.report().subscribe({ next: (r) => this.report.set(r), error: (e: unknown) => this.notifier.error(toApiError(e)) });
    if (this.auth.canAdmin()) {
      this.api.settings().subscribe({ next: (s) => this.settings.set(s), error: () => this.settings.set(null) });
    }
  }

  protected text = metricText;

  protected cell(site: ReportSite, key: string): string {
    return metricText(site.metrics.find((m) => m.key === key));
  }

  protected source(source: string): string {
    return findingSourceLabels[source] ?? source;
  }

  protected downloadExcel(): void {
    this.api.excel().subscribe({
      next: (blob) => {
        const url = URL.createObjectURL(blob);
        const link = document.createElement('a');
        link.href = url;
        link.download = `yaka-yazilim-rapor-${new Date().toISOString().slice(0, 10)}.xlsx`;
        link.click();
        URL.revokeObjectURL(url);
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  protected print(): void {
    window.print();
  }

  protected send(): void {
    this.sending.set(true);
    this.api.send().subscribe({
      next: (r) => {
        this.notifier.success(`Rapor ${r.recipients} yöneticiye gönderildi.`);
        this.sending.set(false);
      },
      error: (e: unknown) => {
        this.notifier.error(toApiError(e));
        this.sending.set(false);
      },
    });
  }

  protected save(weekly: boolean, ai: boolean): void {
    this.api.updateSettings(weekly, ai).subscribe({
      next: (s) => {
        this.settings.set(s);
        this.notifier.success('Ayarlar kaydedildi.');
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }
}
