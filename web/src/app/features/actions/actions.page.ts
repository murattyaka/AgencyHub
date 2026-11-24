import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { MatButtonToggleModule } from '@angular/material/button-toggle';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatPaginatorModule } from '@angular/material/paginator';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatSelectModule } from '@angular/material/select';
import { Observable, catchError, of } from 'rxjs';
import { ActionItem, ActionStatus, ActionSummary, FindingSeverity, Website } from '../../core/api/api-models';
import { toApiError } from '../../core/api/api-error';
import { ActionsApi } from '../../core/api/monitoring-api';
import { WebsitesApi } from '../../core/api/resource-api';
import { AuthService } from '../../core/auth/auth.service';
import { TasksApi } from '../../core/api/work-api';
import { Router } from '@angular/router';
import { MatButtonModule } from '@angular/material/button';
import { actionStatusLabels, entries, findingSourceLabels, severityLabels } from '../../shared/labels';
import { LOOKUP_PAGE, Lookup } from '../../shared/lookups';
import { Notifier } from '../../shared/notifier.service';
import { PagedList } from '../../shared/paged-list';
import { TimeAgoPipe } from '../../shared/time-ago';

interface ActionFilter {
  view: 'open' | 'all';
  severity: FindingSeverity | null;
  websiteId: string | null;
}

/** Statuses a user may set by hand. "Resolved" by the system happens through re-analysis. */
const EDITABLE_STATUSES: ActionStatus[] = ['Open', 'InProgress', 'Resolved', 'Dismissed'];

@Component({
  selector: 'app-actions-page',
  imports: [DatePipe, MatButtonModule, MatButtonToggleModule, MatFormFieldModule, MatSelectModule, MatPaginatorModule, MatProgressBarModule, TimeAgoPipe],
  templateUrl: './actions.page.html',
  styleUrl: './actions.page.scss',
})
export class ActionsPage {
  private readonly api = inject(ActionsApi);
  private readonly notifier = inject(Notifier);
  private readonly tasks = inject(TasksApi);
  private readonly router = inject(Router);
  protected readonly auth = inject(AuthService);

  protected readonly summary = signal<ActionSummary | null>(null);
  protected readonly severities = entries(severityLabels);
  protected readonly severityLabels = severityLabels;
  protected readonly statusLabels = actionStatusLabels;
  protected readonly editableStatuses = EDITABLE_STATUSES.map((value) => ({ value, label: actionStatusLabels[value] }));
  protected readonly websites = new Lookup<Website>(() => inject(WebsitesApi).list(LOOKUP_PAGE));

  protected readonly list = new PagedList<ActionItem, ActionFilter>({ view: 'open', severity: null, websiteId: null }, (state) =>
    this.api.list({
      onlyOpen: state.filter.view === 'open',
      severity: state.filter.severity,
      websiteId: state.filter.websiteId,
      page: state.pageIndex + 1,
      pageSize: state.pageSize,
    }),
  );

  constructor() {
    this.loadSummary();
  }

  protected sourceLabel(source: string): string {
    return findingSourceLabels[source] ?? source;
  }

  protected setFilter(change: Partial<ActionFilter>): void {
    this.list.setFilter({ ...this.list.filter(), ...change });
  }

  protected changeStatus(action: ActionItem, status: ActionStatus): void {
    if (status === action.status) {
      return;
    }

    this.api.changeStatus(action.id, status).subscribe({
      next: () => {
        this.notifier.success(`"${action.title}" → ${actionStatusLabels[status]}`);
        this.list.reload();
        this.loadSummary();
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  protected toTask(action: ActionItem): void {
    this.tasks.createFromAction(action.id).subscribe({
      next: (task) => {
        this.notifier.success(`"${action.title}" göreve dönüştürüldü.`);
        void this.router.navigate(['/tasks'], { queryParams: { open: task.id } });
      },
      error: (e: unknown) => this.notifier.error(toApiError(e, { 409: 'Bu aksiyon için açık bir görev zaten var (Görevler sayfası).' })),
    });
  }

  private loadSummary(): void {
    (this.api.summary() as Observable<ActionSummary | null>).pipe(catchError(() => of(null))).subscribe((s) => this.summary.set(s));
  }
}
