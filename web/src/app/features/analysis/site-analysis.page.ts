import { DecimalPipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { MatButtonModule } from '@angular/material/button';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatSlideToggleModule } from '@angular/material/slide-toggle';
import { MatTooltipModule } from '@angular/material/tooltip';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Subject, catchError, of, startWith, switchMap, timer } from 'rxjs';
import { IssueCategory, PagedResult, SeoIssue, SeoOverview, SeoPage, SeoSite } from '../../core/api/api-models';
import { SeoApi } from '../../core/api/analysis-api';
import { toApiError } from '../../core/api/api-error';
import { AuthService } from '../../core/auth/auth.service';
import { Icon } from '../../shared/icon';
import { crawlStatusLabels, severityLabels } from '../../shared/labels';
import { Notifier } from '../../shared/notifier.service';
import { ScoreGauge, scoreLevel } from '../../shared/score-gauge';
import { TimeAgoPipe } from '../../shared/time-ago';

export type AnalysisMode = 'seo' | 'content';

const REFRESH_MS = 30_000;
const PAGE_SIZE = 20;

/**
 * SEO and content analysis share one crawl (the Worker's SEO crawler), so both pages are this component:
 * route data `mode` decides which score, issue category and page columns are shown.
 */
@Component({
  selector: 'app-site-analysis-page',
  imports: [DecimalPipe, RouterLink, MatButtonModule, MatProgressBarModule, MatSlideToggleModule, MatTooltipModule, Icon, ScoreGauge, TimeAgoPipe],
  templateUrl: './site-analysis.page.html',
  styleUrl: './analysis.scss',
})
export class SiteAnalysisPage {
  private readonly api = inject(SeoApi);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);

  protected readonly mode: AnalysisMode = inject(ActivatedRoute).snapshot.data['mode'] === 'content' ? 'content' : 'seo';
  protected readonly category: IssueCategory = this.mode === 'content' ? 'Content' : 'Seo';

  protected readonly overview = signal<SeoOverview | null>(null);
  protected readonly sites = signal<SeoSite[]>([]);
  protected readonly loading = signal(true);
  protected readonly selectedId = signal<string | null>(null);
  protected readonly issues = signal<SeoIssue[]>([]);
  protected readonly pages = signal<PagedResult<SeoPage> | null>(null);
  protected readonly pageIndex = signal(1);
  protected readonly onlyWithIssues = signal(this.mode === 'seo');
  protected readonly requesting = signal<string | null>(null);

  protected readonly selected = computed(() => this.sites().find((s) => s.websiteId === this.selectedId()) ?? null);
  protected readonly severityLabels = severityLabels;
  protected readonly crawlStatusLabels = crawlStatusLabels;
  protected readonly scoreLevel = scoreLevel;

  private readonly refresh$ = new Subject<void>();
  private readonly detail$ = new Subject<void>();
  private readonly pages$ = new Subject<void>();

  constructor() {
    this.refresh$
      .pipe(
        startWith(undefined),
        switchMap(() => timer(0, REFRESH_MS)),
        switchMap(() => this.api.sites().pipe(catchError((e: unknown) => this.fail(e, [] as SeoSite[])))),
        takeUntilDestroyed(),
      )
      .subscribe((sites) => {
        const previous = this.selected()?.current?.id;
        this.sites.set(sites);
        this.loading.set(false);
        if (!this.selectedId() && sites.length > 0) {
          this.select(sites[0].websiteId);
        } else if (this.selected()?.current?.id !== previous) {
          this.detail$.next(); // a new crawl finished: reload its issues and pages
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
          return id ? this.api.issues(id, this.category).pipe(catchError(() => of([] as SeoIssue[]))) : of([] as SeoIssue[]);
        }),
        takeUntilDestroyed(),
      )
      .subscribe((issues) => {
        this.issues.set(issues);
        this.pages$.next();
      });

    this.pages$
      .pipe(
        switchMap(() => {
          const id = this.selectedId();
          return id
            ? this.api
                .pages(id, { page: this.pageIndex(), pageSize: PAGE_SIZE, onlyWithIssues: this.onlyWithIssues() })
                .pipe(catchError(() => of(null)))
            : of(null);
        }),
        takeUntilDestroyed(),
      )
      .subscribe((pages) => this.pages.set(pages));
  }

  protected score(site: SeoSite): number | null {
    return (this.mode === 'content' ? site.current?.contentScore : site.current?.seoScore) ?? null;
  }

  protected select(websiteId: string): void {
    this.selectedId.set(websiteId);
    this.pageIndex.set(1);
    this.detail$.next();
  }

  protected toggleOnlyWithIssues(value: boolean): void {
    this.onlyWithIssues.set(value);
    this.pageIndex.set(1);
    this.pages$.next();
  }

  protected goToPage(page: number): void {
    this.pageIndex.set(page);
    this.pages$.next();
  }

  protected isCrawling(site: SeoSite): boolean {
    return site.latest?.status === 'Running';
  }

  protected crawlNow(site: SeoSite): void {
    this.requesting.set(site.websiteId);
    this.api.crawlNow(site.websiteId).subscribe({
      next: () => {
        this.notifier.success(`"${site.name}" taramaya alındı. Tarama sitenin büyüklüğüne göre birkaç dakika sürebilir.`);
        setTimeout(() => {
          this.requesting.set(null);
          this.refresh$.next();
        }, 15_000);
      },
      error: (e: unknown) => {
        this.requesting.set(null);
        this.notifier.error(toApiError(e));
      },
    });
  }

  protected statusClass(code: number | null): string {
    if (code === null || code >= 400) return 'bad';
    if (code >= 300) return 'warn';
    return '';
  }

  private fail<T>(error: unknown, fallback: T) {
    this.notifier.error(toApiError(error));
    this.loading.set(false);
    return of(fallback);
  }
}
