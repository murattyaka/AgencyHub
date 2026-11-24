import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { RouterLink } from '@angular/router';
import { forkJoin } from 'rxjs';
import { toApiError } from '../../core/api/api-error';
import { AdvisorRun, AdvisorStatus, InsightsApi } from '../../core/api/insights-api';
import { AuthService } from '../../core/auth/auth.service';
import { Notifier } from '../../shared/notifier.service';

const CONFIDENCE: Record<string, string> = { high: 'Yüksek güven', medium: 'Orta güven', low: 'Düşük güven', Kural: 'Kural tabanlı' };

@Component({
  selector: 'app-ai-page',
  imports: [DatePipe, RouterLink, MatButtonModule, MatProgressBarModule],
  styles: `
    .status {
      border: 1px solid var(--ah-border);
      border-radius: 12px;
      padding: 12px 16px;
      margin-bottom: 16px;
    }
    .summary {
      font-size: 1rem;
      line-height: 1.6;
      border-left: 4px solid var(--ah-primary, #2457e6);
      padding: 8px 14px;
      margin: 8px 0 16px;
    }
    .items {
      list-style: none;
      padding: 0;
      margin: 0;
      display: grid;
      gap: 12px;
    }
    .item {
      border: 1px solid var(--ah-border);
      border-radius: 12px;
      padding: 12px 16px;
    }
    .item .head {
      display: flex;
      gap: 10px;
      align-items: baseline;
      flex-wrap: wrap;
    }
    .rank {
      font-weight: 700;
      font-size: 1.2rem;
      color: var(--ah-primary, #2457e6);
    }
    .chip {
      font-size: 0.75rem;
      padding: 2px 8px;
      border-radius: 999px;
      background: color-mix(in srgb, var(--ah-muted) 15%, transparent);
    }
    .item dl {
      display: grid;
      grid-template-columns: 110px 1fr;
      gap: 4px 12px;
      margin: 8px 0 0;
    }
    .item dt {
      color: var(--ah-muted);
    }
    .item dd {
      margin: 0;
    }
    .history {
      display: flex;
      gap: 6px;
      flex-wrap: wrap;
      margin: 8px 0 16px;
    }
    .history button.active {
      outline: 2px solid var(--ah-primary, #2457e6);
    }
  `,
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <h1>Yapay Zekâ Danışmanı</h1>
          <div class="subtitle">Tüm analizleri yorumlar ve önceliklendirilmiş bir iyileştirme planı hazırlar. Yalnızca öneri sunar, hiçbir değişikliği kendisi uygulamaz.</div>
        </div>
        @if (auth.canEdit()) {
          <button mat-flat-button type="button" (click)="run()" [disabled]="running()">{{ running() ? 'Analiz ediliyor…' : 'Yeni analiz' }}</button>
        }
      </header>

      @if (running()) {
        <mat-progress-bar mode="indeterminate" aria-label="Analiz ediliyor" />
      }

      @if (status(); as s) {
        <div class="status">
          @if (s.aiConfigured && s.aiEnabledForAgency) {
            Yapay zekâ <strong>açık</strong> (Claude). Analiz verileri yalnızca öneri üretmek için gönderilir; kişisel veri gönderilmez.
          } @else if (s.aiConfigured) {
            Yapay zekâ bu ajans için <strong>kapalı</strong>; plan kural tabanlı üretilir. Ajans yöneticisi <a routerLink="/reports">Raporlar</a> sayfasından izin verebilir.
          } @else {
            Sunucuda yapay zekâ anahtarı tanımlı değil; plan şeffaf kurallarla (önem derecesi, sitedeki sorun yoğunluğu) üretilir.
          }
        </div>
      }

      @if (runs().length > 1) {
        <div class="history" aria-label="Önceki analizler">
          @for (r of runs(); track r.id) {
            <button mat-stroked-button type="button" [class.active]="r.id === selected()?.id" (click)="selectedId.set(r.id)">
              {{ r.createdAtUtc | date: 'dd.MM HH:mm' }} · {{ r.source === 'Ai' ? 'AI' : 'Kural' }}
            </button>
          }
        </div>
      }

      @if (selected(); as r) {
        <p class="muted">
          {{ r.createdAtUtc | date: 'dd.MM.yyyy HH:mm' }} · {{ r.source === 'Ai' ? 'Claude' : 'Kural tabanlı' }}
          @if (r.source === 'Ai') {
            · {{ r.inputTokens + r.outputTokens }} token
          }
        </p>
        @if (r.note) {
          <p class="warn">{{ r.note }}</p>
        }
        <div class="summary">{{ r.summary }}</div>

        <ul class="items">
          @for (item of r.items; track item.priority) {
            <li class="item">
              <div class="head">
                <span class="rank">{{ item.priority }}</span>
                <strong>{{ item.title }}</strong>
                <span class="chip">{{ item.website }}</span>
                <span class="chip">{{ confidence(item.confidence) }}</span>
                <span class="chip">Tahmini iş: {{ item.effort }}</span>
              </div>
              <dl>
                <dt>Neden</dt>
                <dd>{{ item.why }}</dd>
                <dt>Dayanak veri</dt>
                <dd>{{ item.evidence }}</dd>
                <dt>Öneri</dt>
                <dd>{{ item.recommendation }}</dd>
              </dl>
            </li>
          } @empty {
            <li class="muted">Öncelikli bir iş bulunmadı.</li>
          }
        </ul>
      } @else if (!running()) {
        <p class="muted">Henüz analiz yok. “Yeni analiz” ile ilk planı oluşturun.</p>
      }
    </section>
  `,
})
export class AiPage {
  private readonly api = inject(InsightsApi);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);

  protected readonly status = signal<AdvisorStatus | null>(null);
  protected readonly runs = signal<AdvisorRun[]>([]);
  protected readonly selectedId = signal<string | null>(null);
  protected readonly selected = computed<AdvisorRun | null>(() => this.runs().find((r) => r.id === this.selectedId()) ?? this.runs()[0] ?? null);
  protected readonly running = signal(false);

  constructor() {
    forkJoin({ status: this.api.advisorStatus(), runs: this.api.advisorRuns() }).subscribe({
      next: ({ status, runs }) => {
        this.status.set(status);
        this.runs.set(runs);
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  protected confidence(value: string): string {
    return CONFIDENCE[value] ?? value;
  }

  protected run(): void {
    this.running.set(true);
    this.api.runAdvisor().subscribe({
      next: (run) => {
        this.runs.update((list) => [run, ...list].slice(0, 10));
        this.selectedId.set(run.id);
        this.running.set(false);
      },
      error: (e: unknown) => {
        this.notifier.error(toApiError(e));
        this.running.set(false);
      },
    });
  }
}
