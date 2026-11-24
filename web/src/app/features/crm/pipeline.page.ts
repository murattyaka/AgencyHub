import { CdkDrag, CdkDragDrop, CdkDropList, CdkDropListGroup } from '@angular/cdk/drag-drop';
import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatDialog } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatMenuModule } from '@angular/material/menu';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatSelectModule } from '@angular/material/select';
import { RouterLink } from '@angular/router';
import { filter, forkJoin, switchMap } from 'rxjs';
import { toApiError } from '../../core/api/api-error';
import {
  AssignableUser,
  CrmApi,
  CrmOpportunity,
  CrmSummary,
  OPEN_STAGES,
  OpportunityStage,
  Pipeline,
  formatMoney,
  formatTotals,
  stageLabels,
} from '../../core/api/crm-api';
import { ClientsApi } from '../../core/api/resource-api';
import { AuthService } from '../../core/auth/auth.service';
import { confirm } from '../../shared/confirm-dialog';
import { LOOKUP_PAGE } from '../../shared/lookups';
import { Notifier } from '../../shared/notifier.service';
import { CrmNav } from './crm-nav';
import { ActivityDialog, ActivityDialogData, NamedRef, OpportunityDialog, OpportunityDialogData, askReason } from './crm-dialogs';

@Component({
  selector: 'app-pipeline-page',
  imports: [
    DatePipe,
    RouterLink,
    CdkDropListGroup,
    CdkDropList,
    CdkDrag,
    MatButtonModule,
    MatMenuModule,
    MatFormFieldModule,
    MatSelectModule,
    MatProgressBarModule,
    CrmNav,
  ],
  styleUrl: './crm.scss',
  styles: `
    .board {
      display: grid;
      grid-template-columns: repeat(4, minmax(240px, 1fr));
      gap: 12px;
      align-items: start;
      overflow-x: auto;
      padding-bottom: 8px;
    }
    @media (max-width: 1100px) {
      .board {
        grid-template-columns: repeat(4, 260px);
      }
    }
    .column {
      border-radius: 12px;
      padding: 10px;
      background: var(--ah-surface-2, rgba(127, 127, 127, 0.07));
      min-height: 160px;
    }
    .column header {
      margin: 2px 4px 10px;
    }
    .column h2 {
      font-size: 0.92rem;
      margin: 0;
      display: flex;
      justify-content: space-between;
    }
    .column .sum {
      font-size: 0.78rem;
      color: var(--ah-muted);
    }
    .list {
      min-height: 80px;
    }
    .deal {
      border: 1px solid var(--ah-border, rgba(127, 127, 127, 0.25));
      background: var(--ah-surface, var(--mat-sys-surface, #fff));
      border-radius: 10px;
      padding: 10px 12px;
      margin-bottom: 8px;
      cursor: grab;
    }
    .deal:hover {
      border-color: var(--ah-primary, #2457e6);
    }
    .deal .title {
      font-weight: 600;
      display: flex;
      justify-content: space-between;
      gap: 6px;
    }
    .deal .amount {
      font-variant-numeric: tabular-nums;
      margin: 4px 0;
    }
    .deal .meta {
      font-size: 0.78rem;
      color: var(--ah-muted);
      display: flex;
      flex-wrap: wrap;
      gap: 2px 8px;
    }
    .deal .meta a {
      color: inherit;
    }
    .menu-btn {
      min-width: 0;
      padding: 0 6px;
      line-height: 1;
      height: 24px;
    }
    .cdk-drag-preview {
      box-shadow: 0 8px 24px rgba(0, 0, 0, 0.2);
    }
    .cdk-drag-placeholder {
      opacity: 0.35;
    }
  `,
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <h1>CRM · Satış hunisi</h1>
          <div class="subtitle">Fırsatları aşamalar arasında sürükleyin. Kazanılan ve kaybedilen işler aylık sonuçlara yansır.</div>
        </div>
        @if (auth.canEdit()) {
          <button mat-flat-button type="button" (click)="edit(null)">Yeni fırsat</button>
        }
      </header>
      <app-crm-nav />

      @if (summary(); as s) {
        <div class="kpis">
          <div class="kpi"><span class="n">{{ totals(s.pipelineAmount) }}</span><span class="l">Açık huni ({{ s.openOpportunities }} fırsat)</span></div>
          <div class="kpi"><span class="n">{{ totals(s.weightedAmount) }}</span><span class="l">Ağırlıklı tahmin</span></div>
          <div class="kpi"><span class="n">{{ totals(s.wonAmountThisMonth) }}</span><span class="l">Bu ay kazanılan ({{ s.wonThisMonth }})</span></div>
          <div class="kpi"><span class="n">{{ pipeline()?.winRatePercent ?? '—' }}{{ pipeline()?.winRatePercent !== null ? '%' : '' }}</span><span class="l">Bu ay kazanma oranı</span></div>
          <div class="kpi"><span class="n">{{ s.openLeads }}</span><span class="l">Açık aday ({{ s.newLeadsThisMonth }} bu ay)</span></div>
          <div class="kpi" [class.warn]="s.overdueActivities > 0">
            <span class="n">{{ s.overdueActivities }}</span><span class="l">Geciken aktivite</span>
          </div>
        </div>
      }

      <div class="toolbar-row">
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Sorumlu</mat-label>
          <mat-select [value]="ownerId()" (valueChange)="ownerId.set($event); reload()">
            <mat-option [value]="null">Herkes</mat-option>
            @for (u of users(); track u.userId) {
              <mat-option [value]="u.userId">{{ u.displayName }}</mat-option>
            }
          </mat-select>
        </mat-form-field>
      </div>

      @if (loading()) {
        <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" />
      }

      <div class="board" cdkDropListGroup>
        @for (column of columns(); track column.stage) {
          <div class="column">
            <header>
              <h2><span>{{ labels[column.stage] }}</span><span class="muted">{{ column.count }}</span></h2>
              <div class="sum">{{ totals(column.amount) }}</div>
            </header>
            <div
              class="list"
              cdkDropList
              [cdkDropListData]="column.stage"
              [cdkDropListDisabled]="!auth.canEdit()"
              (cdkDropListDropped)="drop($event)"
              [attr.aria-label]="labels[column.stage] + ' aşaması'"
            >
              @for (o of column.items; track o.id) {
                <div class="deal" cdkDrag [cdkDragData]="o">
                  <div class="title">
                    <span>{{ o.title }}</span>
                    <button mat-button class="menu-btn" type="button" [matMenuTriggerFor]="menu" [attr.aria-label]="o.title + ' işlemleri'">⋯</button>
                  </div>
                  <div class="amount">{{ money(o.amount, o.currency) }} <span class="muted">· %{{ o.probability }}</span></div>
                  <div class="meta">
                    <a [routerLink]="['/clients', o.clientId]">{{ o.clientName ?? 'Müşteri' }}</a>
                    @if (o.ownerName) {
                      <span>{{ o.ownerName }}</span>
                    }
                    @if (o.expectedCloseDate) {
                      <span [class.overdue]="o.isOverdue">{{ o.expectedCloseDate | date: 'dd.MM.yyyy' }}{{ o.isOverdue ? ' (gecikti)' : '' }}</span>
                    }
                  </div>
                  <mat-menu #menu="matMenu">
                    <button mat-menu-item type="button" (click)="edit(o)">{{ auth.canEdit() ? 'Düzenle' : 'Ayrıntı' }}</button>
                    @if (auth.canEdit()) {
                      <a mat-menu-item routerLink="/sales/quotes/new" [queryParams]="{ clientId: o.clientId, opportunityId: o.id }">Teklif hazırla</a>
                      <button mat-menu-item type="button" (click)="logActivity(o)">Aktivite ekle</button>
                      <button mat-menu-item type="button" (click)="move(o, 'Won')">Kazanıldı olarak işaretle</button>
                      <button mat-menu-item type="button" (click)="lose(o)">Kaybedildi olarak işaretle</button>
                    }
                    @if (auth.canAdmin()) {
                      <button mat-menu-item type="button" (click)="remove(o)">Sil</button>
                    }
                  </mat-menu>
                </div>
              } @empty {
                <p class="muted" style="margin: 8px; font-size: 0.85rem">Fırsat yok.</p>
              }
            </div>
          </div>
        }
      </div>
    </section>
  `,
})
export class PipelinePage {
  private readonly api = inject(CrmApi);
  private readonly clientsApi = inject(ClientsApi);
  private readonly dialog = inject(MatDialog);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);

  protected readonly labels = stageLabels;
  protected readonly pipeline = signal<Pipeline | null>(null);
  protected readonly summary = signal<CrmSummary | null>(null);
  protected readonly users = signal<AssignableUser[]>([]);
  protected readonly clients = signal<NamedRef[]>([]);
  protected readonly ownerId = signal<string | null>(null);
  protected readonly loading = signal(false);

  protected readonly columns = computed(() => this.pipeline()?.stages.filter((s) => OPEN_STAGES.includes(s.stage)) ?? []);

  constructor() {
    forkJoin({ users: this.api.users(), clients: this.clientsApi.list({ ...LOOKUP_PAGE, status: 'Active' }) }).subscribe({
      next: ({ users, clients }) => {
        this.users.set(users);
        this.clients.set(clients.items.map((c) => ({ id: c.id, name: c.name })));
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
    this.reload();
  }

  protected totals = formatTotals;
  protected money = formatMoney;

  protected reload(): void {
    this.loading.set(true);
    forkJoin({ pipeline: this.api.pipeline(this.ownerId()), summary: this.api.summary() }).subscribe({
      next: ({ pipeline, summary }) => {
        this.pipeline.set(pipeline);
        this.summary.set(summary);
        this.loading.set(false);
      },
      error: (e: unknown) => {
        this.notifier.error(toApiError(e));
        this.loading.set(false);
      },
    });
  }

  protected drop(event: CdkDragDrop<OpportunityStage, OpportunityStage, CrmOpportunity>): void {
    const target = event.container.data;
    const deal = event.item.data;
    if (deal.stage !== target) {
      this.move(deal, target);
    }
  }

  protected move(deal: CrmOpportunity, stage: OpportunityStage, reason: string | null = null): void {
    this.api.moveStage(deal.id, stage, reason).subscribe({
      next: () => {
        if (stage === 'Won') {
          this.notifier.success(`"${deal.title}" kazanıldı.`);
        }
        this.reload();
      },
      error: (e: unknown) => {
        this.notifier.error(toApiError(e, { 404: 'Fırsat bulunamadı.' }));
        this.reload();
      },
    });
  }

  protected lose(deal: CrmOpportunity): void {
    askReason(this.dialog, { title: 'Fırsat kaybedildi', message: `"${deal.title}" neden kaybedildi?`, confirmText: 'Kaybedildi' })
      .pipe(filter((r): r is string => !!r))
      .subscribe((reason) => this.move(deal, 'Lost', reason));
  }

  protected edit(deal: CrmOpportunity | null): void {
    const data: OpportunityDialogData = { opportunity: deal, clients: this.clientOptions(deal), users: this.users() };
    this.dialog
      .open(OpportunityDialog, { data, width: '640px', maxWidth: '95vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe(() => {
        this.notifier.success('Fırsat kaydedildi.');
        this.reload();
      });
  }

  protected logActivity(deal: CrmOpportunity): void {
    const data: ActivityDialogData = { activity: null, users: this.users(), opportunityId: deal.id, clientId: deal.clientId };
    this.dialog
      .open(ActivityDialog, { data, width: '640px', maxWidth: '95vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe(() => {
        this.notifier.success('Aktivite kaydedildi.');
        this.reload();
      });
  }

  protected remove(deal: CrmOpportunity): void {
    confirm(this.dialog, { title: 'Fırsatı sil', message: `"${deal.title}" ve bağlı notları kalıcı olarak silinecek.`, confirmText: 'Sil' })
      .pipe(
        filter(Boolean),
        switchMap(() => this.api.deleteOpportunity(deal.id)),
      )
      .subscribe({
        next: () => {
          this.notifier.success('Fırsat silindi.');
          this.reload();
        },
        error: (e: unknown) => this.notifier.error(toApiError(e)),
      });
  }

  /** Archived clients are not offered for new deals, but an existing deal keeps showing its own client. */
  private clientOptions(deal: CrmOpportunity | null): NamedRef[] {
    const list = this.clients();
    if (deal && !list.some((c) => c.id === deal.clientId)) {
      return [...list, { id: deal.clientId, name: deal.clientName ?? 'Müşteri' }];
    }
    return list;
  }
}
