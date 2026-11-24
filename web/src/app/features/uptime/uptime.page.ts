import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { MatButtonModule } from '@angular/material/button';
import { MatButtonToggleModule } from '@angular/material/button-toggle';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatTooltipModule } from '@angular/material/tooltip';
import { RouterLink } from '@angular/router';
import { Subject, catchError, of, startWith, switchMap, timer } from 'rxjs';
import { CheckPoint, Incident, MonitoredSite, MonitoringOverview } from '../../core/api/api-models';
import { toApiError } from '../../core/api/api-error';
import { MonitoringApi } from '../../core/api/monitoring-api';
import { AuthService } from '../../core/auth/auth.service';
import { Icon } from '../../shared/icon';
import { failureLabels, siteStateLabels } from '../../shared/labels';
import { Notifier } from '../../shared/notifier.service';
import { ResponseTimeChart } from '../../shared/response-time-chart';
import { TimeAgoPipe, percent } from '../../shared/time-ago';

const REFRESH_MS = 30_000;

@Component({
  selector: 'app-uptime-page',
  imports: [DatePipe, RouterLink, MatButtonModule, MatButtonToggleModule, MatProgressBarModule, MatTooltipModule, Icon, ResponseTimeChart, TimeAgoPipe],
  templateUrl: './uptime.page.html',
  styleUrl: './uptime.page.scss',
})
export class UptimePage {
  private readonly api = inject(MonitoringApi);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);

  protected readonly overview = signal<MonitoringOverview | null>(null);
  protected readonly sites = signal<MonitoredSite[]>([]);
  protected readonly loading = signal(true);
  protected readonly selectedId = signal<string | null>(null);
  protected readonly hours = signal(24);
  protected readonly points = signal<CheckPoint[]>([]);
  protected readonly incidents = signal<Incident[]>([]);
  protected readonly checking = signal<string | null>(null);

  protected readonly selected = computed(() => this.sites().find((s) => s.websiteId === this.selectedId()) ?? null);
  protected readonly stateLabels = siteStateLabels;
  protected readonly failureLabels = failureLabels;
  protected readonly percent = percent;

  private readonly refresh$ = new Subject<void>();
  private readonly detail$ = new Subject<void>();

  constructor() {
    // Overview + site list, refreshed every 30 s (the Worker checks in the background).
    this.refresh$
      .pipe(
        startWith(undefined),
        switchMap(() => timer(0, REFRESH_MS)),
        switchMap(() => this.api.sites().pipe(catchError((e: unknown) => this.fail(e, [] as MonitoredSite[])))),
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

    // Chart + incidents of the selected site.
    this.detail$
      .pipe(
        switchMap(() => {
          const id = this.selectedId();
          return id ? this.api.checks(id, this.hours()).pipe(catchError(() => of([] as CheckPoint[]))) : of([] as CheckPoint[]);
        }),
        takeUntilDestroyed(),
      )
      .subscribe((points) => this.points.set(points));

    this.detail$
      .pipe(
        switchMap(() => {
          const id = this.selectedId();
          return id
            ? this.api.incidents({ websiteId: id, pageSize: 10 }).pipe(catchError(() => of(null)))
            : of(null);
        }),
        takeUntilDestroyed(),
      )
      .subscribe((page) => this.incidents.set(page?.items ?? []));
  }

  protected select(websiteId: string): void {
    this.selectedId.set(websiteId);
    this.detail$.next();
  }

  protected setHours(hours: number): void {
    this.hours.set(hours);
    this.detail$.next();
  }

  protected checkNow(site: MonitoredSite, event: Event): void {
    event.stopPropagation();
    this.checking.set(site.websiteId);
    this.api.checkNow(site.websiteId).subscribe({
      next: () => {
        this.notifier.success(`"${site.name}" için kontrol sıraya alındı; sonuç birkaç saniye içinde görünecek.`);
        setTimeout(() => {
          this.checking.set(null);
          this.refresh$.next();
        }, 20_000);
      },
      error: (e: unknown) => {
        this.checking.set(null);
        this.notifier.error(toApiError(e));
      },
    });
  }

  protected sslClass(site: MonitoredSite): string {
    if (site.sslValid === false) return 'bad';
    if (site.sslDaysRemaining === null) return 'idle';
    if (site.sslDaysRemaining <= 7) return 'bad';
    if (site.sslDaysRemaining <= 30) return 'warn';
    return 'good';
  }

  protected uptimeClass(value: number | null): string {
    if (value === null) return 'idle';
    if (value >= 99.5) return 'good';
    if (value >= 95) return 'warn';
    return 'bad';
  }

  protected duration(incident: Incident): string {
    const end = incident.resolvedAtUtc ? new Date(incident.resolvedAtUtc).getTime() : Date.now();
    const minutes = Math.max(1, Math.round((end - new Date(incident.startedAtUtc).getTime()) / 60_000));
    return minutes >= 60 ? `${Math.floor(minutes / 60)} sa ${minutes % 60} dk` : `${minutes} dk`;
  }

  private fail<T>(error: unknown, fallback: T) {
    this.notifier.error(toApiError(error));
    this.loading.set(false);
    return of(fallback);
  }
}
