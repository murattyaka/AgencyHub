import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatDialog } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatPaginatorModule, PageEvent } from '@angular/material/paginator';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatSelectModule } from '@angular/material/select';
import { MatTableModule } from '@angular/material/table';
import { filter, switchMap } from 'rxjs';
import { PagedResult } from '../../core/api/api-models';
import { toApiError } from '../../core/api/api-error';
import { Expense, ExpenseCategory, FinanceApi, formatAmount } from '../../core/api/finance-api';
import { AuthService } from '../../core/auth/auth.service';
import { confirm } from '../../shared/confirm-dialog';
import { Notifier } from '../../shared/notifier.service';
import { CategoriesDialog, ExpenseDialog, PaymentDialog, PaymentDialogData } from './finance-dialogs';
import { FinanceNav } from './finance-nav';

@Component({
  selector: 'app-expenses-page',
  imports: [DatePipe, MatTableModule, MatPaginatorModule, MatFormFieldModule, MatInputModule, MatSelectModule, MatCheckboxModule, MatButtonModule, MatProgressBarModule, FinanceNav],
  styleUrls: ['../crm/crm.scss', './finance.scss'],
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <h1>Giderler</h1>
          <div class="subtitle">Gelen faturalar ve masraflar. "Şimdi ödendi" ile kasadan/bankadan düşülür; sonradan "Ödeme ekle" ile kısmi ödeme yapılabilir.</div>
        </div>
        <div class="actions">
          @if (auth.canAdmin()) {
            <button mat-stroked-button type="button" (click)="manageCategories()">Kategoriler</button>
          }
          @if (auth.canEdit()) {
            <button mat-stroked-button type="button" (click)="pay(null)">Ödeme ekle</button>
            <button mat-flat-button type="button" (click)="edit(null)">Yeni gider</button>
          }
        </div>
      </header>
      <app-finance-nav />

      <div class="toolbar-row">
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Ara (açıklama, belge no)</mat-label>
          <input matInput [value]="search()" (change)="search.set($any($event.target).value); reload(0)" maxlength="100" />
        </mat-form-field>
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Kategori</mat-label>
          <mat-select [value]="category()" (valueChange)="category.set($event); reload(0)">
            <mat-option [value]="null">Tümü</mat-option>
            @for (c of categories(); track c.id) {
              <mat-option [value]="c.id">{{ c.name }}</mat-option>
            }
          </mat-select>
        </mat-form-field>
        <mat-checkbox [checked]="openOnly()" (change)="openOnly.set($event.checked); reload(0)">Ödenmemiş</mat-checkbox>
      </div>

      <div class="table-card">
        @if (loading()) {
          <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" />
        }
        <table mat-table [dataSource]="result()?.items ?? []">
          <ng-container matColumnDef="date">
            <th mat-header-cell *matHeaderCellDef>Tarih / vade</th>
            <td mat-cell *matCellDef="let e">{{ e.expenseDate | date: 'dd.MM.yyyy' }}@if (e.dueDate) {<div class="muted">{{ e.dueDate | date: 'dd.MM.yyyy' }}</div>}</td>
          </ng-container>
          <ng-container matColumnDef="description">
            <th mat-header-cell *matHeaderCellDef>Gider</th>
            <td mat-cell *matCellDef="let e">
              <strong>{{ e.description }}</strong>
              <div class="muted">{{ e.categoryName }}{{ e.supplierName ? ' · ' + e.supplierName : '' }}{{ e.documentNumber ? ' · ' + e.documentNumber : '' }}</div>
            </td>
          </ng-container>
          <ng-container matColumnDef="total">
            <th mat-header-cell *matHeaderCellDef class="num">Tutar</th>
            <td mat-cell *matCellDef="let e" class="num">{{ fmt(e.totalAmount, e.currency) }}<div class="muted">KDV %{{ e.vatRate }} {{ fmt(e.vatAmount, e.currency) }}</div></td>
          </ng-container>
          <ng-container matColumnDef="open">
            <th mat-header-cell *matHeaderCellDef class="num">Açık</th>
            <td mat-cell *matCellDef="let e" class="num">
              @if (e.openAmount > 0) {
                <span [class.neg]="e.isOverdue">{{ fmt(e.openAmount, e.currency) }}</span>
              } @else {
                <span class="chip Paid">Ödendi</span>
              }
            </td>
          </ng-container>
          <ng-container matColumnDef="actions">
            <th mat-header-cell *matHeaderCellDef></th>
            <td mat-cell *matCellDef="let e" style="white-space: nowrap">
              @if (auth.canEdit()) {
                @if (e.openAmount > 0) {
                  <button mat-button type="button" (click)="pay(e)">Öde</button>
                }
                <button mat-button type="button" (click)="edit(e)">Düzenle</button>
                @if (e.paidAmount === 0) {
                  <button mat-button type="button" (click)="remove(e)">Sil</button>
                }
              }
            </td>
          </ng-container>
          <tr mat-header-row *matHeaderRowDef="columns"></tr>
          <tr mat-row *matRowDef="let row; columns: columns"></tr>
        </table>
        @if (result()?.totalCount === 0 && !loading()) {
          <p class="empty-state">Gider yok.</p>
        }
        <mat-paginator [length]="result()?.totalCount ?? 0" [pageIndex]="pageIndex()" [pageSize]="pageSize()" [pageSizeOptions]="[20, 50, 100]" (page)="page($event)" />
      </div>
    </section>
  `,
})
export class ExpensesPage {
  private readonly api = inject(FinanceApi);
  private readonly dialog = inject(MatDialog);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);

  protected readonly columns = ['date', 'description', 'total', 'open', 'actions'];
  protected readonly result = signal<PagedResult<Expense> | null>(null);
  protected readonly categories = signal<ExpenseCategory[]>([]);
  protected readonly search = signal('');
  protected readonly category = signal<string | null>(null);
  protected readonly openOnly = signal(false);
  protected readonly pageIndex = signal(0);
  protected readonly pageSize = signal(20);
  protected readonly loading = signal(false);

  constructor() {
    this.loadCategories();
    this.reload(0);
  }

  protected fmt(amount: number, currency: string): string {
    return formatAmount(amount, currency);
  }

  protected edit(expense: Expense | null): void {
    this.dialog
      .open(ExpenseDialog, { data: expense, width: '620px', maxWidth: '95vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe(() => {
        this.notifier.success('Gider kaydedildi.');
        this.reload();
      });
  }

  protected pay(expense: Expense | null): void {
    this.dialog
      .open(PaymentDialog, {
        data: { kind: 'SupplierPayment', supplierId: expense?.supplierId ?? null, documentId: expense?.id } satisfies PaymentDialogData,
        width: '680px',
        maxWidth: '95vw',
      })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe(() => {
        this.notifier.success('Ödeme kaydedildi.');
        this.reload();
      });
  }

  protected remove(expense: Expense): void {
    confirm(this.dialog, { title: 'Gideri sil', message: `"${expense.description}" silinecek.`, confirmText: 'Sil' })
      .pipe(
        filter(Boolean),
        switchMap(() => this.api.deleteExpense(expense.id)),
      )
      .subscribe({
        next: () => this.reload(),
        error: (e: unknown) => this.notifier.error(toApiError(e, { 409: 'Ödemesi olan gider silinemez; önce ödemeyi iptal edin.' })),
      });
  }

  protected manageCategories(): void {
    this.dialog
      .open(CategoriesDialog, { width: '560px', maxWidth: '95vw' })
      .afterClosed()
      .subscribe(() => this.loadCategories());
  }

  protected page(event: PageEvent): void {
    this.pageSize.set(event.pageSize);
    this.reload(event.pageIndex);
  }

  protected reload(pageIndex = this.pageIndex()): void {
    this.pageIndex.set(pageIndex);
    this.loading.set(true);
    this.api
      .expenses({ page: pageIndex + 1, pageSize: this.pageSize(), categoryId: this.category(), openOnly: this.openOnly() || null, search: this.search() || null })
      .subscribe({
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

  private loadCategories(): void {
    this.api.categories().subscribe({ next: (c) => this.categories.set(c), error: () => undefined });
  }
}
