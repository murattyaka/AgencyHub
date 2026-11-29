import { DatePipe, DecimalPipe } from '@angular/common';
import { Component, computed, inject, input, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatButtonToggleModule } from '@angular/material/button-toggle';
import { MatDialog } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatSelectModule } from '@angular/material/select';
import { Router } from '@angular/router';
import { forkJoin } from 'rxjs';
import { Website } from '../../core/api/api-models';
import { toApiError } from '../../core/api/api-error';
import { LOOKUP_PAGE } from '../../shared/lookups';
import { WebsitesApi } from '../../core/api/resource-api';
import {
  Assignee,
  TaskItem,
  TaskStatus,
  TaskSummary,
  TasksApi,
  taskPriorityLabels,
  taskStatusLabels,
  taskTypeLabels,
} from '../../core/api/work-api';
import { AuthService } from '../../core/auth/auth.service';
import { Notifier } from '../../shared/notifier.service';
import { TaskDialog, TaskDialogData, TaskDialogResult } from './task-dialog';
import { CustomFieldFilter, isKnownField } from '../customization/custom-field-filter';
import { CustomFieldColumn, formatFieldValue } from '../customization/custom-field-column';
import { SavedViews } from '../customization/saved-views';
import { CustomFieldDefinition } from '../../core/api/customization-api';
import { pickText } from '../../shared/view-state';

interface Filters {
  scope: 'all' | 'mine' | 'overdue';
  assigneeId: string | null;
  websiteId: string | null;
  showClosed: boolean;
  search: string;
  fieldKey: string | null;
  fieldValue: string;
}

const OPEN_COLUMNS: TaskStatus[] = ['Todo', 'InProgress', 'Review'];

