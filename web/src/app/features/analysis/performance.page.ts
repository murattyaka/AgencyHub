import { DecimalPipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { MatButtonModule } from '@angular/material/button';
import { MatButtonToggleModule } from '@angular/material/button-toggle';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatTooltipModule } from '@angular/material/tooltip';
import { RouterLink } from '@angular/router';
import { Subject, catchError, of, startWith, switchMap, timer } from 'rxjs';
import { PerformanceOverview, PerformanceRun, PerformanceSite, ScorePoint, Strategy, VitalsSummary } from '../../core/api/api-models';
import { PerformanceApi } from '../../core/api/analysis-api';
import { toApiError } from '../../core/api/api-error';
import { AuthService } from '../../core/auth/auth.service';
import { Icon } from '../../shared/icon';
import { Notifier } from '../../shared/notifier.service';
import { ScoreGauge, ScoreLevel, scoreLevel } from '../../shared/score-gauge';
import { ScoreHistoryChart } from '../../shared/score-history-chart';
import { TimeAgoPipe } from '../../shared/time-ago';

const REFRESH_MS = 60_000;

/** Web Vitals thresholds (web.dev), identical to the backend's PerformanceRules. */
export const VITALS = {
  lcp: { good: 2500, poor: 4000 },
  cls: { good: 0.1, poor: 0.25 },
  inp: { good: 200, poor: 500 },
  tbt: { good: 200, poor: 600 },
  fcp: { good: 1800, poor: 3000 },
  ttfb: { good: 800, poor: 1800 },
} as const;

export function rateVital(value: number | null, limits: { good: number; poor: number }): ScoreLevel {
  if (value === null) return 'idle';
  if (value <= limits.good) return 'good';
  if (value <= limits.poor) return 'warn';
  return 'bad';
}

export function seconds(ms: number | null): string {
  return ms === null ? '—' : `${(ms / 1000).toLocaleString('tr-TR', { minimumFractionDigits: 1, maximumFractionDigits: 1 })} sn`;
}

@Component({
  selector: 'app-performance-page',
  imports: [DecimalPipe, RouterLink, MatButtonModule, MatButtonToggleModule, MatProgressBarModule, MatTooltipModule, Icon, ScoreGauge, ScoreHistoryChart, TimeAgoPipe],
  templateUrl: './performance.page.html',
  styleUrl: './analysis.scss',
})
export class PerformancePage {
  private readonly api = inject(PerformanceApi);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);

  protected readonly overview = signal<PerformanceOverview | null>(null);
  protected readonly sites = signal<PerformanceSite[]>([]);
  protected readonly loading = signal(true);
  protected readonly selectedId = signal<string | null>(null);
  protected readonly strategy = signal<Strategy>('Mobile');
  protected readonly days = signal(30);
  protected readonly history = signal<ScorePoint[]>([]);
  protected readonly requesting = signal<string | null>(null);

  protected readonly selected = computed(() => this.sites().find((s) => s.websiteId === this.selectedId()) ?? null);
  protected readonly run = computed<PerformanceRun | null>(() => {
    const site = this.selected();
    return (this.strategy() === 'Mobile' ? site?.mobile : site?.desktop) ?? null;
  });

  protected readonly vitals = VITALS;
  protected readonly rate = rateVital;
  protected readonly seconds = seconds;
  protected readonly scoreLevel = scoreLevel;

  private readonly refresh$ = new Subject<void>();
  private readonly detail$ = new Subject<void>();

  constructor() {
    this.refresh$
      .pipe(
        startWith(undefined),
        switchMap(() => timer(0, REFRESH_MS)),
        switchMap(() => this.api.sites().pipe(catchError((e: unknown) => this.fail(e, [] as PerformanceSite[])))),
        takeUntilDestroyed(),
      )
      .subscribe((sites) => {
        this.sites.set(sites);
        this.loading.set(false);
        if (!this.selectedId() && sites.length > 0) {
          this.select(sites[0].websiteId);
        } else {
          this.detail$.next();
        }
      });

    this.refresh$
      .pipe(
        startWith(undefined),
        switchMap(() => timer(0, REFRESH_MS)),
        switchMap(() => this.api.overview().pipe(catchError(() => of(null)))),
        takeUntilDestroyed(),
      )
      .subscribe((overview) => this.overview.set(overview));

    this.detail$
      .pipe(
        switchMap(() => {
          const id = this.selectedId();
          return id ? this.api.history(id, this.days()).pipe(catchError(() => of([] as ScorePoint[]))) : of([] as ScorePoint[]);
        }),
        takeUntilDestroyed(),
      )
      .subscribe((points) => this.history.set(points));
  }

  protected select(websiteId: string): void {
    this.selectedId.set(websiteId);
    this.detail$.next();
  }

  protected setDays(days: number): void {
    this.days.set(days);
    this.detail$.next();
  }

  protected runNow(site: PerformanceSite): void {
    this.requesting.set(site.websiteId);
    this.api.runNow(site.websiteId).subscribe({
      next: () => {
        this.notifier.success(`"${site.name}" için PageSpeed testi sıraya alındı; mobil ve masaüstü testleri yaklaşık 1 dakika sürer.`);
        setTimeout(() => {
          this.requesting.set(null);
          this.refresh$.next();
        }, 45_000);
      },
      error: (e: unknown) => {
        this.requesting.set(null);
        this.notifier.error(toApiError(e));
      },
    });
  }

  protected share(summary: VitalsSummary | undefined, part: keyof VitalsSummary): number {
    if (!summary) return 0;
    const total = summary.good + summary.needsImprovement + summary.poor;
    return total === 0 ? 0 : (100 * summary[part]) / total;
  }

  protected total(summary: VitalsSummary | undefined): number {
    return summary ? summary.good + summary.needsImprovement + summary.poor : 0;
  }

  private fail<T>(error: unknown, fallback: T) {
    this.notifier.error(toApiError(error));
    this.loading.set(false);
    return of(fallback);
  }
}
