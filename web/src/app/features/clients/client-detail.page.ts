import { DatePipe } from '@angular/common';
import { Component, computed, effect, inject, input, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatDialog } from '@angular/material/dialog';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { RouterLink } from '@angular/router';
import { filter, switchMap } from 'rxjs';
import { toApiError } from '../../core/api/api-error';
import {
  Activity,
  AssignableUser,
  ClientOverview,
  Contact,
  CrmApi,
  CrmOpportunity,
  formatMoney,
  formatTotals,
  stageLabels,
} from '../../core/api/crm-api';
import { FinanceApi, InvoiceListItem, invoiceStatusText } from '../../core/api/finance-api';
import { QuoteListItem, SalesApi, quoteStatusLabels } from '../../core/api/sales-api';
import { AuthService } from '../../core/auth/auth.service';
import { confirm } from '../../shared/confirm-dialog';
import { projectStatusLabels } from '../../shared/labels';
import { Notifier } from '../../shared/notifier.service';
import { ActivityTimeline } from '../crm/activity-timeline';
import { ActivityDialog, ActivityDialogData, ContactDialog, ContactDialogData, OpportunityDialog, OpportunityDialogData } from '../crm/crm-dialogs';
import { CustomFieldsPanel } from '../customization/custom-fields-panel';

