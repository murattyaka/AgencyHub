import { Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatButtonToggleModule } from '@angular/material/button-toggle';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MAT_DIALOG_DATA, MatDialog, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatPaginatorModule, PageEvent } from '@angular/material/paginator';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatSelectModule } from '@angular/material/select';
import { MatTableModule } from '@angular/material/table';
import { filter, switchMap } from 'rxjs';
import { PagedResult } from '../../core/api/api-models';
import { toApiError } from '../../core/api/api-error';
import { formatMoney } from '../../core/api/crm-api';
import { Product, ProductInput, ProductUnit, Recurrence, SalesApi, VAT_RATES, recurrenceLabels, unitLabels } from '../../core/api/sales-api';
import { AuthService } from '../../core/auth/auth.service';
import { confirm } from '../../shared/confirm-dialog';
import { applyServerErrors, controlError } from '../../shared/form-errors';
import { entries } from '../../shared/labels';
import { Notifier } from '../../shared/notifier.service';
import { SalesNav } from './sales-nav';

@Component({
  selector: 'app-product-dialog',
  imports: [ReactiveFormsModule, MatDialogModule, MatFormFieldModule, MatInputModule, MatSelectModule, MatCheckboxModule, MatButtonModule],
  styles: `
    .grid {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(180px, 1fr));
      gap: 0 12px;
    }
    .full {
      grid-column: 1 / -1;
    }
  `,
  template: `
    <h2 mat-dialog-title>{{ product ? 'Ürün / hizmeti düzenle' : 'Yeni ürün / hizmet' }}</h2>
    <form [formGroup]="form" (ngSubmit)="save()" novalidate>
      <mat-dialog-content>
        @if (error()) {
          <p class="form-error" role="alert">{{ error() }}</p>
        }
        <div class="grid">
          <mat-form-field appearance="outline" class="full">
            <mat-label>Ad</mat-label>
            <input matInput formControlName="name" required maxlength="200" cdkFocusInitial />
            <mat-error>{{ err('name') }}</mat-error>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Kod (opsiyonel)</mat-label>
            <input matInput formControlName="code" maxlength="50" />
            <mat-error>{{ err('code') }}</mat-error>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Birim</mat-label>
            <mat-select formControlName="unit">
              @for (o of units; track o.value) {
                <mat-option [value]="o.value">{{ o.label }}</mat-option>
              }
            </mat-select>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Birim fiyat (KDV hariç)</mat-label>
            <input matInput type="number" min="0" step="0.01" formControlName="unitPrice" required />
            <mat-error>{{ err('unitPrice') }}</mat-error>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Para birimi</mat-label>
            <mat-select formControlName="currency">
              @for (c of currencies; track c) {
                <mat-option [value]="c">{{ c }}</mat-option>
              }
            </mat-select>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>KDV</mat-label>
            <mat-select formControlName="vatRate">
              @for (r of vatRates; track r) {
                <mat-option [value]="r">%{{ r }}</mat-option>
              }
            </mat-select>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Faturalama</mat-label>
            <mat-select formControlName="recurrence">
              @for (o of recurrences; track o.value) {
                <mat-option [value]="o.value">{{ o.label }}</mat-option>
              }
            </mat-select>
            <mat-hint>Aylık/yıllık: fiyat dönem başına.</mat-hint>
          </mat-form-field>
          <mat-form-field appearance="outline" class="full">
            <mat-label>Açıklama</mat-label>
            <textarea matInput formControlName="description" rows="2" maxlength="1000"></textarea>
          </mat-form-field>
          <mat-checkbox formControlName="isActive">Aktif (tekliflerde seçilebilir)</mat-checkbox>
        </div>
      </mat-dialog-content>
      <mat-dialog-actions align="end">
        <button mat-button type="button" mat-dialog-close>Vazgeç</button>
        <button mat-flat-button type="submit" [disabled]="busy()">Kaydet</button>
      </mat-dialog-actions>
    </form>
  `,
})
export class ProductDialog {
  protected readonly product = inject<Product | null>(MAT_DIALOG_DATA);
  private readonly ref = inject<MatDialogRef<ProductDialog, Product>>(MatDialogRef);
  private readonly api = inject(SalesApi);
  protected readonly units = entries(unitLabels);
  protected readonly recurrences = entries(recurrenceLabels);
  protected readonly vatRates = VAT_RATES;
  protected readonly currencies = ['TRY', 'USD', 'EUR', 'GBP'];
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);

  protected readonly form = inject(FormBuilder).nonNullable.group({
    name: [this.product?.name ?? '', [Validators.required, Validators.maxLength(200)]],
    code: [this.product?.code ?? '', Validators.maxLength(50)],
    description: [this.product?.description ?? '', Validators.maxLength(1000)],
    unit: [this.product?.unit ?? ('Piece' as ProductUnit)],
    unitPrice: [this.product?.unitPrice ?? 0, [Validators.required, Validators.min(0)]],
    currency: [this.product?.currency ?? 'TRY'],
    vatRate: [this.product?.vatRate ?? 20],
    recurrence: [this.product?.recurrence ?? ('None' as Recurrence)],
    isActive: [this.product?.isActive ?? true],
  });

  protected err(name: string): string | null {
    return controlError(this.form.get(name));
  }

  protected save(): void {
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    const v = this.form.getRawValue();
    const input: ProductInput = { ...v, code: v.code || null, description: v.description || null, unitPrice: Number(v.unitPrice) };
    this.busy.set(true);
    (this.product ? this.api.updateProduct(this.product.id, input) : this.api.createProduct(input)).subscribe({
      next: (saved) => this.ref.close(saved),
      error: (e: unknown) => {
        const apiError = toApiError(e, { 409: 'Bu kod başka bir üründe kullanılıyor.' });
        applyServerErrors(this.form, apiError);
        this.error.set(apiError.message);
        this.busy.set(false);
      },
    });
  }
}

