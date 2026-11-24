import { HttpClient } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { MatButtonModule } from '@angular/material/button';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { RouterLink } from '@angular/router';
import { Observable, catchError, forkJoin, map, of } from 'rxjs';
import {
  ActionSummary,
  Agency,
  MonitoredSite,
  MonitoringOverview,
  PagedResult,
  PerformanceOverview,
  Project,
  SeoOverview,
  SeoSite,
  VitalsSummary,
  Website,
} from '../../core/api/api-models';
import { PerformanceApi, SeoApi } from '../../core/api/analysis-api';
import { ActionsApi, MonitoringApi } from '../../core/api/monitoring-api';
import { ClientsApi, ProjectsApi, WebsitesApi } from '../../core/api/resource-api';
import { AuthService } from '../../core/auth/auth.service';
import { Icon, IconName } from '../../shared/icon';
import { siteStateLabels, websiteStatusLabels } from '../../shared/labels';
import { ScoreGauge } from '../../shared/score-gauge';
import { TimeAgoPipe, percent } from '../../shared/time-ago';

interface DashboardData {
  agency: Agency | null;
  clientCount: number | null;
  projectCount: number | null;
  websiteCount: number | null;
  activeWebsiteCount: number | null;
  websites: Website[];
  projects: Project[];
  monitoring: MonitoringOverview | null;
  monitoredSites: MonitoredSite[];
  actions: ActionSummary | null;
  seo: SeoOverview | null;
  seoSites: SeoSite[];
  performance: PerformanceOverview | null;
}

interface MetricRow {
  label: string;
  value: string;
  tone?: 'good' | 'warn' | 'bad';
}

interface SetupStep {
  label: string;
  done: boolean;
  link: string;
  pending?: string;
}

interface ModulePreview {
  title: string;
  icon: IconName;
  release: string;
  link: string;
  rows: MetricRow[];
  live: boolean;
}

const SITE_PREVIEW_COUNT = 8;

@Component({
  selector: 'app-dashboard-page',
  imports: [RouterLink, MatButtonModule, MatProgressBarModule, Icon, ScoreGauge, TimeAgoPipe],
  templateUrl: './dashboard.page.html',
  styleUrl: './dashboard.page.scss',
})
export class DashboardPage {
  protected readonly auth = inject(AuthService);
  protected readonly loading = signal(true);
  protected readonly data = signal<DashboardData>({
    agency: null,
    clientCount: null,
    projectCount: null,
    websiteCount: null,
    activeWebsiteCount: null,
    websites: [],
    projects: [],
    monitoring: null,
    monitoredSites: [],
    actions: null,
    seo: null,
    seoSites: [],
    performance: null,
  });

  /**
   * Overall health: the average of the measured analysis scores (mobile performance and technical SEO).
   * Null until at least one of them exists — no invented numbers.
   */
  protected readonly health = computed(() => {
    const scores = [this.data().performance?.averageMobileScore, this.data().seo?.averageSeoScore].filter(
      (s): s is number => s !== null && s !== undefined,
    );
    return scores.length === 0 ? null : Math.round(scores.reduce((a, b) => a + b, 0) / scores.length);
  });

  protected readonly projectNames = computed(() => new Map(this.data().projects.map((p) => [p.id, p.name])));
  protected readonly monitorByWebsite = computed(() => new Map(this.data().monitoredSites.map((s) => [s.websiteId, s])));
  protected readonly statusLabels = websiteStatusLabels;
  protected readonly stateLabels = siteStateLabels;
  protected readonly percent = percent;

  /** Security KPI from passive checks: valid certificates and open security actions. */
  protected readonly security = computed(() => {
    const sites = this.data().monitoredSites;
    const checked = sites.filter((s) => s.sslValid !== null || s.url.startsWith('http://'));
    const healthy = checked.filter((s) => s.sslValid === true && (s.sslDaysRemaining ?? 0) > 30).length;
    return { checked: checked.length, healthy, problems: checked.length - healthy };
  });