@Component({
  selector: 'app-tasks-page',
  imports: [
    DatePipe,
    DecimalPipe,
    MatButtonModule,
    MatButtonToggleModule,
    MatFormFieldModule,
    MatInputModule,
    MatSelectModule,
    MatProgressBarModule,
    SavedViews,
    CustomFieldFilter,
    CustomFieldColumn,
  ],
  styles: `
    .kpis {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(140px, 1fr));
      gap: 12px;
      margin-bottom: 16px;
    }
    .kpi {
      padding: 14px 16px;
      border-radius: 12px;
      border: 1px solid var(--ah-border, rgba(127, 127, 127, 0.25));
    }
    .kpi .n {
      font-size: 1.6rem;
      font-weight: 600;
      display: block;
    }
    .kpi .l {
      color: var(--ah-muted);
      font-size: 0.85rem;
    }
    .kpi.warn .n {
      color: var(--ah-danger, #c62828);
    }
    .toolbar-row {
      display: flex;
      flex-wrap: wrap;
      gap: 12px;
      align-items: center;
      margin-bottom: 12px;
    }
    .board {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(260px, 1fr));
      gap: 12px;
      align-items: start;
    }
    .column {
      border-radius: 12px;
      padding: 10px;
      background: var(--ah-surface-2, rgba(127, 127, 127, 0.07));
      min-height: 120px;
    }
    .column h2 {
      font-size: 0.9rem;
      margin: 4px 4px 10px;
      display: flex;
      justify-content: space-between;
    }
    .card {
      display: block;
      width: 100%;
      text-align: left;
      font: inherit;
      color: inherit;
      cursor: pointer;
      border: 1px solid var(--ah-border, rgba(127, 127, 127, 0.25));
      background: var(--ah-surface, var(--mat-sys-surface, #fff));
      border-radius: 10px;
      padding: 10px 12px;
      margin-bottom: 8px;
    }
    .card:hover,
    .card:focus-visible {
      border-color: var(--ah-primary, #2457e6);
    }
    .card .title {
      font-weight: 600;
      margin-bottom: 6px;
    }
    .card .meta {
      display: flex;
      flex-wrap: wrap;
      gap: 6px;
      font-size: 0.78rem;
      color: var(--ah-muted);
    }
    .chip {
      padding: 1px 8px;
      border-radius: 999px;
      background: var(--ah-surface-2, rgba(127, 127, 127, 0.12));
    }
    .chip.Urgent {
      background: rgba(198, 40, 40, 0.15);
      color: #c62828;
    }
    .chip.High {
      background: rgba(239, 108, 0, 0.15);
      color: #b45309;
    }
    .overdue {
      color: var(--ah-danger, #c62828);
      font-weight: 600;
    }
    .closed .card {
      opacity: 0.75;
    }
    h2.section {
      font-size: 1.05rem;
      margin: 24px 0 8px;
    }
    table.costs {
      width: 100%;
      border-collapse: collapse;
    }
    table.costs th,
    table.costs td {
      text-align: left;
      padding: 8px;
      border-bottom: 1px solid var(--ah-border, rgba(127, 127, 127, 0.2));
    }
    table.costs td.num,
    table.costs th.num {
      text-align: right;
    }
  `,
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <h1>Görevler ve iyileştirmeler</h1>
          <div class="subtitle">Geliştirme, hata ve bakım işlerini sitelerle ilişkilendirerek takip edin. Aksiyon Merkezi'ndeki bulgular tek tıkla göreve dönüştürülebilir.</div>
        </div>
        @if (auth.canEdit()) {
          <button mat-flat-button type="button" (click)="open(null)">Yeni görev</button>
        }
      </header>

      @if (summary(); as s) {
        <div class="kpis">
          <div class="kpi"><span class="n">{{ s.todo }}</span><span class="l">Yapılacak</span></div>
          <div class="kpi"><span class="n">{{ s.inProgress }}</span><span class="l">Devam ediyor</span></div>
          <div class="kpi"><span class="n">{{ s.review }}</span><span class="l">İncelemede</span></div>
          <div class="kpi" [class.warn]="s.overdue > 0"><span class="n">{{ s.overdue }}</span><span class="l">Geciken</span></div>
          <div class="kpi"><span class="n">{{ s.dueThisWeek }}</span><span class="l">Bu hafta bitecek</span></div>
          <div class="kpi"><span class="n">{{ s.assignedToMeOpen }}</span><span class="l">Bana atanan</span></div>
        </div>
      }

      <div class="toolbar-row">
        <mat-button-toggle-group [value]="filters().scope" (change)="setFilter({ scope: $event.value })" hideSingleSelectionIndicator aria-label="Kapsam">
          <mat-button-toggle value="all">Tümü</mat-button-toggle>
          <mat-button-toggle value="mine">Bana atananlar</mat-button-toggle>
          <mat-button-toggle value="overdue">Gecikenler</mat-button-toggle>
        </mat-button-toggle-group>
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Sorumlu</mat-label>
          <mat-select [value]="filters().assigneeId" (valueChange)="setFilter({ assigneeId: $event })" [disabled]="filters().scope === 'mine'">
            <mat-option [value]="null">Herkes</mat-option>
            @for (a of assignees(); track a.userId) {
              <mat-option [value]="a.userId">{{ a.displayName }}</mat-option>
            }
          </mat-select>
        </mat-form-field>
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Web sitesi</mat-label>
          <mat-select [value]="filters().websiteId" (valueChange)="setFilter({ websiteId: $event })">
            <mat-option [value]="null">Tümü</mat-option>
            @for (w of websites(); track w.id) {
              <mat-option [value]="w.id">{{ w.name }}</mat-option>
            }
          </mat-select>
        </mat-form-field>
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Ara</mat-label>
          <input matInput [value]="filters().search" (change)="setFilter({ search: $any($event.target).value })" maxlength="100" />
        </mat-form-field>
        <mat-button-toggle-group [value]="filters().showClosed" (change)="setFilter({ showClosed: $event.value })" hideSingleSelectionIndicator aria-label="Kapananlar">
          <mat-button-toggle [value]="false">Açık işler</mat-button-toggle>
          <mat-button-toggle [value]="true">Kapananlar dahil</mat-button-toggle>
        </mat-button-toggle-group>
        <app-custom-field-filter
          entityType="Task"
          [fieldKey]="filters().fieldKey"
          [fieldValue]="filters().fieldValue"
          (fieldKeyChange)="patch({ fieldKey: $event })"
          (fieldValueChange)="patch({ fieldValue: $event })"
          (changed)="reload()"
          (loaded)="fieldDefs.set($event)"
        />
        <app-custom-field-column
          entityType="Task"
          [defs]="fieldDefs()"
          [ids]="itemIds()"
          [(columnKey)]="columnKey"
          [(values)]="columnValues"
        />
        <app-saved-views page="tasks" [state]="filters()" (apply)="applyView($event)" />
      </div>

      @if (loading()) {
        <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" />
      }

      <div class="board">
        @for (column of columns(); track column) {
          <div class="column" [class.closed]="column === 'Done' || column === 'Cancelled'">
            <h2>
              <span>{{ statusLabels[column] }}</span><span class="muted">{{ byStatus().get(column)?.length ?? 0 }}</span>
            </h2>
            @for (t of byStatus().get(column) ?? []; track t.id) {
              <button type="button" class="card" (click)="open(t.id)">
                <div class="title">{{ t.title }}</div>
                <div class="meta">
                  <span class="chip" [class]="'chip ' + t.priority">{{ priorityLabels[t.priority] }}</span>
                  <span class="chip">{{ typeLabels[t.type] }}</span>
                  @if (t.websiteName) {
                    <span>{{ t.websiteName }}</span>
                  }
                </div>
                <div class="meta" style="margin-top: 6px">
                  <span>{{ t.assigneeName ?? 'Atanmamış' }}</span>
                  @if (t.dueDate) {
                    <span [class.overdue]="t.isOverdue">· {{ t.dueDate | date: 'dd.MM.yyyy' }}{{ t.isOverdue ? ' (gecikti)' : '' }}</span>
                  }
                </div>
                @if (columnKey(); as key) {
                  <div class="meta" style="margin-top: 6px">
                    <span>{{ columnLabel() }}: {{ formatValue(columnValues()[t.id]) }}</span>
                  </div>
                }
              </button>
            } @empty {
              <p class="muted" style="margin: 8px">Görev yok.</p>
            }
          </div>
        }
      </div>
      @if ((total() ?? 0) > items().length) {
        <p class="muted">İlk {{ items().length }} görev gösteriliyor (toplam {{ total() }}). Filtreleri daraltın.</p>
      }

      @if ((summary()?.projects?.length ?? 0) > 0) {
        <h2 class="section">Proje bazında bakım ve maliyet</h2>
        <div class="table-card">
          <table class="costs">
            <thead>
              <tr><th>Proje</th><th class="num">Açık görev</th><th class="num">Harcanan saat</th><th class="num">Toplam maliyet</th></tr>
            </thead>
            <tbody>
              @for (p of summary()!.projects; track p.projectId) {
                <tr>
                  <td>{{ p.projectName }}</td>
                  <td class="num">{{ p.openItems }}</td>
                  <td class="num">{{ p.spentHours | number: '1.0-2' }}</td>
                  <td class="num">{{ p.totalCost | number: '1.0-2' }} ₺</td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      }
    </section>
  `,
})
export class TasksPage {
  private readonly api = inject(TasksApi);
  private readonly dialog = inject(MatDialog);
  private readonly notifier = inject(Notifier);
  private readonly router = inject(Router);
  protected readonly auth = inject(AuthService);

  /** ?open=<id> (e.g. from an assignment e-mail) opens that task. */
  readonly openId = input<string | undefined>(undefined, { alias: 'open' });

  protected readonly statusLabels = taskStatusLabels;
  protected readonly priorityLabels = taskPriorityLabels;
  protected readonly typeLabels = taskTypeLabels;

  protected readonly filters = signal<Filters>({ scope: 'all', assigneeId: null, websiteId: null, showClosed: false, search: '', fieldKey: null, fieldValue: '' });
  protected readonly fieldDefs = signal<CustomFieldDefinition[]>([]);
  protected readonly items = signal<TaskItem[]>([]);
  protected readonly itemIds = computed(() => this.items().map((t) => t.id));
  protected readonly columnKey = signal<string | null>(null);
  protected readonly columnValues = signal<Record<string, string>>({});
  protected readonly columnLabel = computed(() => this.fieldDefs().find((d) => d.key === this.columnKey())?.label ?? '');
  protected readonly total = signal<number | null>(null);
  protected readonly summary = signal<TaskSummary | null>(null);
  protected readonly assignees = signal<Assignee[]>([]);
  protected readonly websites = signal<Website[]>([]);
  protected readonly loading = signal(false);

  protected readonly columns = computed<TaskStatus[]>(() =>
    this.filters().showClosed ? [...OPEN_COLUMNS, 'Done', 'Cancelled'] : OPEN_COLUMNS,
  );
  protected readonly byStatus = computed(() => {
    const map = new Map<TaskStatus, TaskItem[]>();
    for (const item of this.items()) {
      map.set(item.status, [...(map.get(item.status) ?? []), item]);
    }
    return map;
  });

  constructor() {
    forkJoin({ assignees: this.api.assignees(), websites: inject(WebsitesApi).list(LOOKUP_PAGE) }).subscribe({
      next: ({ assignees, websites }) => {
        this.assignees.set(assignees);
        this.websites.set(websites.items);
        const id = this.openId();
        if (id) {
          this.open(id);
        }
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
    this.reload();
  }

  protected formatValue(value: string | undefined): string {
    return formatFieldValue(this.fieldDefs().find((d) => d.key === this.columnKey()) ?? null, value);
  }

  /** A saved view replaces all filters; "Varsayılan" (null) goes back to the defaults. Unknown keys are ignored. */
  protected applyView(state: Filters | null): void {
    const defaults: Filters = { scope: 'all', assigneeId: null, websiteId: null, showClosed: false, search: '', fieldKey: null, fieldValue: '' };
    const s = state ?? defaults;
    this.filters.set({
      scope: s.scope === 'mine' || s.scope === 'overdue' ? s.scope : 'all',
      assigneeId: typeof s.assigneeId === 'string' ? s.assigneeId : null,
      websiteId: typeof s.websiteId === 'string' ? s.websiteId : null,
      showClosed: s.showClosed === true,
      search: typeof s.search === 'string' ? s.search.slice(0, 100) : '',
      fieldKey: isKnownField(this.fieldDefs(), s.fieldKey) ? s.fieldKey : null,
      fieldValue: isKnownField(this.fieldDefs(), s.fieldKey) ? pickText(s.fieldValue, 200) : '',
    });
    this.reload();
  }

  /** Updates filters without reloading (the custom field filter reloads on changed). */
  protected patch(change: Partial<Filters>): void {
    this.filters.update((f) => ({ ...f, ...change }));
  }

  protected setFilter(change: Partial<Filters>): void {
    this.filters.update((f) => ({ ...f, ...change }));
    this.reload();
  }

  protected open(taskId: string | null): void {
    const data: TaskDialogData = {
      taskId,
      websites: this.websites(),
      assignees: this.assignees(),
      canEdit: this.auth.canEdit(),
      canDelete: this.auth.canAdmin(),
    };
    this.dialog
      .open<TaskDialog, TaskDialogData, TaskDialogResult>(TaskDialog, { data, width: '760px', maxWidth: '95vw' })
      .afterClosed()
      .subscribe((result) => {
        if (this.openId()) {
          void this.router.navigate([], { queryParams: { open: null }, queryParamsHandling: 'merge', replaceUrl: true });
        }
        if (result === 'saved') {
          this.notifier.success('Görev kaydedildi.');
          this.reload();
        } else if (result === 'deleted') {
          this.notifier.success('Görev silindi.');
          this.reload();
        }
      });
  }

  protected reload(): void {
    const f = this.filters();
    this.loading.set(true);
    forkJoin({
      list: this.api.list({
        page: 1,
        pageSize: 100,
        mine: f.scope === 'mine' || null,
        overdue: f.scope === 'overdue' || null,
        assigneeId: f.scope === 'mine' ? null : f.assigneeId,
        websiteId: f.websiteId,
        includeClosed: f.showClosed || null,
        search: f.search || null,
        fieldKey: f.fieldKey,
        fieldValue: f.fieldKey ? f.fieldValue : null,
      }),
      summary: this.api.summary(),
    }).subscribe({
      next: ({ list, summary }) => {
        this.items.set(list.items);
        this.total.set(list.totalCount);
        this.summary.set(summary);
        this.loading.set(false);
      },
      error: (e: unknown) => {
        this.notifier.error(toApiError(e));
        this.loading.set(false);
      },
    });
  }
}
