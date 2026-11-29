import { DatePipe } from '@angular/common';
import { Component, computed, inject, input, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatDialog } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatPaginatorModule } from '@angular/material/paginator';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatSelectModule } from '@angular/material/select';
import { MatTableModule } from '@angular/material/table';
import { RouterLink } from '@angular/router';
import { filter, switchMap } from 'rxjs';
import { Client, Project, ProjectStatus } from '../../core/api/api-models';
import { toApiError } from '../../core/api/api-error';
import { ClientsApi, ProjectsApi } from '../../core/api/resource-api';
import { AuthService } from '../../core/auth/auth.service';
import { confirm } from '../../shared/confirm-dialog';
import { entries, projectStatusLabels } from '../../shared/labels';
import { LOOKUP_PAGE, Lookup } from '../../shared/lookups';
import { Notifier } from '../../shared/notifier.service';
import { PagedList } from '../../shared/paged-list';
import { CustomFieldDefinition } from '../../core/api/customization-api';
import { CustomFieldColumn, formatFieldValue } from '../customization/custom-field-column';
import { CustomFieldFilter } from '../customization/custom-field-filter';
import { ProjectDialog, ProjectDialogData } from './project-dialog';

interface ProjectFilter {
  clientId: string | null;
  status: ProjectStatus | null;
}

const BASE_COLUMNS = ['name', 'client', 'status', 'created', 'actions'];