/** Client 360°: people, sales, activity history and the technical health of the client's sites in one place. */
@Component({
  selector: 'app-client-detail-page',
  imports: [DatePipe, RouterLink, MatButtonModule, MatProgressBarModule, ActivityTimeline, CustomFieldsPanel],
  styleUrl: '../crm/crm.scss',
  styles: `
    .layout {
      display: grid;
      grid-template-columns: minmax(0, 2fr) minmax(0, 1fr);
      gap: 16px;
      align-items: start;
    }
    @media (max-width: 960px) {
      .layout {
        grid-template-columns: minmax(0, 1fr);
      }
    }
    .card {
      border: 1px solid var(--ah-border, rgba(127, 127, 127, 0.25));
      border-radius: 12px;
      padding: 14px 16px;
      margin-bottom: 16px;
      background: var(--ah-surface, transparent);
    }
    .card > header {
      display: flex;
      justify-content: space-between;
      align-items: center;
      gap: 8px;
      margin-bottom: 8px;
    }
    .card h2 {
      font-size: 1rem;
      margin: 0;
    }
    .rows {
      list-style: none;
      margin: 0;
      padding: 0;
    }
    .rows li {
      display: flex;
      justify-content: space-between;
      align-items: center;
      gap: 8px;
      padding: 8px 0;
      border-bottom: 1px solid var(--ah-border, rgba(127, 127, 127, 0.15));
    }
    .rows li:last-child {
      border-bottom: 0;
    }
    .rows .main {
      min-width: 0;
    }
    .rows .main strong {
      display: block;
    }
    .rows .sub {
      font-size: 0.82rem;
      color: var(--ah-muted);
      overflow-wrap: anywhere;
    }
    .rows .sub a {
      color: inherit;
    }
    .num {
      font-variant-numeric: tabular-nums;
      white-space: nowrap;
    }
    .badge-danger {
      color: var(--ah-danger, #c62828);
      font-weight: 600;
    }
    .back {
      text-decoration: none;
      color: var(--ah-muted);
      font-size: 0.875rem;
    }
  `,
  template: `
    <section class="page">
      <a class="back" routerLink="/clients">← Müşteriler</a>
      @if (loading() && !data()) {
        <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" />
      }
      @if (notFound()) {
        <p class="empty-state">Müşteri bulunamadı.</p>
      }

      @if (data(); as c) {
        <header class="page-header">
          <div>
            <h1>{{ c.name }}</h1>
            <div class="subtitle">
              {{ c.isActive ? 'Aktif müşteri' : 'Arşivlenmiş müşteri' }} · {{ c.createdAtUtc | date: 'dd.MM.yyyy' }} tarihinden beri
              @if (c.contactEmail) {
                · {{ c.contactEmail }}
              }
            </div>
          </div>
          @if (auth.canEdit()) {
            <div style="display: flex; gap: 8px; flex-wrap: wrap">
              <button mat-stroked-button type="button" (click)="logActivity()">Aktivite ekle</button>
              <button mat-flat-button type="button" (click)="editOpportunity(null)">Yeni fırsat</button>
            </div>
          }
        </header>

        <div class="kpis">
          <div class="kpi"><span class="n">{{ totals(c.openPipeline) }}</span><span class="l">Açık fırsatlar</span></div>
          <div class="kpi"><span class="n">{{ totals(c.wonTotal) }}</span><span class="l">Kazanılan toplam</span></div>
          <div class="kpi"><span class="n">{{ c.projects.length }}</span><span class="l">Proje</span></div>
          <div class="kpi"><span class="n">{{ siteCount() }}</span><span class="l">Web sitesi</span></div>
          <div class="kpi" [class.warn]="criticalActions() > 0"><span class="n">{{ openActions() }}</span><span class="l">Açık aksiyon ({{ criticalActions() }} kritik/yüksek)</span></div>
          <div class="kpi" [class.warn]="overdueCount() > 0"><span class="n">{{ c.openActivities.length }}</span><span class="l">Planlı aktivite</span></div>
        </div>

        <div class="layout">
          <div>
            <section class="card">
              <header>
                <h2>Satış fırsatları</h2>
              </header>
              <ul class="rows">
                @for (o of c.opportunities; track o.id) {
                  <li>
                    <div class="main">
                      <strong>{{ o.title }}</strong>
                      <div class="sub">
                        <span class="chip" [class]="'chip ' + o.stage">{{ stageLabels[o.stage] }}</span>
                        @if (o.ownerName) {
                          · {{ o.ownerName }}
                        }
                        @if (o.expectedCloseDate && o.stage !== 'Won' && o.stage !== 'Lost') {
                          · <span [class.overdue]="o.isOverdue">kapanış {{ o.expectedCloseDate | date: 'dd.MM.yyyy' }}</span>
                        }
                        @if (o.lostReason) {
                          · {{ o.lostReason }}
                        }
                      </div>
                    </div>
                    <span class="num">{{ money(o.amount, o.currency) }}</span>
                    @if (auth.canEdit()) {
                      <button mat-button type="button" (click)="editOpportunity(o)">Düzenle</button>
                    }
                  </li>
                } @empty {
                  <li class="muted">Henüz fırsat yok.</li>
                }
              </ul>
            </section>

            <section class="card">
              <header>
                <h2>Teklifler</h2>
                @if (auth.canEdit()) {
                  <a mat-button routerLink="/sales/quotes/new" [queryParams]="{ clientId: c.id }">Yeni teklif</a>
                }
              </header>
              <ul class="rows">
                @for (q of quotes(); track q.id) {
                  <li>
                    <div class="main">
                      <strong><a [routerLink]="['/sales/quotes', q.id]">{{ q.displayNumber }}</a> · {{ q.title }}</strong>
                      <div class="sub">
                        {{ quoteStatus(q) }}{{ q.isExpired ? ' · süresi doldu' : '' }} · {{ q.issueDate | date: 'dd.MM.yyyy' }}
                      </div>
                    </div>
                    <span class="num">{{ money(q.grandTotal, q.currency) }}</span>
                  </li>
                } @empty {
                  <li class="muted">Henüz teklif yok.</li>
                }
              </ul>
            </section>

            @if (auth.canEdit()) {
              <section class="card" aria-label="Finans">
                <header>
                  <h2>Finans</h2>
                  <div style="display: flex; gap: 4px; flex-wrap: wrap">
                    <a mat-button [routerLink]="['/finance/clients', c.id]">Cari ekstre</a>
                    <a mat-button routerLink="/finance/invoices/new" [queryParams]="{ clientId: c.id }">Yeni fatura</a>
                  </div>
                </header>
                @if (financeUnavailable()) {
                  <p class="muted" style="margin: 0">Finans bilgileri yüklenemedi.</p>
                } @else {
                  <div class="sub" style="margin-bottom: 6px">
                    @for (b of balances(); track b.currency) {
                      <span class="num" [class.badge-danger]="b.balance > 0">Bakiye {{ money(b.balance, b.currency) }}</span>
                      @if (!$last) {
                        ·
                      }
                    } @empty {
                      Cari hareket yok.
                    }
                    @if (activeSubscriptions() > 0) {
                      · {{ activeSubscriptions() }} aktif abonelik (<a routerLink="/finance/subscriptions">Abonelikler</a>)
                    }
                  </div>
                  <ul class="rows">
                    @for (i of invoices(); track i.id) {
                      <li>
                        <div class="main">
                          <strong><a [routerLink]="['/finance/invoices', i.id]">{{ i.number ?? 'Taslak' }}</a>{{ i.kind === 'Return' ? ' · İade' : '' }}</strong>
                          <div class="sub">
                            {{ invoiceStatus(i) }} · vade {{ i.dueDate | date: 'dd.MM.yyyy' }}
                            @if (i.isOverdue) {
                              · <span class="badge-danger">{{ i.daysOverdue }} gün gecikti</span>
                            }
                          </div>
                        </div>
                        <span class="num">{{ money(i.grandTotal, i.currency) }}</span>
                      </li>
                    } @empty {
                      <li class="muted">Henüz fatura yok.</li>
                    }
                  </ul>
                }
              </section>
            }

            <section class="card">
              <header>
                <h2>Planlı aktiviteler</h2>
              </header>
              <app-activity-timeline
                [items]="c.openActivities"
                [canEdit]="auth.canEdit()"
                [showLinks]="false"
                emptyText="Planlanmış bir takip yok."
                (complete)="complete($event)"
                (edit)="editActivity($event)"
              />
            </section>

            <section class="card">
              <header>
                <h2>Geçmiş</h2>
                <a mat-button routerLink="/crm/activities">Tüm aktiviteler</a>
              </header>
              <app-activity-timeline
                [items]="c.recentActivities"
                [canEdit]="auth.canEdit()"
                [showLinks]="false"
                emptyText="Henüz kayıt yok. Aramaları, toplantıları ve notları buraya ekleyin."
                (complete)="complete($event)"
                (edit)="editActivity($event)"
              />
            </section>
          </div>

          <div>
            <section class="card">
              <header>
                <h2>İlgili kişiler</h2>
                @if (auth.canEdit()) {
                  <button mat-button type="button" (click)="editContact(null)">Ekle</button>
                }
              </header>
              <ul class="rows">
                @for (p of c.contacts; track p.id) {
                  <li>
                    <div class="main">
                      <strong>{{ p.fullName }}{{ p.isPrimary ? ' ★' : '' }}</strong>
                      <div class="sub">
                        @if (p.title) {
                          {{ p.title }}<br />
                        }
                        @if (p.email) {
                          <a [href]="'mailto:' + p.email">{{ p.email }}</a><br />
                        }
                        @if (p.phone) {
                          <a [href]="'tel:' + p.phone">{{ p.phone }}</a>
                        }
                      </div>
                    </div>
                    @if (auth.canEdit()) {
                      <div style="display: flex">
                        <button mat-button type="button" (click)="editContact(p)">Düzenle</button>
                        <button mat-button type="button" (click)="removeContact(p)">Sil</button>
                      </div>
                    }
                  </li>
                } @empty {
                  <li class="muted">Kişi eklenmemiş.</li>
                }
              </ul>
            </section>

            <section class="card">
              <header>
                <h2>Projeler ve siteler</h2>
                <a mat-button [routerLink]="['/projects']" [queryParams]="{ clientId: c.id }">Projeler</a>
              </header>
              <ul class="rows">
                @for (p of c.projects; track p.id) {
                  <li style="display: block">
                    <strong>{{ p.name }}</strong> <span class="muted">· {{ projectStatus(p.status) }}</span>
                    @for (w of p.websites; track w.id) {
                      <div class="sub" style="display: flex; justify-content: space-between; gap: 8px; margin-top: 4px">
                        <span>{{ w.name }}</span>
                        <a routerLink="/actions" [class.badge-danger]="w.criticalOrHighActions > 0">
                          {{ w.openActions }} açık aksiyon
                        </a>
                      </div>
                    } @empty {
                      <div class="sub">Site yok.</div>
                    }
                  </li>
                } @empty {
                  <li class="muted">Proje yok.</li>
                }
              </ul>
            </section>

            <app-custom-fields class="card" entityType="Client" [entityId]="id()" [canEdit]="auth.canEdit()" title="Özel alanlar" />

            @if (c.notes) {
              <section class="card">
                <header><h2>Notlar</h2></header>
                <p style="white-space: pre-line; margin: 0">{{ c.notes }}</p>
              </section>
            }
          </div>
        </div>
      }
    </section>
  `,
})
export class ClientDetailPage {
  private readonly api = inject(CrmApi);
  private readonly sales = inject(SalesApi);
  protected readonly quotes = signal<QuoteListItem[]>([]);
  private readonly finance = inject(FinanceApi);
  protected readonly invoices = signal<InvoiceListItem[]>([]);
  protected readonly balances = signal<{ currency: string; balance: number }[]>([]);
  protected readonly activeSubscriptions = signal(0);
  protected readonly financeUnavailable = signal(false);
  private readonly dialog = inject(MatDialog);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);

  /** Route parameter :id. */
  readonly id = input.required<string>();

  protected readonly stageLabels = stageLabels;
  protected readonly totals = formatTotals;
  protected readonly money = formatMoney;
  protected readonly data = signal<ClientOverview | null>(null);
  protected readonly users = signal<AssignableUser[]>([]);
  protected readonly loading = signal(false);
  protected readonly notFound = signal(false);

  protected readonly siteCount = computed(() => this.data()?.projects.reduce((n, p) => n + p.websites.length, 0) ?? 0);
  protected readonly openActions = computed(
    () => this.data()?.projects.flatMap((p) => p.websites).reduce((n, w) => n + w.openActions, 0) ?? 0,
  );
  protected readonly criticalActions = computed(
    () => this.data()?.projects.flatMap((p) => p.websites).reduce((n, w) => n + w.criticalOrHighActions, 0) ?? 0,
  );
  protected readonly overdueCount = computed(() => this.data()?.openActivities.filter((a) => a.isOverdue).length ?? 0);

  constructor() {
    this.api.users().subscribe({ next: (u) => this.users.set(u), error: () => this.users.set([]) });
    effect(() => this.load(this.id()));
  }

  protected projectStatus(status: string): string {
    return projectStatusLabels[status as keyof typeof projectStatusLabels] ?? status;
  }

  protected editOpportunity(opportunity: CrmOpportunity | null): void {
    const c = this.data();
    if (!c) return;
    const data: OpportunityDialogData = { opportunity, clients: [{ id: c.id, name: c.name }], users: this.users(), clientId: c.id };
    this.dialog
      .open(OpportunityDialog, { data, width: '640px', maxWidth: '95vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe(() => {
        this.notifier.success('Fırsat kaydedildi.');
        this.load(c.id);
      });
  }

  protected logActivity(): void {
    this.editActivity(null);
  }

  protected editActivity(activity: Activity | null): void {
    const c = this.data();
    if (!c) return;
    const data: ActivityDialogData = { activity, users: this.users(), clientId: c.id, contacts: c.contacts };
    this.dialog
      .open(ActivityDialog, { data, width: '640px', maxWidth: '95vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe(() => {
        this.notifier.success('Aktivite kaydedildi.');
        this.load(c.id);
      });
  }

  protected complete(activity: Activity): void {
    this.api.completeActivity(activity.id).subscribe({
      next: () => this.load(this.id()),
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  protected editContact(contact: Contact | null): void {
    const c = this.data();
    if (!c) return;
    const data: ContactDialogData = { clientId: c.id, contact };
    this.dialog
      .open(ContactDialog, { data, width: '520px', maxWidth: '95vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe(() => {
        this.notifier.success('Kişi kaydedildi.');
        this.load(c.id);
      });
  }

  protected removeContact(contact: Contact): void {
    confirm(this.dialog, {
      title: 'Kişiyi sil',
      message: `${contact.fullName} silinecek. Aktivite geçmişi korunur, yalnızca kişiyle bağlantısı kaldırılır.`,
      confirmText: 'Sil',
    })
      .pipe(
        filter(Boolean),
        switchMap(() => this.api.deleteContact(contact.id)),
      )
      .subscribe({
        next: () => this.load(this.id()),
        error: (e: unknown) => this.notifier.error(toApiError(e)),
      });
  }

  protected quoteStatus(q: QuoteListItem): string {
    return quoteStatusLabels[q.status];
  }

  protected readonly invoiceStatus = invoiceStatusText;

  /** Finance is editor-only on the server; viewers never call it. */
  private loadFinance(id: string): void {
    if (!this.auth.canEdit()) return;
    this.financeUnavailable.set(false);
    this.finance.invoices({ clientId: id, page: 1, pageSize: 5 }).subscribe({
      next: (r) => this.invoices.set(r.items),
      error: () => {
        this.invoices.set([]);
        this.financeUnavailable.set(true);
      },
    });
    this.finance.clientStatement(id).subscribe({
      next: (s) => this.balances.set(s.currencies.map((c) => ({ currency: c.currency, balance: c.balance }))),
      error: () => this.balances.set([]),
    });
    this.finance.subscriptions({ clientId: id, status: 'Active' }).subscribe({
      next: (s) => this.activeSubscriptions.set(s.length),
      error: () => this.activeSubscriptions.set(0),
    });
  }

  private load(id: string): void {
    this.loading.set(true);
    this.loadFinance(id);
    this.sales.quotes({ clientId: id, page: 1, pageSize: 20 }).subscribe({
      next: (r) => this.quotes.set(r.items),
      error: () => this.quotes.set([]),
    });
    this.api.clientOverview(id).subscribe({
      next: (overview) => {
        this.data.set(overview);
        this.notFound.set(false);
        this.loading.set(false);
      },
      error: (e: unknown) => {
        const error = toApiError(e);
        this.notFound.set(error.status === 404);
        if (error.status !== 404) {
          this.notifier.error(error);
        }
        this.loading.set(false);
      },
    });
  }
}
