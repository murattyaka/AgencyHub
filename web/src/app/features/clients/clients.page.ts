import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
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
import { Client, ClientStatus } from '../../core/api/api-models';
import { toApiError } from '../../core/api/api-error';
import { CustomFieldDefinition } from '../../core/api/customization-api';
import { ClientsApi } from '../../core/api/resource-api';
import { AuthService } from '../../core/auth/auth.service';
import { confirm } from '../../shared/confirm-dialog';
import { clientStatusLabels, entries } from '../../shared/labels';
import { Notifier } from '../../shared/notifier.service';
import { PagedList } from '../../shared/paged-list';
import { pickOneOf, pickText } from '../../shared/view-state';
import { CustomFieldColumn, formatFieldValue } from '../customization/custom-field-column';
import { CustomFieldFilter, isKnownField } from '../customization/custom-field-filter';
import { SavedViews } from '../customization/saved-views';
import { ClientDialog } from './client-dialog';

const BASE_COLUMNS = ['name', 'contact', 'status', 'created', 'actions'];

@Component({
  selector: 'app-clients-page',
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
    SavedViews,
    CustomFieldFilter,
    CustomFieldColumn,
  ],
  template: `
    <section class="page">
      <header class="page-header">
        <h1>Müşteriler</h1>
        @if (auth.canEdit()) {
          <button mat-flat-button type="button" (click)="openDialog(null)">Yeni müşteri</button>
        }
      </header>

      <div class="toolbar-row">
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Ara</mat-label>
          <input matInput [value]="list.search()" (input)="list.setSearch($any($event.target).value)" maxlength="100" />
        </mat-form-field>
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Durum</mat-label>
          <mat-select [value]="list.filter()" (valueChange)="list.setFilter($event)">
            <mat-option [value]="null">Tümü</mat-option>
            @for (option of statuses; track option.value) {
              <mat-option [value]="option.value">{{ option.label }}</mat-option>
            }
          </mat-select>
        </mat-form-field>
        <app-custom-field-filter entityType="Client" [(fieldKey)]="fieldKey" [(fieldValue)]="fieldValue" (changed)="refresh()" (loaded)="fieldDefs.set($event)" />
        <app-custom-field-column entityType="Client" [defs]="fieldDefs()" [ids]="rowIds()" [(columnKey)]="columnKey" [(values)]="columnValues" />
        <app-saved-views page="clients" [state]="viewState()" (apply)="applyView($event)" />
      </div>

      <div class="table-card">
        @if (list.loading()) {
          <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" />
        }
        <table mat-table [dataSource]="list.result()?.items ?? []">
          <ng-container matColumnDef="name">
            <th mat-header-cell *matHeaderCellDef>Ad</th>
            <td mat-cell *matCellDef="let row"><a [routerLink]="['/clients', row.id]">{{ row.name }}</a></td>
          </ng-container>
          <ng-container matColumnDef="contact">
            <th mat-header-cell *matHeaderCellDef>İletişim</th>
            <td mat-cell *matCellDef="let row">
              {{ row.contactName ?? '—' }}
              @if (row.contactEmail) {
                <div class="muted">{{ row.contactEmail }}</div>
              }
            </td>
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
              <a mat-button [routerLink]="['/clients', row.id]">Müşteri kartı</a>
              <a mat-button [routerLink]="['/projects']" [queryParams]="{ clientId: row.id }">Projeler</a>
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
          <p class="empty-state">Henüz müşteri yok{{ list.search() ? ' veya aramayla eşleşen kayıt bulunamadı' : '' }}.</p>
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
export class ClientsPage {
  private readonly api = inject(ClientsApi);
  private readonly dialog = inject(MatDialog);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);

  protected readonly statuses = entries(clientStatusLabels);

  /** Custom field filter (özel alanla filtreleme); declared before `list`, whose loader reads them. */
  protected readonly fieldDefs = signal<CustomFieldDefinition[]>([]);
  protected readonly fieldKey = signal<string | null>(null);
  protected readonly fieldValue = signal('');

  protected readonly columnKey = signal<string | null>(null);
  protected readonly columnValues = signal<Record<string, string>>({});
  protected readonly rowIds = computed(() => (this.list.result()?.items ?? []).map((r) => r.id));
  protected readonly columnDef = computed(() => this.fieldDefs().find((d) => d.key === this.columnKey()) ?? null);
  protected readonly columns = computed(() => (this.columnKey() ? [...BASE_COLUMNS.slice(0, -1), 'custom', 'actions'] : BASE_COLUMNS));

  protected format(value: string | undefined): string {
    return formatFieldValue(this.columnDef(), value);
  }
  protected readonly list = new PagedList<Client, ClientStatus | null>(null, (state) =>
    this.api.list({
      search: state.search,
      status: state.filter,
      fieldKey: this.fieldKey(),
      fieldValue: this.fieldKey() ? this.fieldValue() : null,
      page: state.pageIndex + 1,
      pageSize: state.pageSize,
    }),
  );

  /** The filters a saved view stores. */
  protected readonly viewState = computed(() => ({
    search: this.list.search(),
    status: this.list.filter(),
    fieldKey: this.fieldKey(),
    fieldValue: this.fieldValue(),
  }));

  protected refresh(): void {
    this.list.pageIndex.set(0);
    this.list.reload();
  }

  /** A saved view replaces the filters; unknown values fall back to the defaults (null = the built-in view). */
  protected applyView(state: { search?: unknown; status?: unknown; fieldKey?: unknown; fieldValue?: unknown } | null): void {
    const key = isKnownField(this.fieldDefs(), state?.fieldKey) ? state.fieldKey : null;
    this.fieldKey.set(key);
    this.fieldValue.set(key ? pickText(state?.fieldValue, 200) : '');
    this.list.setSearch(pickText(state?.search, 100));
    this.list.setFilter(state?.status === null || state?.status === undefined ? null : pickOneOf(state.status, this.statuses.map((s) => s.value as ClientStatus), 'Active' as ClientStatus));
    this.refresh();
  }

  protected statusLabel(status: ClientStatus): string {
    return clientStatusLabels[status];
  }

  protected openDialog(client: Client | null): void {
    this.dialog
      .open(ClientDialog, { data: client, width: '560px', maxWidth: '95vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe((saved: Client) => {
        this.notifier.success(client ? `"${saved.name}" güncellendi.` : `"${saved.name}" eklendi.`);
        this.list.reload();
      });
  }

  protected remove(client: Client): void {
    confirm(this.dialog, {
      title: 'Müşteriyi sil',
      message: `"${client.name}" kalıcı olarak silinecek. Bu işlem geri alınamaz.`,
      confirmText: 'Sil',
    })
      .pipe(
        filter(Boolean),
        switchMap(() => this.api.delete(client.id)),
      )
      .subscribe({
        next: () => {
          this.notifier.success(`"${client.name}" silindi.`);
          this.list.reload();
        },
        error: (e: unknown) =>
          this.notifier.error(
            toApiError(e, {
              409: 'Bu müşterinin projeleri veya CRM kayıtları (fırsat, kişi, aktivite) var. Silmek yerine müşteriyi arşivleyin.',
            }),
          ),
      });
  }
}