@Component({
  selector: 'app-products-page',
  imports: [MatTableModule, MatPaginatorModule, MatFormFieldModule, MatInputModule, MatButtonModule, MatButtonToggleModule, MatProgressBarModule, SalesNav],
  styleUrl: '../crm/crm.scss',
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <h1>Ürün ve hizmetler</h1>
          <div class="subtitle">Tekliflerde kullanılacak katalog. Fiyatlar KDV hariçtir; aylık/yıllık kalemler dönem başına fiyatlanır.</div>
        </div>
        @if (auth.canEdit()) {
          <button mat-flat-button type="button" (click)="edit(null)">Yeni ürün / hizmet</button>
        }
      </header>
      <app-sales-nav />

      <div class="toolbar-row">
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Ara</mat-label>
          <input matInput [value]="search()" (change)="search.set($any($event.target).value); reload(0)" maxlength="100" />
        </mat-form-field>
        <mat-button-toggle-group [value]="showInactive()" (change)="showInactive.set($event.value); reload(0)" hideSingleSelectionIndicator aria-label="Durum">
          <mat-button-toggle [value]="false">Aktif</mat-button-toggle>
          <mat-button-toggle [value]="true">Pasifler dahil</mat-button-toggle>
        </mat-button-toggle-group>
      </div>

      <div class="table-card">
        @if (loading()) {
          <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" />
        }
        <table mat-table [dataSource]="result()?.items ?? []">
          <ng-container matColumnDef="name">
            <th mat-header-cell *matHeaderCellDef>Ad</th>
            <td mat-cell *matCellDef="let p">
              <strong>{{ p.name }}</strong>
              @if (p.code) {
                <span class="muted"> · {{ p.code }}</span>
              }
              @if (!p.isActive) {
                <span class="chip" style="margin-left: 6px">Pasif</span>
              }
              @if (p.description) {
                <div class="muted">{{ p.description }}</div>
              }
            </td>
          </ng-container>
          <ng-container matColumnDef="price">
            <th mat-header-cell *matHeaderCellDef>Fiyat (KDV hariç)</th>
            <td mat-cell *matCellDef="let p">{{ money(p.unitPrice, p.currency) }} / {{ unit(p) }}{{ suffix(p) }}</td>
          </ng-container>
          <ng-container matColumnDef="vat">
            <th mat-header-cell *matHeaderCellDef>KDV</th>
            <td mat-cell *matCellDef="let p">%{{ p.vatRate }}</td>
          </ng-container>
          <ng-container matColumnDef="actions">
            <th mat-header-cell *matHeaderCellDef><span class="cdk-visually-hidden">İşlemler</span></th>
            <td mat-cell *matCellDef="let p" class="actions-cell">
              @if (auth.canEdit()) {
                <button mat-button type="button" (click)="edit(p)">Düzenle</button>
              }
              @if (auth.canAdmin()) {
                <button mat-button type="button" (click)="remove(p)">Sil</button>
              }
            </td>
          </ng-container>
          <tr mat-header-row *matHeaderRowDef="columns"></tr>
          <tr mat-row *matRowDef="let row; columns: columns"></tr>
        </table>
        @if (result()?.totalCount === 0 && !loading()) {
          <p class="empty-state">Katalog boş. Sık sattığınız hizmetleri (ör. "Web sitesi bakımı – aylık") ekleyin; tekliflerde tek tıkla seçilir.</p>
        }
        <mat-paginator [length]="result()?.totalCount ?? 0" [pageIndex]="pageIndex()" [pageSize]="20" [pageSizeOptions]="[20, 50, 100]" (page)="page($event)" />
      </div>
    </section>
  `,
})
export class ProductsPage {
  private readonly api = inject(SalesApi);
  private readonly dialog = inject(MatDialog);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);

  protected readonly columns = ['name', 'price', 'vat', 'actions'];
  protected readonly money = formatMoney;
  protected readonly result = signal<PagedResult<Product> | null>(null);
  protected readonly search = signal('');
  protected readonly showInactive = signal(false);
  protected readonly pageIndex = signal(0);
  protected readonly pageSize = signal(20);
  protected readonly loading = signal(false);

  constructor() {
    this.reload(0);
  }

  protected unit(p: Product): string {
    return unitLabels[p.unit];
  }

  protected suffix(p: Product): string {
    return p.recurrence === 'Monthly' ? ' (aylık)' : p.recurrence === 'Yearly' ? ' (yıllık)' : '';
  }

  protected page(event: PageEvent): void {
    this.pageSize.set(event.pageSize);
    this.reload(event.pageIndex);
  }

  protected reload(pageIndex = this.pageIndex()): void {
    this.pageIndex.set(pageIndex);
    this.loading.set(true);
    this.api
      .products({ page: pageIndex + 1, pageSize: this.pageSize(), search: this.search() || null, includeInactive: this.showInactive() || null })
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

  protected edit(product: Product | null): void {
    this.dialog
      .open(ProductDialog, { data: product, width: '640px', maxWidth: '95vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe((saved: Product) => {
        this.notifier.success(`"${saved.name}" kaydedildi.`);
        this.reload();
      });
  }

  protected remove(product: Product): void {
    confirm(this.dialog, { title: 'Ürünü sil', message: `"${product.name}" katalogdan silinecek.`, confirmText: 'Sil' })
      .pipe(
        filter(Boolean),
        switchMap(() => this.api.deleteProduct(product.id)),
      )
      .subscribe({
        next: () => {
          this.notifier.success('Ürün silindi.');
          this.reload();
        },
        error: (e: unknown) =>
          this.notifier.error(toApiError(e, { 409: 'Bu ürün tekliflerde kullanılıyor; silmek yerine pasif yapın.' })),
      });
  }
}