@Component({
  selector: 'app-projects-page',
  imports: [
    DatePipe,
    RouterLink,
    MatTableModule,
    MatPaginatorModule,
    MatFormFieldModule,
    MatInputModule,
    MatSelectModule,
    MatButtonModule,
    MatProgressBarModule,
    CustomFieldFilter,
    CustomFieldColumn,
  ],
  template: `
    <section class="page">
      <header class="page-header">
        <h1>Projeler</h1>
        @if (auth.canEdit()) {
          <button mat-flat-button type="button" (click)="openDialog(null)">Yeni proje</button>
        }
      </header>

      <div class="toolbar-row">
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Ara</mat-label>
          <input matInput [value]="list.search()" (input)="list.setSearch($any($event.target).value)" maxlength="100" />
        </mat-form-field>
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Müşteri</mat-label>
          <mat-select [value]="list.filter().clientId" (valueChange)="list.setFilter({ clientId: $event, status: list.filter().status })">
            <mat-option [value]="null">Tümü</mat-option>
            @for (client of clients.items(); track client.id) {
              <mat-option [value]="client.id">{{ client.name }}</mat-option>
            }
          </mat-select>
        </mat-form-field>
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Durum</mat-label>
          <mat-select [value]="list.filter().status" (valueChange)="list.setFilter({ clientId: list.filter().clientId, status: $event })">
            <mat-option [value]="null">Tümü</mat-option>
            @for (option of statuses; track option.value) {
              <mat-option [value]="option.value">{{ option.label }}</mat-option>
            }
          </mat-select>
        </mat-form-field>
        <app-custom-field-filter entityType="Project" [(fieldKey)]="fieldKey" [(fieldValue)]="fieldValue" (changed)="refresh()" (loaded)="fieldDefs.set($event)" />
        <app-custom-field-column entityType="Project" [defs]="fieldDefs()" [ids]="rowIds()" [(columnKey)]="columnKey" [(values)]="columnValues" />
      </div>

      <div class="table-card">
        @if (list.loading()) {
          <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" />
        }
        <table mat-table [dataSource]="list.result()?.items ?? []">
          <ng-container matColumnDef="name">
            <th mat-header-cell *matHeaderCellDef>Proje</th>
            <td mat-cell *matCellDef="let row">
              {{ row.name }}
              @if (row.description) {
                <div class="muted">{{ row.description }}</div>
              }
            </td>
          </ng-container>
          <ng-container matColumnDef="client">
            <th mat-header-cell *matHeaderCellDef>Müşteri</th>
            <td mat-cell *matCellDef="let row">{{ clients.nameOf(row.clientId) }}</td>
          </ng-container>
          <ng-container matColumnDef="status">
            <th mat-header-cell *matHeaderCellDef>Durum</th>
            <td mat-cell *matCellDef="let row">
              <span class="status-chip" [class.inactive]="row.status !== 'Active'">{{ statusLabel(row.status) }}</span>
            </td>
          </ng-container>
          <ng-container matColumnDef="created">
            <th mat-header-cell *matHeaderCellDef>Oluşturma</th>
            <td mat-cell *matCellDef="let row">{{ row.createdAtUtc | date: 'mediumDate' }}</td>
          </ng-container>
          <ng-container matColumnDef="custom">
            <th mat-header-cell *matHeaderCellDef>{{ columnDef()?.label }}</th>
            <td mat-cell *matCellDef="let row">{{ format(columnValues()[row.id]) }}</td>
          </ng-container>
          <ng-container matColumnDef="actions">
            <th mat-header-cell *matHeaderCellDef><span class="cdk-visually-hidden">İşlemler</span></th>
            <td mat-cell *matCellDef="let row" class="actions-cell">
              <a mat-button [routerLink]="['/websites']" [queryParams]="{ projectId: row.id }">Siteler</a>
              @if (auth.canEdit()) {
                <button mat-button type="button" (click)="openDialog(row)">Düzenle</button>
              }
              @if (auth.canAdmin()) {
                <button mat-button type="button" (click)="remove(row)">Sil</button>
              }
            </td>
          </ng-container>

          <tr mat-header-row *matHeaderRowDef="columns()"></tr>
          <tr mat-row *matRowDef="let row; columns: columns()"></tr>
        </table>

        @if (list.result()?.totalCount === 0 && !list.loading()) {
          <p class="empty-state">Bu kriterlere uyan proje yok.</p>
        }

        <mat-paginator
          [length]="list.result()?.totalCount ?? 0"
          [pageIndex]="list.pageIndex()"
          [pageSize]="list.pageSize()"
          [pageSizeOptions]="[10, 20, 50, 100]"
          (page)="list.page($event)"
        />
      </div>
    </section>
  `,
})
export class ProjectsPage {
  private readonly api = inject(ProjectsApi);
  private readonly clientsApi = inject(ClientsApi);
  private readonly dialog = inject(MatDialog);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);

  /** Pre-selects a client when navigated from the clients page (?clientId=...). */
  readonly clientId = input<string>();

  protected readonly statuses = entries(projectStatusLabels);
  protected readonly columnKey = signal<string | null>(null);
  protected readonly columnValues = signal<Record<string, string>>({});
  protected readonly rowIds = computed(() => (this.list.result()?.items ?? []).map((r) => r.id));
  protected readonly columnDef = computed(() => this.fieldDefs().find((d) => d.key === this.columnKey()) ?? null);
  protected readonly columns = computed(() => (this.columnKey() ? [...BASE_COLUMNS.slice(0, -1), 'custom', 'actions'] : BASE_COLUMNS));

  protected format(value: string | undefined): string {
    return formatFieldValue(this.columnDef(), value);
  }
  protected readonly clients = new Lookup<Client>(() => this.clientsApi.list(LOOKUP_PAGE));
  protected readonly fieldDefs = signal<CustomFieldDefinition[]>([]);
  protected readonly fieldKey = signal<string | null>(null);
  protected readonly fieldValue = signal('');
  protected readonly list = new PagedList<Project, ProjectFilter>({ clientId: null, status: null }, (state) =>
    this.api.list({
      search: state.search,
      clientId: state.filter.clientId,
      status: state.filter.status,
      fieldKey: this.fieldKey(),
      fieldValue: this.fieldKey() ? this.fieldValue() : null,
      page: state.pageIndex + 1,
      pageSize: state.pageSize,
    }),
  );

  ngOnInit(): void {
    const clientId = this.clientId();
    if (clientId) {
      this.list.setFilter({ clientId, status: null });
    }
  }

  protected refresh(): void {
    this.list.pageIndex.set(0);
    this.list.reload();
  }

  protected statusLabel(status: ProjectStatus): string {
    return projectStatusLabels[status];
  }

  protected openDialog(project: Project | null): void {
    const data: ProjectDialogData = { project, clients: this.clients.items(), defaultClientId: this.list.filter().clientId };
    this.dialog
      .open(ProjectDialog, { data, width: '560px', maxWidth: '95vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe((saved: Project) => {
        this.notifier.success(project ? `"${saved.name}" güncellendi.` : `"${saved.name}" eklendi.`);
        this.list.reload();
      });
  }

  protected remove(project: Project): void {
    confirm(this.dialog, {
      title: 'Projeyi sil',
      message: `"${project.name}" kalıcı olarak silinecek. Bu işlem geri alınamaz.`,
      confirmText: 'Sil',
    })
      .pipe(
        filter(Boolean),
        switchMap(() => this.api.delete(project.id)),
      )
      .subscribe({
        next: () => {
          this.notifier.success(`"${project.name}" silindi.`);
          this.list.reload();
        },
        error: (e: unknown) =>
          this.notifier.error(
            toApiError(e, { 409: 'Bu projeye bağlı web siteleri var. Önce siteleri silin ya da projeyi arşivleyin.' }),
          ),
      });
  }
}
