import { DatePipe } from '@angular/common';
import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatTooltipModule } from '@angular/material/tooltip';
import { RouterLink } from '@angular/router';
import { forkJoin } from 'rxjs';
import { toApiError } from '../../core/api/api-error';
import {
  SecurityApi,
  SecurityFinding,
  SecurityOverview,
  SecuritySite,
  SiteChange,
  VerificationInfo,
  verificationLabels,
} from '../../core/api/security-api';
import { AuthService } from '../../core/auth/auth.service';
import { DomainProfile, IntegrationsApi } from '../../core/api/integrations-api';
import { Icon } from '../../shared/icon';
import { findingSourceLabels, severityLabels } from '../../shared/labels';
import { Notifier } from '../../shared/notifier.service';
import { ScoreGauge, scoreLevel } from '../../shared/score-gauge';
import { TimeAgoPipe } from '../../shared/time-ago';

/** While a verification check or scan is pending, the page refreshes itself this often. */
const POLL_MS = 5000;

@Component({
  selector: 'app-security-page',
  imports: [DatePipe, RouterLink, MatButtonModule, MatProgressBarModule, MatTooltipModule, ScoreGauge, Icon, TimeAgoPipe],
  styleUrls: ['../analysis/analysis.scss'],
  styles: `
    .chip {
      font: var(--mat-sys-label-small);
      padding: 2px 8px;
      border-radius: 999px;
      background: color-mix(in srgb, var(--ah-muted) 15%, transparent);
      white-space: nowrap;
    }
    .chip.ok {
      background: color-mix(in srgb, var(--ah-good) 18%, transparent);
      color: var(--ah-good);
    }
    .chip.bad {
      background: color-mix(in srgb, var(--ah-bad) 15%, transparent);
      color: var(--ah-bad);
    }
    .steps {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(260px, 1fr));
      gap: 12px;
      margin: 12px 0;
    }
    .step {
      border: 1px solid var(--ah-border);
      border-radius: 10px;
      padding: 12px 14px;
    }
    .step h4 {
      margin: 0 0 8px;
    }
    code.copy {
      display: block;
      font-family: ui-monospace, Consolas, monospace;
      font-size: 0.85rem;
      padding: 6px 8px;
      border-radius: 6px;
      background: color-mix(in srgb, var(--ah-muted) 12%, transparent);
      word-break: break-all;
      user-select: all;
      margin: 4px 0 8px;
    }
    .row {
      display: flex;
      gap: 8px;
      flex-wrap: wrap;
      align-items: center;
    }
    .findings {
      list-style: none;
      padding: 0;
      margin: 0;
      display: grid;
      gap: 10px;
    }
    .finding {
      border-left: 4px solid var(--ah-muted);
      padding: 8px 12px;
      border-radius: 0 8px 8px 0;
      background: color-mix(in srgb, var(--ah-muted) 6%, transparent);
    }
    .finding.Critical {
      border-left-color: var(--ah-bad);
    }
    .finding.High {
      border-left-color: #e8710a;
    }
    .finding.Medium {
      border-left-color: var(--ah-warn);
    }
    .finding p {
      margin: 4px 0 0;
    }
    .changes {
      list-style: none;
      padding: 0;
      margin: 0;
      display: grid;
      gap: 6px;
      font: var(--mat-sys-body-small);
    }
    .alert {
      border-left: 4px solid var(--ah-bad);
      background: color-mix(in srgb, var(--ah-bad) 10%, transparent);
      border-radius: 0 10px 10px 0;
      padding: 10px 14px;
      margin-bottom: 12px;
    }
    .counts {
      display: flex;
      gap: 6px;
      flex-wrap: wrap;
    }
  `,
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <h1>Güvenlik Merkezi</h1>
          <div class="subtitle">
            SSL ve güvenlik başlıkları her izleme turunda tüm sitelerde pasif olarak kontrol edilir. Aktif tarama (açık dosyalar, dizin listeleme, eski yazılım,
            değişiklik izleme) yalnızca <strong>sahipliği doğrulanmış</strong> sitelerde, haftada bir ve zararsız GET istekleriyle yapılır.
          </div>
        </div>
      </header>

      @if (loading()) {
        <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" />
      }

      <div class="kpis four">
        <div class="panel kpi">
          <span class="kpi-title">Ortalama risk skoru</span>
          <span class="kpi-value" [class]="'kpi-value ' + level(overview()?.averageRiskScore ?? null)">{{ overview()?.averageRiskScore ?? '—' }}</span>
          <span class="kpi-caption">100 = bilinen açık bulgu yok</span>
        </div>
        <div class="panel kpi">
          <span class="kpi-title">Doğrulanmış site</span>
          <span class="kpi-value">{{ overview()?.verifiedSites ?? '—' }}<small> / {{ overview()?.sites ?? 0 }}</small></span>
          <span class="kpi-caption">aktif tarama yalnızca bunlarda</span>
        </div>
        <div class="panel kpi">
          <span class="kpi-title">Kritik bulgu</span>
          <span class="kpi-value" [class.bad]="(overview()?.criticalFindings ?? 0) > 0">{{ overview()?.criticalFindings ?? '—' }}</span>
          <span class="kpi-caption">hemen müdahale</span>
        </div>
        <div class="panel kpi">
          <span class="kpi-title">Yüksek bulgu</span>
          <span class="kpi-value" [class.warn]="(overview()?.highFindings ?? 0) > 0">{{ overview()?.highFindings ?? '—' }}</span>
          <span class="kpi-caption">bu hafta içinde</span>
        </div>
      </div>

      @if (!loading() && sites().length === 0) {
        <div class="panel empty">
          <app-icon name="shield" />
          <p>Henüz web sitesi yok.</p>
          <a mat-stroked-button routerLink="/websites">Web sitelerine git</a>
        </div>
      } @else {
        <div class="layout">
          <div class="panel sites">
            <h2 class="panel-title">Siteler</h2>
            <ul>
              @for (site of sites(); track site.websiteId) {
                <li>
                  <button type="button" class="site analysis" [class.selected]="site.websiteId === selectedId()" (click)="select(site.websiteId)">
                    <span class="main">
                      <span class="name">{{ site.name }}</span>
                      <span class="host">{{ statusLabel(site) }}</span>
                    </span>
                    <span class="score-pill" [class]="'score-pill ' + level(site.riskScore)" matTooltip="Risk skoru">{{ site.riskScore }}</span>
                  </button>
                </li>
              }
            </ul>
          </div>

          @if (selected(); as site) {
            <div class="detail">
              <div class="panel">
                <div class="detail-head">
                  <div>
                    <h2 class="panel-title">{{ site.name }}</h2>
                    <a class="host-link" [href]="site.url" target="_blank" rel="noopener noreferrer">{{ site.url }} <app-icon name="external" /></a>
                  </div>
                  <div class="row">
                    @if (site.verification?.status === 'Verified' && auth.canEdit()) {
                      <button mat-stroked-button type="button" [disabled]="site.scanRequested" (click)="scanNow(site)">
                        {{ site.scanRequested ? 'Tarama sırada…' : 'Şimdi tara' }}
                      </button>
                    }
                  </div>
                </div>

                @if (site.unapprovedScriptHosts.length > 0) {
                  <div class="alert" role="alert">
                    <strong>Onaylanmamış yeni script kaynağı:</strong> {{ site.unapprovedScriptHosts.join(', ') }}
                    <div class="muted">Bu scriptleri siz eklemediyseniz site ele geçirilmiş olabilir. Sizin eklediğiniz bir araçsa onaylayın.</div>
                    @if (auth.canAdmin()) {
                      <button mat-flat-button type="button" style="margin-top: 8px" (click)="approveScripts(site)">Bunları onayla</button>
                    }
                  </div>
                }

                <div class="gauges">
                  <app-score-gauge [score]="site.riskScore" label="Risk skoru" />
                  <div>
                    <div class="counts">
                      <span class="chip bad">{{ site.openFindings.critical }} kritik</span>
                      <span class="chip">{{ site.openFindings.high }} yüksek</span>
                      <span class="chip">{{ site.openFindings.medium }} orta</span>
                      <span class="chip">{{ site.openFindings.low }} düşük</span>
                    </div>
                    <p class="kpi-caption">Skor = 100 − (kritik×30 + yüksek×15 + orta×7 + düşük×2); SSL, güvenlik başlıkları, alan adı, e-posta (SPF/DMARC) ve aktif tarama bulguları dahil.</p>
                  </div>
                </div>

                @if (site.lastScan; as scan) {
                  <dl class="facts">
                    <div><dt>Son tarama</dt><dd>{{ scan.startedAtUtc | timeAgo }}{{ scan.status === 'Failed' ? ' (başarısız)' : '' }}</dd></div>
                    <div><dt>CMS</dt><dd>{{ scan.cms ? scan.cms + (scan.cmsVersion ? ' ' + scan.cmsVersion : '') : '—' }}</dd></div>
                    <div><dt>Sunucu</dt><dd>{{ scan.serverHeader ?? '—' }}</dd></div>
                    <div><dt>Platform</dt><dd>{{ scan.poweredBy ?? '—' }}</dd></div>
                  </dl>
                  @if (scan.failureReason) {
                    <p class="warn">{{ scan.failureReason }}</p>
                  }
                  <p class="kpi-caption">{{ scan.requestCount }} istek · sonraki tarama {{ site.nextScanAtUtc ? (site.nextScanAtUtc | date: 'dd.MM.yyyy HH:mm') : '—' }}</p>
                }
              </div>

              <div class="panel">
                <h3 class="panel-title">
                  Sahiplik doğrulaması
                  <span class="chip" [class.ok]="site.verification?.status === 'Verified'" [class.bad]="site.verification?.status === 'Failed'">
                    {{ site.verification ? labels[site.verification.status] : 'Başlatılmadı' }}
                  </span>
                </h3>
                @if (site.verification?.status === 'Verified') {
                  <p class="muted">
                    {{ site.verification!.method === 'DnsTxt' ? 'DNS TXT kaydı' : 'Doğrulama dosyası' }} ile {{ site.verification!.verifiedAtUtc | date: 'dd.MM.yyyy' }} tarihinde doğrulandı.
                    Kanıt haftada bir yeniden kontrol edilir; kaldırılırsa aktif tarama durur.
                  </p>
                } @else if (!auth.canAdmin()) {
                  <p class="muted">Sahiplik doğrulamasını ajans sahibi veya yöneticisi başlatabilir.</p>
                } @else if (verification(); as v) {
                  @if (v.error && v.status === 'Failed') {
                    <p class="warn">{{ v.error }}</p>
                  }
                  <p>Aşağıdaki yöntemlerden <strong>birini</strong> uygulayın, sonra “Kontrol et”e basın.</p>
                  <div class="steps">
                    <div class="step">
                      <h4>1. DNS TXT kaydı (önerilen)</h4>
                      <div class="muted">Ad (host)</div>
                      <code class="copy">{{ v.txtName }}</code>
                      <div class="muted">Değer</div>
                      <code class="copy">{{ v.txtValue }}</code>
                      <div class="kpi-caption">DNS yayılması birkaç dakika sürebilir.</div>
                    </div>
                    <div class="step">
                      <h4>2. Doğrulama dosyası</h4>
                      <div class="muted">Bu adreste yayınlayın</div>
                      <code class="copy">{{ v.fileUrl }}</code>
                      <div class="muted">Dosya içeriği (yalnızca bu satır)</div>
                      <code class="copy">{{ v.token }}</code>
                    </div>
                  </div>
                  <div class="row">
                    <button mat-flat-button type="button" [disabled]="v.status === 'Checking'" (click)="check(site)">
                      {{ v.status === 'Checking' ? 'Kontrol ediliyor…' : 'Kontrol et' }}
                    </button>
                    <button mat-button type="button" (click)="reset(site)" matTooltip="Eski belirteç geçersiz olur">Yeni belirteç üret</button>
                  </div>
                } @else {
                  <button mat-flat-button type="button" (click)="startVerification(site)">Doğrulamayı başlat</button>
                }
              </div>

              <div class="panel">
                <h3 class="panel-title">Açık güvenlik bulguları</h3>
                @if (findings().length === 0) {
                  <p class="muted">Açık bulgu yok.</p>
                } @else {
                  <ul class="findings">
                    @for (f of findings(); track f.actionId) {
                      <li class="finding" [class]="'finding ' + f.severity">
                        <strong>{{ severity[f.severity] }} · {{ f.title }}</strong> <span class="muted">({{ source(f.source) }})</span>
                        <p>{{ f.evidence }}</p>
                        <p class="muted"><b>Öneri:</b> {{ f.recommendation }}</p>
                      </li>
                    }
                  </ul>
                  <p class="kpi-caption">Bulgular Aksiyon Merkezi'nde de listelenir ve sorun giderildiğinde bir sonraki taramada otomatik kapanır. <a routerLink="/actions">Aksiyon Merkezi</a></p>
                }
              </div>

              <div class="panel">
                <h3 class="panel-title">Alan adı ve e-posta güvenliği</h3>
                @if (domainOf(site.websiteId); as d) {
                  <dl class="facts">
                    <div><dt>Alan adı</dt><dd>{{ d.domain }}</dd></div>
                    <div>
                      <dt>Bitiş</dt>
                      <dd [class.bad]="(d.daysToExpiry ?? 999) <= 7" [class.warn]="(d.daysToExpiry ?? 999) > 7 && (d.daysToExpiry ?? 999) <= 30">
                        @if (d.expiresAtUtc) {
                          {{ d.expiresAtUtc | date: 'dd.MM.yyyy' }} ({{ d.daysToExpiry }} gün)
                        } @else {
                          {{ d.rdapStatus === 'Unsupported' ? 'Bu uzantı RDAP sunmuyor' : '—' }}
                        }
                      </dd>
                    </div>
                    <div><dt>Kayıt firması</dt><dd>{{ d.registrar ?? '—' }}</dd></div>
                    <div><dt>Nameserver</dt><dd>{{ d.nameServers.join(', ') || '—' }}</dd></div>
                  </dl>
                  @if (d.nameServersChangedAtUtc) {
                    <p class="warn">Nameserver {{ d.nameServersChangedAtUtc | date: 'dd.MM.yyyy' }} tarihinde değişti (önceki: {{ d.previousNameServers }}).</p>
                  }
                  <dl class="facts">
                    <div><dt>SPF</dt><dd [class.bad]="!d.spfRecord">{{ d.spfRecord ?? 'yok' }}</dd></div>
                    <div><dt>DMARC</dt><dd [class.bad]="!d.dmarcRecord">{{ d.dmarcRecord ?? 'yok' }}</dd></div>
                    <div><dt>MX</dt><dd>{{ d.mxHosts.join(', ') || 'yok' }}</dd></div>
                    <div><dt>Son kontrol</dt><dd>{{ d.lastCheckedAtUtc ? (d.lastCheckedAtUtc | timeAgo) : 'sırada' }}</dd></div>
                  </dl>
                  @if (d.lastError) {
                    <p class="kpi-caption">{{ d.lastError }}</p>
                  }
                  <p class="kpi-caption">Günde bir kez kontrol edilir (RDAP + DNS); bu kontroller doğrulama gerektirmez. DKIM, seçici (selector) bilinmeden kontrol edilemez.</p>
                } @else {
                  <p class="muted">Henüz kontrol edilmedi; Worker birkaç dakika içinde ilk kontrolü yapar.</p>
                }
              </div>

              <div class="panel">
                <h3 class="panel-title">Değişiklik geçmişi (ana sayfa)</h3>
                @if (changes().length === 0) {
                  <p class="muted">Henüz tarama yok.</p>
                } @else {
                  <ul class="changes">
                    @for (c of changes(); track c.id) {
                      <li>
                        <strong>{{ c.capturedAtUtc | date: 'dd.MM.yyyy HH:mm' }}</strong> ·
                        {{ c.changeSummary ?? 'Değişiklik yok' }}
                      </li>
                    }
                  </ul>
                }
              </div>
            </div>
          }
        </div>
      }
    </section>
  `,
})
export class SecurityPage {
  private readonly api = inject(SecurityApi);
  private readonly integrations = inject(IntegrationsApi);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);

  protected readonly labels = verificationLabels;
  protected readonly severity = severityLabels;
  protected readonly loading = signal(true);
  protected readonly overview = signal<SecurityOverview | null>(null);
  protected readonly sites = signal<SecuritySite[]>([]);
  protected readonly selectedId = signal<string | null>(null);
  protected readonly selected = computed(() => this.sites().find((s) => s.websiteId === this.selectedId()) ?? null);
  protected readonly verification = signal<VerificationInfo | null>(null);
  protected readonly findings = signal<SecurityFinding[]>([]);
  protected readonly changes = signal<SiteChange[]>([]);
  protected readonly domains = signal<DomainProfile[]>([]);
  private poll: ReturnType<typeof setTimeout> | undefined;

  constructor() {
    inject(DestroyRef).onDestroy(() => clearTimeout(this.poll));
    this.load();
  }

  protected domainOf(websiteId: string): DomainProfile | null {
    return this.domains().find((d) => d.websiteId === websiteId) ?? null;
  }

  protected level(score: number | null) {
    return scoreLevel(score);
  }

  protected source(source: string): string {
    return findingSourceLabels[source] ?? source;
  }

  protected statusLabel(site: SecuritySite): string {
    const v = site.verification?.status;
    if (v === 'Verified') {
      return site.lastScan ? `doğrulandı · taramada ${site.lastScan.findingCount} bulgu` : 'doğrulandı · tarama sırada';
    }
    return v ? verificationLabels[v].toLocaleLowerCase('tr') + ' · yalnızca pasif' : 'yalnızca pasif kontroller';
  }

  protected select(websiteId: string): void {
    this.selectedId.set(websiteId);
    const site = this.sites().find((s) => s.websiteId === websiteId);
    this.verification.set(site?.verification ?? null);
    forkJoin({ findings: this.api.findings(websiteId), changes: this.api.changes(websiteId) }).subscribe({
      next: ({ findings, changes }) => {
        this.findings.set(findings);
        this.changes.set(changes);
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  protected startVerification(site: SecuritySite): void {
    this.api.verification(site.websiteId).subscribe({
      next: (v) => this.verification.set(v),
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  protected check(site: SecuritySite): void {
    this.api.checkVerification(site.websiteId).subscribe({
      next: (v) => {
        this.verification.set(v);
        this.notifier.success('Kontrol sıraya alındı; sonuç birkaç saniye içinde burada görünecek.');
        this.schedulePoll();
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  protected reset(site: SecuritySite): void {
    this.api.resetVerification(site.websiteId).subscribe({
      next: (v) => {
        this.verification.set(v);
        this.load();
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  protected scanNow(site: SecuritySite): void {
    this.api.scanNow(site.websiteId).subscribe({
      next: () => {
        this.notifier.success('Tarama sıraya alındı. Yaklaşık 20 istek, birkaç dakika sürer.');
        this.load();
        this.schedulePoll();
      },
      error: (e: unknown) => this.notifier.error(toApiError(e, { 422: 'Aktif tarama için önce sahipliği doğrulayın.' })),
    });
  }

  protected approveScripts(site: SecuritySite): void {
    this.api.approveScripts(site.websiteId).subscribe({
      next: () => {
        this.notifier.success('Script kaynakları onaylandı; site yeniden taranacak.');
        this.load();
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  private schedulePoll(): void {
    clearTimeout(this.poll);
    this.poll = setTimeout(() => this.load(true), POLL_MS);
  }

  private load(fromPoll = false): void {
    forkJoin({ overview: this.api.overview(), sites: this.api.sites(), domains: this.integrations.domains() }).subscribe({
      next: ({ overview, sites, domains }) => {
        this.domains.set(domains);
        this.overview.set(overview);
        this.sites.set(sites);
        this.loading.set(false);
        const id = this.selectedId() ?? sites[0]?.websiteId ?? null;
        if (id) {
          this.select(id);
        }
        const pending = sites.some((s) => s.verification?.status === 'Checking' || s.scanRequested);
        if (pending && (fromPoll || !this.poll)) {
          this.schedulePoll();
        }
      },
      error: (e: unknown) => {
        this.notifier.error(toApiError(e));
        this.loading.set(false);
      },
    });
  }
}
