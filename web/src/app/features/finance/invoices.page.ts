import { DatePipe } from '@angular/common';
import { Component, effect, inject, input, signal, untracked } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatPaginatorModule, PageEvent } from '@angular/material/paginator';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatSelectModule } from '@angular/material/select';
import { MatTableModule } from '@angular/material/table';
import { RouterLink } from '@angular/router';
import { PagedResult } from '../../core/api/api-models';
import { toApiError } from '../../core/api/api-error';
import { FinanceApi, InvoiceListItem, InvoiceStatus, eDocumentStatusLabels, formatAmount, invoiceStatusLabels, invoiceStatusText, isInvoicePaid } from '../../core/api/finance-api';
import { AuthService } from '../../core/auth/auth.service';
import { entries } from '../../shared/labels';
import { Notifier } from '../../shared/notifier.service';
import { FinanceNav } from './finance-nav';

@Component({
  selector: 'app-invoices-page',
  imports: [DatePipe, RouterLink, MatTableModule, MatPaginatorModule, MatFormFieldModule, MatInputModule, MatSelectModule, MatCheckboxModule, MatButtonModule, MatProgressBarModule, FinanceNav],
  styleUrls: ['../crm/crm.scss', './finance.scss'],
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <h1>Faturalar</h1>
          <div class="subtitle">Taslak düzenlenir; kesilen fatura sıradaki numarayı alır ve artık silinmez, yalnızca iptal veya iade edilir. e-Fatura/e-Arşiv gönderimi fatura sayfasından yapılır (entegratör seçilene kadar simülatör).</div>
        </div>
        @if (auth.canEdit()) {
          <a mat-flat-button routerLink="/finance/invoices/new">Yeni fatura</a>
        }
      </header>
      <app-finance-nav />

      <div class="toolbar-row">
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Ara (numara, unvan)</mat-label>
          <input matInput [value]="search()" (change)="search.set($any($event.target).value); reload(0)" maxlength="100" />
        </mat-form-field>
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Durum</mat-label>
          <mat-select [value]="status()" (valueChange)="status.set($event); reload(0)">
            <mat-option [value]="null">Tümü</mat-option>
            @for (o of statuses; track o.value) {
              <mat-option [value]="o.value">{{ o.label }}</mat-option>
            }
          </mat-select>
        </mat-form-field>
        <mat-checkbox [checked]="openOnly()" (change)="openOnly.set($event.checked); reload(0)">Açık bakiyeli</mat-checkbox>
        <mat-checkbox [checked]="overdueOnly()" (change)="overdueOnly.set($event.checked); reload(0)">Vadesi geçmiş</mat-checkbox>
      </div>

      <div class="table-card">
        @if (loading()) {
          <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" />
        }
        <table mat-table [dataSource]="result()?.items ?? []">
          <ng-container matColumnDef="number">
            <th mat-header-cell *matHeaderCellDef>No</th>
            <td mat-cell *matCellDef="let i">
              <a [routerLink]="['/finance/invoices', i.id]">{{ i.number ?? 'Taslak' }}</a>
              @if (i.kind === 'Return') {
                <div><span class="chip Return">İade</span></div>
              }
              @if (i.eDocumentStatus) {
                <div class="muted" [title]="eLabel(i)">{{ i.officialNumber ?? 'e-belge' }} · {{ eLabel(i) }}</div>
              }
            </td>
          </ng-container>
          <ng-container matColumnDef="party">
            <th mat-header-cell *matHeaderCellDef>Müşteri</th>
            <td mat-cell *matCellDef="let i">
              <strong>{{ i.billingName }}</strong>
              @if (i.clientName && i.clientName !== i.billingName) {
                <div class="muted">{{ i.clientName }}</div>
              }
            </td>
          </ng-container>
          <ng-container matColumnDef="status">
            <th mat-header-cell *matHeaderCellDef>Durum</th>
            <td mat-cell *matCellDef="let i">
              <span [class]="'chip ' + (paid(i) ? 'Paid' : i.status)">{{ statusText(i) }}</span>
              @if (i.isOverdue) {
                <div class="overdue">{{ i.daysOverdue }} gün gecikti</div>
              }
            </td>
          </ng-container>
          <ng-container matColumnDef="dates">
            <th mat-header-cell *matHeaderCellDef>Tarih / vade</th>
            <td mat-cell *matCellDef="let i">{{ i.issueDate | date: 'dd.MM.yyyy' }}<div class="muted">{{ i.dueDate | date: 'dd.MM.yyyy' }}</div></td>
          </ng-container>
          <ng-container matColumnDef="total">
            <th mat-header-cell *matHeaderCellDef class="num">Tutar</th>
            <td mat-cell *matCellDef="let i" class="num">{{ fmt(i.grandTotal, i.currency) }}<div class="muted">KDV hariç {{ fmt(i.netTotal, i.currency) }}</div></td>
          </ng-container>
          <ng-container matColumnDef="open">
            <th mat-header-cell *matHeaderCellDef class="num">Açık</th>
            <td mat-cell *matCellDef="let i" class="num" [class.neg]="i.isOverdue">{{ i.openAmount > 0 ? fmt(i.openAmount, i.currency) : '' }}</td>
          </ng-container>
          <tr mat-header-row *matHeaderRowDef="columns"></tr>
          <tr mat-row *matRowDef="let row; columns: columns"></tr>
        </table>
        @if (result()?.totalCount === 0 && !loading()) {
          <p class="empty-state">Fatura bulunamadı.</p>
        }
        <mat-paginator [length]="result()?.totalCount ?? 0" [pageIndex]="pageIndex()" [pageSize]="pageSize()" [pageSizeOptions]="[20, 50, 100]" (page)="page($event)" />
      </div>
    </section>
  `,
})
export class InvoicesPage {
  private readonly api = inject(FinanceApi);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);

  /** ?overdue=true from the overview card. */
  readonly overdue = input<string | undefined>(undefined);

  protected readonly columns = ['number', 'party', 'status', 'dates', 'total', 'open'];
  protected readonly labels = invoiceStatusLabels;
  protected readonly statuses = entries(invoiceStatusLabels);
  protected readonly result = signal<PagedResult<InvoiceListItem> | null>(null);
  protected readonly search = signal('');
  protected readonly status = signal<InvoiceStatus | null>(null);
  protected readonly openOnly = signal(false);
  protected readonly overdueOnly = signal(false);
  protected readonly pageIndex = signal(0);
  protected readonly pageSize = signal(20);
  protected readonly loading = signal(false);

  constructor() {
    effect(() => {
      const overdue = this.overdue() === 'true';
      untracked(() => {
        this.overdueOnly.set(overdue);
        this.reload(0);
      });
    });
  }

  protected fmt(amount: number, currency: string): string {
    return formatAmount(amount, currency);
  }

  protected eLabel(i: InvoiceListItem): string {
    return i.eDocumentStatus ? eDocumentStatusLabels[i.eDocumentStatus] : '';
  }

  protected readonly statusText = invoiceStatusText;
  protected readonly paid = isInvoicePaid;

  protected page(event: PageEvent): void {
    this.pageSize.set(event.pageSize);
    this.reload(event.pageIndex);
  }

  protected reload(pageIndex = this.pageIndex()): void {
    this.pageIndex.set(pageIndex);
    this.loading.set(true);
    this.api
      .invoices({
        page: pageIndex + 1,
        pageSize: this.pageSize(),
        status: this.status(),
        openOnly: this.openOnly() || null,
        overdueOnly: this.overdueOnly() || null,
        search: this.search() || null,
      })
      .subscribe({
        next: (r) => {
          this.result.set(r);
          this.loading.set(false);
        },
        error: (e: unknown) => {
          this.notifier.error(toApiError(e, { 403: 'Finans verilerini görmek için düzenleyici yetkisi gerekir.' }));
          this.loading.set(false);
        },
      });
  }
}
