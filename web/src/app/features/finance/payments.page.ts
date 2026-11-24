import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatDialog } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatPaginatorModule, PageEvent } from '@angular/material/paginator';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatSelectModule } from '@angular/material/select';
import { MatTableModule } from '@angular/material/table';
import { RouterLink } from '@angular/router';
import { filter } from 'rxjs';
import { PagedResult } from '../../core/api/api-models';
import { toApiError } from '../../core/api/api-error';
import { FinanceApi, Payment, PaymentKind, formatAmount, paymentKindLabels } from '../../core/api/finance-api';
import { AuthService } from '../../core/auth/auth.service';
import { entries } from '../../shared/labels';
import { Notifier } from '../../shared/notifier.service';
import { PaymentDialog, PaymentDialogData } from './finance-dialogs';
import { FinanceNav } from './finance-nav';

@Component({
  selector: 'app-payments-page',
  imports: [DatePipe, RouterLink, MatTableModule, MatPaginatorModule, MatFormFieldModule, MatSelectModule, MatCheckboxModule, MatButtonModule, MatProgressBarModule, FinanceNav],
  styleUrls: ['../crm/crm.scss', './finance.scss'],
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <h1>Tahsilat ve ödemeler</h1>
          <div class="subtitle">Tahsilatlar makbuz numarası alır ve faturalara dağıtılabilir; dağıtılmayan kısım müşterinin avansı olarak carisinde görünür. Kayıtlar silinmez, iptal edilir.</div>
        </div>
        @if (auth.canEdit()) {
          <div class="actions">
            <button mat-stroked-button type="button" (click)="open('Transfer')">Virman</button>
            <button mat-stroked-button type="button" (click)="open('ClientRefund')">Müşteriye iade</button>
            <button mat-stroked-button type="button" (click)="open('SupplierPayment')">Ödeme ekle</button>
            <button mat-flat-button type="button" (click)="open('ClientCollection')">Tahsilat ekle</button>
          </div>
        }
      </header>
      <app-finance-nav />

      <div class="toolbar-row">
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Tür</mat-label>
          <mat-select [value]="kind()" (valueChange)="kind.set($event); reload(0)">
            <mat-option [value]="null">Tümü</mat-option>
            @for (k of kinds; track k.value) {
              <mat-option [value]="k.value">{{ k.label }}</mat-option>
            }
          </mat-select>
        </mat-form-field>
        <mat-checkbox [checked]="includeCancelled()" (change)="includeCancelled.set($event.checked); reload(0)">İptal edilenleri göster</mat-checkbox>
      </div>

      <div class="table-card">
        @if (loading()) {
          <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" />
        }
        <table mat-table [dataSource]="result()?.items ?? []">
          <ng-container matColumnDef="date">
            <th mat-header-cell *matHeaderCellDef>Tarih</th>
            <td mat-cell *matCellDef="let p">{{ p.date | date: 'dd.MM.yyyy' }}</td>
          </ng-container>
          <ng-container matColumnDef="kind">
            <th mat-header-cell *matHeaderCellDef>Tür / no</th>
            <td mat-cell *matCellDef="let p">
              <a [routerLink]="['/finance/payments', p.id]">{{ p.number ?? labels[asKind(p.kind)] }}</a>
              <div class="muted">{{ labels[asKind(p.kind)] }}</div>
              @if (p.status === 'Cancelled') {
                <span class="chip Cancelled">İptal</span>
              }
            </td>
          </ng-container>
          <ng-container matColumnDef="party">
            <th mat-header-cell *matHeaderCellDef>Karşı taraf</th>
            <td mat-cell *matCellDef="let p">
              {{ party(p) }}
              @if (p.description) {
                <div class="muted">{{ p.description }}</div>
              }
            </td>
          </ng-container>
          <ng-container matColumnDef="account">
            <th mat-header-cell *matHeaderCellDef>Hesap</th>
            <td mat-cell *matCellDef="let p">{{ p.accountName }}</td>
          </ng-container>
          <ng-container matColumnDef="amount">
            <th mat-header-cell *matHeaderCellDef class="num">Tutar</th>
            <td mat-cell *matCellDef="let p" class="num" [class.neg]="p.kind !== 'ClientCollection' && p.kind !== 'Transfer'">
              {{ p.kind === 'ClientCollection' ? '+' : p.kind === 'Transfer' ? '' : '−' }}{{ fmt(p.amount, p.currency) }}
              @if (p.unallocatedAmount > 0 && p.status === 'Active') {
                <div class="muted">dağıtılmamış {{ fmt(p.unallocatedAmount, p.currency) }}</div>
              }
            </td>
          </ng-container>
          <tr mat-header-row *matHeaderRowDef="columns"></tr>
          <tr mat-row *matRowDef="let row; columns: columns"></tr>
        </table>
        @if (result()?.totalCount === 0 && !loading()) {
          <p class="empty-state">Kayıt yok.</p>
        }
        <mat-paginator [length]="result()?.totalCount ?? 0" [pageIndex]="pageIndex()" [pageSize]="pageSize()" [pageSizeOptions]="[20, 50, 100]" (page)="page($event)" />
      </div>
    </section>
  `,
})
export class PaymentsPage {
  private readonly api = inject(FinanceApi);
  private readonly dialog = inject(MatDialog);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);

  protected readonly columns = ['date', 'kind', 'party', 'account', 'amount'];
  protected readonly labels = paymentKindLabels;
  protected readonly kinds = entries(paymentKindLabels);
  protected readonly result = signal<PagedResult<Payment> | null>(null);
  protected readonly kind = signal<PaymentKind | null>(null);
  protected readonly includeCancelled = signal(false);
  protected readonly pageIndex = signal(0);
  protected readonly pageSize = signal(20);
  protected readonly loading = signal(false);

  constructor() {
    this.reload(0);
  }

  protected asKind(kind: string): PaymentKind {
    return kind as PaymentKind;
  }

  protected fmt(amount: number, currency: string): string {
    return formatAmount(amount, currency);
  }

  protected party(p: Payment): string {
    if (p.kind === 'Transfer') return `${p.accountName ?? ''} → ${p.targetAccountName ?? ''}`;
    return p.clientName ?? p.supplierName ?? '—';
  }

  protected open(kind: PaymentKind): void {
    this.dialog
      .open(PaymentDialog, { data: { kind } satisfies PaymentDialogData, width: '680px', maxWidth: '95vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe((p) => {
        this.notifier.success(p.number ? `${p.number} kaydedildi.` : 'Kaydedildi.');
        this.reload(0);
      });
  }

  protected page(event: PageEvent): void {
    this.pageSize.set(event.pageSize);
    this.reload(event.pageIndex);
  }

  protected reload(pageIndex = this.pageIndex()): void {
    this.pageIndex.set(pageIndex);
    this.loading.set(true);
    this.api.payments({ page: pageIndex + 1, pageSize: this.pageSize(), kind: this.kind(), includeCancelled: this.includeCancelled() || null }).subscribe({
      next: (r) => {
        this.result.set(r);
        this.loading.set(false);
      },
      error: (e: unknown) => {
        this.notifier.error(toApiError(e));
        this.loading.set(false);
      },
    });
  }
}