  /** Real onboarding state. */
  protected readonly setupSteps = computed<SetupStep[]>(() => {
    const d = this.data();
    const monitored = (d.monitoring?.monitoredSites ?? 0) > 0;
    return [
      { label: 'Müşteri eklendi', done: (d.clientCount ?? 0) > 0, link: '/clients' },
      { label: 'Proje oluşturuldu', done: (d.projectCount ?? 0) > 0, link: '/projects' },
      { label: 'Web sitesi tanımlandı', done: (d.websiteCount ?? 0) > 0, link: '/websites' },
      { label: 'Uptime izlemesi açıldı', done: monitored, link: '/uptime' },
      { label: 'Bildirimler (e-posta, Sahip/Yönetici)', done: monitored, link: '/uptime' },
      { label: 'İlk SEO taraması', done: (d.seo?.crawledSites ?? 0) > 0, link: '/seo' },
      { label: 'İlk performans testi', done: (d.performance?.testedSites ?? 0) > 0, link: '/performance' },
    ];
  });
  protected readonly setupPercent = computed(() => {
    const steps = this.setupSteps();
    return Math.round((steps.filter((s) => s.done).length / steps.length) * 100);
  });

  protected readonly modules = computed<ModulePreview[]>(() => {
    const m = this.data().monitoring;
    const a = this.data().actions;
    const sec = this.security();
    const perf = this.data().performance;
    const seo = this.data().seo;
    const crawled = this.data().seoSites.filter((s) => s.current);
    const withSitemap = crawled.filter((s) => s.current!.sitemapFound).length;
    const withRobots = crawled.filter((s) => s.current!.robotsTxtFound).length;
    return [
      {
        title: 'Uptime (30 gün)',
        icon: 'pulse',
        release: 'Canlı',
        link: '/uptime',
        live: true,
        rows: [
          { label: 'Erişilebilirlik oranı', value: percent(m?.uptime30dPercent), tone: tone(m?.uptime30dPercent ?? null, 99.5, 95) },
          { label: 'Ortalama yanıt (24 sa)', value: m?.averageResponseMs24h != null ? `${m.averageResponseMs24h} ms` : '—' },
          { label: 'Açık kesinti', value: String(m?.openIncidents ?? '—'), tone: (m?.openIncidents ?? 0) > 0 ? 'bad' : 'good' },
        ],
      },
      {
        title: 'Güvenlik / SSL',
        icon: 'shield',
        release: 'Canlı',
        link: '/security',
        live: true,
        rows: [
          { label: 'Sağlıklı sertifika', value: `${sec.healthy} / ${sec.checked}`, tone: sec.problems > 0 ? 'warn' : 'good' },
          { label: '30 gün içinde bitecek', value: String(m?.sslExpiringWithin30Days ?? '—'), tone: (m?.sslExpiringWithin30Days ?? 0) > 0 ? 'warn' : 'good' },
          { label: 'Geçersiz sertifika', value: String(m?.sslInvalid ?? '—'), tone: (m?.sslInvalid ?? 0) > 0 ? 'bad' : 'good' },
          { label: 'Açık kritik/yüksek aksiyon', value: a ? String(a.critical + a.high) : '—', tone: a && a.critical + a.high > 0 ? 'warn' : 'good' },
        ],
      },
      {
        title: 'Core Web Vitals',
        icon: 'gauge',
        release: 'Canlı',
        link: '/performance',
        live: true,
        rows: [
          { label: 'Ortalama mobil skor', value: String(perf?.averageMobileScore ?? '—'), tone: tone(perf?.averageMobileScore ?? null, 90, 50) },
          { label: 'Largest Contentful Paint (LCP)', ...vitals(perf?.lcp) },
          { label: 'Etkileşim (INP / TBT)', ...vitals(perf?.responsiveness) },
          { label: 'Cumulative Layout Shift (CLS)', ...vitals(perf?.cls) },
        ],
      },
      {
        title: 'Teknik SEO',
        icon: 'seo',
        release: 'Canlı',
        link: '/seo',
        live: true,
        rows: [
          { label: 'Ortalama SEO skoru', value: String(seo?.averageSeoScore ?? '—'), tone: tone(seo?.averageSeoScore ?? null, 90, 50) },
          { label: 'Ortalama içerik skoru', value: String(seo?.averageContentScore ?? '—'), tone: tone(seo?.averageContentScore ?? null, 90, 50) },
          {
            label: 'Kritik / yüksek SEO sorunu',
            value: seo ? String(seo.criticalIssues + seo.highIssues) : '—',
            tone: seo && seo.crawledSites > 0 ? (seo.criticalIssues + seo.highIssues > 0 ? 'warn' : 'good') : undefined,
          },
          { label: 'Sitemap / robots.txt olan site', value: crawled.length > 0 ? `${withSitemap} / ${withRobots} (${crawled.length})` : '—' },
        ],
      },
    ];
  });

