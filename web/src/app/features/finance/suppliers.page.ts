import { Component, inject, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatDialog } from '@angular/material/dialog';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { RouterLink } from '@angular/router';
import { filter, switchMap } from 'rxjs';
import { toApiError } from '../../core/api/api-error';
import { FinanceApi, Supplier, formatAmounts } from '../../core/api/finance-api';
import { AuthService } from '../../core/auth/auth.service';
import { confirm } from '../../shared/confirm-dialog';
import { Notifier } from '../../shared/notifier.service';
import { SupplierDialog } from './finance-dialogs';
import { FinanceNav } from './finance-nav';

@Component({
  selector: 'app-suppliers-page',
  imports: [RouterLink, MatButtonModule, MatCheckboxModule, MatProgressBarModule, FinanceNav],
  styleUrls: ['../crm/crm.scss', './finance.scss'],
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <h1>Tedarikçiler</h1>
          <div class="subtitle">Gider kesen firmalar. Bakiye: ödenmemiş giderler (ajansın borcu).</div>
        </div>
        @if (auth.canEdit()) {
          <button mat-flat-button type="button" (click)="edit(null)">Yeni tedarikçi</button>
        }
      </header>
      <app-finance-nav />
      <mat-checkbox [checked]="includeInactive()" (change)="includeInactive.set($event.checked); reload()">Pasifleri göster</mat-checkbox>
      @if (loading()) {
        <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" />
      }
      <section class="card">
        <table class="list">
          <thead>
            <tr><th>Tedarikçi</th><th>VKN / TCKN</th><th>İletişim</th><th class="r">Borcumuz</th><th></th></tr>
          </thead>
          <tbody>
            @for (s of suppliers(); track s.id) {
              <tr [class.muted]="!s.isActive">
                <td><a [routerLink]="['/finance/suppliers', s.id]">{{ s.name }}</a>{{ s.isActive ? '' : ' (pasif)' }}</td>
                <td>{{ s.taxNumber ?? '' }}{{ s.taxOffice ? ' · ' + s.taxOffice : '' }}</td>
                <td>{{ s.email ?? '' }}{{ s.phone ? ' · ' + s.phone : '' }}</td>
                <td class="r">{{ totals(s.balance) }}</td>
                <td style="white-space: nowrap">
                  @if (auth.canEdit()) {
                    <button mat-button type="button" (click)="edit(s)">Düzenle</button>
                  }
                  @if (auth.canAdmin()) {
                    <button mat-button type="button" (click)="remove(s)">Sil</button>
                  }
                </td>
              </tr>
            } @empty {
              <tr><td colspan="5" class="muted">Tedarikçi yok.</td></tr>
            }
          </tbody>
        </table>
      </section>
    </section>
  `,
})
export class SuppliersPage {
  private readonly api = inject(FinanceApi);
  private readonly dialog = inject(MatDialog);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);
  protected readonly totals = formatAmounts;
  protected readonly suppliers = signal<Supplier[]>([]);
  protected readonly includeInactive = signal(false);
  protected readonly loading = signal(false);

  constructor() {
    this.reload();
  }

  protected edit(s: Supplier | null): void {
    this.dialog
      .open(SupplierDialog, { data: s, width: '560px', maxWidth: '95vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe(() => this.reload());
  }

  protected remove(s: Supplier): void {
    confirm(this.dialog, { title: 'Tedarikçiyi sil', message: `"${s.name}" silinecek.`, confirmText: 'Sil' })
      .pipe(
        filter(Boolean),
        switchMap(() => this.api.deleteSupplier(s.id)),
      )
      .subscribe({
        next: () => this.reload(),
        error: (e: unknown) => this.notifier.error(toApiError(e, { 409: 'Gideri veya ödemesi olan tedarikçi silinemez; pasif yapın.' })),
      });
  }

  protected reload(): void {
    this.loading.set(true);
    this.api.suppliers(this.includeInactive()).subscribe({
      next: (s) => {
        this.suppliers.set(s);
        this.loading.set(false);
      },
      error: (e: unknown) => {
        this.notifier.error(toApiError(e));
        this.loading.set(false);
      },
    });
  }
}
