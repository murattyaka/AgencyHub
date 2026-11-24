import { Component, inject, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatButtonToggleModule } from '@angular/material/button-toggle';
import { MatDialog } from '@angular/material/dialog';
import { MatPaginatorModule, PageEvent } from '@angular/material/paginator';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { filter, forkJoin } from 'rxjs';
import { PagedResult } from '../../core/api/api-models';
import { toApiError } from '../../core/api/api-error';
import { Activity, ActivityView, AssignableUser, CrmApi, CrmSummary } from '../../core/api/crm-api';
import { ClientsApi } from '../../core/api/resource-api';
import { AuthService } from '../../core/auth/auth.service';
import { LOOKUP_PAGE } from '../../shared/lookups';
import { Notifier } from '../../shared/notifier.service';
import { ActivityTimeline } from './activity-timeline';
import { CrmNav } from './crm-nav';
import { ActivityDialog, ActivityDialogData, NamedRef } from './crm-dialogs';

@Component({
  selector: 'app-activities-page',
  imports: [MatButtonModule, MatButtonToggleModule, MatPaginatorModule, MatProgressBarModule, CrmNav, ActivityTimeline],
  styleUrl: './crm.scss',
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <h1>CRM · Aktiviteler</h1>
          <div class="subtitle">Aramalar, toplantılar, e-postalar, notlar ve hatırlatmalar. Planlı işler tamamlanana kadar takipte kalır.</div>
        </div>
        @if (auth.canEdit()) {
          <button mat-flat-button type="button" (click)="edit(null)">Yeni aktivite</button>
        }
      </header>
      <app-crm-nav />

      @if (summary(); as s) {
        <div class="kpis">
          <div class="kpi" [class.warn]="s.overdueActivities > 0"><span class="n">{{ s.overdueActivities }}</span><span class="l">Geciken</span></div>
          <div class="kpi"><span class="n">{{ s.todayActivities }}</span><span class="l">Bugün</span></div>
          <div class="kpi"><span class="n">{{ s.myOpenActivities }}</span><span class="l">Bana ait açık</span></div>
        </div>
      }

      <div class="toolbar-row">
        <mat-button-toggle-group [value]="view()" (change)="view.set($event.value); reload(0)" hideSingleSelectionIndicator aria-label="Görünüm">
          <mat-button-toggle value="open">Planlananlar</mat-button-toggle>
          <mat-button-toggle value="overdue">Gecikenler</mat-button-toggle>
          <mat-button-toggle value="today">Bugün</mat-button-toggle>
          <mat-button-toggle value="upcoming">Yaklaşan</mat-button-toggle>
          <mat-button-toggle value="log">Tüm geçmiş</mat-button-toggle>
        </mat-button-toggle-group>
        <mat-button-toggle-group [value]="mine()" (change)="mine.set($event.value); reload(0)" hideSingleSelectionIndicator aria-label="Kapsam">
          <mat-button-toggle [value]="false">Herkes</mat-button-toggle>
          <mat-button-toggle [value]="true">Bana ait</mat-button-toggle>
        </mat-button-toggle-group>
      </div>

      <div class="table-card" style="padding: 16px">
        @if (loading()) {
          <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" />
        }
        <app-activity-timeline
          [items]="result()?.items ?? []"
          [canEdit]="auth.canEdit()"
          emptyText="Bu görünümde aktivite yok."
          (complete)="complete($event)"
          (edit)="edit($event)"
        />
        <mat-paginator
          [length]="result()?.totalCount ?? 0"
          [pageIndex]="pageIndex()"
          [pageSize]="pageSize()"
          [pageSizeOptions]="[20, 50, 100]"
          (page)="page($event)"
        />
      </div>
    </section>
  `,
})
export class ActivitiesPage {
  private readonly api = inject(CrmApi);
  private readonly clientsApi = inject(ClientsApi);
  private readonly dialog = inject(MatDialog);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);

  protected readonly result = signal<PagedResult<Activity> | null>(null);
  protected readonly summary = signal<CrmSummary | null>(null);
  protected readonly users = signal<AssignableUser[]>([]);
  protected readonly clients = signal<NamedRef[]>([]);
  protected readonly view = signal<ActivityView>('open');
  protected readonly mine = signal(false);
  protected readonly pageIndex = signal(0);
  protected readonly pageSize = signal(20);
  protected readonly loading = signal(false);

  constructor() {
    forkJoin({ users: this.api.users(), clients: this.clientsApi.list({ ...LOOKUP_PAGE, status: 'Active' }) }).subscribe({
      next: ({ users, clients }) => {
        this.users.set(users);
        this.clients.set(clients.items.map((c) => ({ id: c.id, name: c.name })));
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
    this.reload(0);
  }

  protected page(event: PageEvent): void {
    this.pageSize.set(event.pageSize);
    this.reload(event.pageIndex);
  }

  protected reload(pageIndex = this.pageIndex()): void {
    this.pageIndex.set(pageIndex);
    this.loading.set(true);
    forkJoin({
      list: this.api.activities({ page: pageIndex + 1, pageSize: this.pageSize(), view: this.view(), mine: this.mine() || null }),
      summary: this.api.summary(),
    }).subscribe({
      next: ({ list, summary }) => {
        this.result.set(list);
        this.summary.set(summary);
        this.loading.set(false);
      },
      error: (e: unknown) => {
        this.notifier.error(toApiError(e));
        this.loading.set(false);
      },
    });
  }

  protected complete(activity: Activity): void {
    this.api.completeActivity(activity.id).subscribe({
      next: () => this.reload(),
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  protected edit(activity: Activity | null): void {
    const data: ActivityDialogData = { activity, users: this.users(), clients: this.clients(), type: 'Task' };
    this.dialog
      .open(ActivityDialog, { data, width: '640px', maxWidth: '95vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe(() => {
        this.notifier.success('Aktivite kaydedildi.');
        this.reload();
      });
  }
}