  constructor() {
    const http = inject(HttpClient);
    const monitoring = inject(MonitoringApi);
    const actions = inject(ActionsApi);
    const clients = inject(ClientsApi);
    const projects = inject(ProjectsApi);
    const websites = inject(WebsitesApi);
    const seoApi = inject(SeoApi);
    const performanceApi = inject(PerformanceApi);
    const total = (source: Observable<PagedResult<unknown>>) =>
      source.pipe(
        map((result) => result.totalCount),
        catchError(() => of(null)),
      );
    const one = { page: 1, pageSize: 1 };

    forkJoin({
      agency: http.get<Agency>('/api/v1/agency').pipe(catchError(() => of(null))),
      clientCount: total(clients.list(one)),
      projects: projects.list({ page: 1, pageSize: 100 }).pipe(catchError(() => of(null))),
      websitePage: websites.list({ page: 1, pageSize: SITE_PREVIEW_COUNT }).pipe(catchError(() => of(null))),
      activeWebsiteCount: total(websites.list({ ...one, status: 'Active' })),
      monitoring: monitoring.overview().pipe(catchError(() => of(null))),
      monitoredSites: monitoring.sites().pipe(catchError(() => of([] as MonitoredSite[]))),
      actions: actions.summary().pipe(catchError(() => of(null))),
      seo: seoApi.overview().pipe(catchError(() => of(null))),
      seoSites: seoApi.sites().pipe(catchError(() => of([] as SeoSite[]))),
      performance: performanceApi.overview().pipe(catchError(() => of(null))),
    })
      .pipe(takeUntilDestroyed())
      .subscribe((r) => {
        this.data.set({
          agency: r.agency,
          clientCount: r.clientCount,
          projectCount: r.projects?.totalCount ?? null,
          projects: r.projects?.items ?? [],
          websiteCount: r.websitePage?.totalCount ?? null,
          websites: r.websitePage?.items ?? [],
          activeWebsiteCount: r.activeWebsiteCount,
          monitoring: r.monitoring,
          monitoredSites: r.monitoredSites,
          actions: r.actions,
          seo: r.seo,
          seoSites: r.seoSites,
          performance: r.performance,
        });
        this.loading.set(false);
      });
  }
}

/** 'x / n iyi' for a Core Web Vital across sites; tone by the worst bucket present. */
function vitals(summary: VitalsSummary | undefined): Pick<MetricRow, 'value' | 'tone'> {
  const total = summary ? summary.good + summary.needsImprovement + summary.poor : 0;
  if (!summary || total === 0) return { value: '—' };
  return {
    value: `${summary.good} / ${total} iyi`,
    tone: summary.poor > 0 ? 'bad' : summary.needsImprovement > 0 ? 'warn' : 'good',
  };
}

function tone(value: number | null, good: number, warn: number): 'good' | 'warn' | 'bad' | undefined {
  if (value === null) return undefined;
  if (value >= good) return 'good';
  return value >= warn ? 'warn' : 'bad';
}
