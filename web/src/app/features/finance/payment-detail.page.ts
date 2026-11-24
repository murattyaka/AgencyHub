import { DatePipe, DecimalPipe } from '@angular/common';
import { Component, effect, inject, input, signal, untracked } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatDialog } from '@angular/material/dialog';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { RouterLink } from '@angular/router';
import { filter, switchMap } from 'rxjs';
import { toApiError } from '../../core/api/api-error';
import { FinanceApi, Payment, formatAmount, paymentKindLabels } from '../../core/api/finance-api';
import { AuthService } from '../../core/auth/auth.service';
import { Notifier } from '../../shared/notifier.service';
import { askReason } from '../crm/crm-dialogs';
import { FinanceNav } from './finance-nav';

/** A payment; client collections print as a receipt (tahsilat makbuzu). */
@Component({
  selector: 'app-payment-detail-page',
  imports: [DatePipe, DecimalPipe, RouterLink, MatButtonModule, MatProgressBarModule, FinanceNav],
  styleUrls: ['../crm/crm.scss', './finance.scss'],
  template: `
    <section class="page">
      <header class="page-header no-print">
        <div>
          <a routerLink="/finance/payments" class="muted" style="text-decoration: none">← Tahsilat ve ödemeler</a>
          <h1>
            {{ payment()?.number ?? (payment() ? labels[payment()!.kind] : 'Kayıt') }}
            @if (payment()?.status === 'Cancelled') {
              <span class="chip Cancelled" style="font-size: 0.8rem; vertical-align: middle">İptal</span>
            }
          </h1>
        </div>
        @if (payment(); as p) {
          <div class="actions">
            <button mat-stroked-button type="button" (click)="print()">{{ p.kind === 'ClientCollection' ? 'Makbuzu yazdır' : 'Yazdır' }}</button>
            @if (p.status === 'Active' && auth.canAdmin()) {
              <button mat-stroked-button type="button" (click)="cancel(p)">İptal et</button>
            }
          </div>
        }
      </header>
      <app-finance-nav />
      @if (loading()) {
        <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" />
      }
      @if (error()) {
        <p class="form-error" role="alert">{{ error() }}</p>
      }

      @if (payment(); as p) {
        <article class="card">
          <div class="row-between">
            <div>
              <div style="font-size: 1.3rem; font-weight: 700">{{ p.agencyName ?? 'Ajans' }}</div>
              <div class="muted">{{ p.kind === 'ClientCollection' ? 'Tahsilat makbuzu' : labels[p.kind] }}</div>
            </div>
            <div style="text-align: right">
              @if (p.number) {
                <div><strong>{{ p.number }}</strong></div>
              }
              <div>Tarih: {{ p.date | date: 'dd.MM.yyyy' }}</div>
            </div>
          </div>
          @if (p.status === 'Cancelled') {
            <p class="neg"><strong>İPTAL</strong> · {{ p.cancelReason }} ({{ p.cancelledAtUtc | date: 'dd.MM.yyyy HH:mm' }})</p>
          }
          <table class="list" style="max-width: 640px">
            @if (p.clientName) {
              <tr><th>{{ p.kind === 'ClientCollection' ? 'Ödeyen' : 'Müşteri' }}</th><td><a [routerLink]="['/finance/clients', p.clientId]">{{ p.clientName }}</a></td></tr>
            }
            @if (p.supplierName) {
              <tr><th>Tedarikçi</th><td><a [routerLink]="['/finance/suppliers', p.supplierId]">{{ p.supplierName }}</a></td></tr>
            }
            <tr><th>Hesap</th><td>{{ p.accountName }}{{ p.targetAccountName ? ' → ' + p.targetAccountName : '' }}</td></tr>
            <tr><th>Tutar</th><td><strong>{{ fmt(p.amount, p.currency) }}</strong></td></tr>
            @if (p.currency !== 'TRY') {
              <tr><th>Kur / TL karşılığı</th><td>{{ p.exchangeRate | number: '1.4-4' }} · {{ fmt(p.amountBase, 'TRY') }}</td></tr>
            }
            @if (p.description) {
              <tr><th>Açıklama</th><td>{{ p.description }}</td></tr>
            }
          </table>
          @if (p.allocations.length > 0) {
            <h2 style="margin-top: 16px">Kapatılan belgeler</h2>
            <table class="list" style="max-width: 640px">
              @for (a of p.allocations; track a.documentId) {
                <tr>
                  <td>
                    @if (a.documentType === 'Invoice') {
                      <a [routerLink]="['/finance/invoices', a.documentId]">{{ a.number ?? 'Fatura' }}</a>
                    } @else {
                      {{ a.number ?? 'Gider' }}
                    }
                    <span class="muted"> · {{ a.description }}</span>
                  </td>
                  <td class="r">{{ fmt(a.amount, p.currency) }}</td>
                </tr>
              }
            </table>
          }
          @if (p.unallocatedAmount > 0) {
            <p class="muted">Dağıtılmamış {{ fmt(p.unallocatedAmount, p.currency) }} (avans / cari bakiye).</p>
          }
          @if (p.kind === 'ClientCollection') {
            <p style="margin-top: 32px">Yukarıdaki tutar tahsil edilmiştir.</p>
            <p style="margin-top: 40px">İmza / kaşe: ____________________</p>
          }
        </article>
      }
    </section>
  `,
})
export class PaymentDetailPage {
  private readonly api = inject(FinanceApi);
  private readonly dialog = inject(MatDialog);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);

  readonly id = input.required<string>();

  protected readonly labels = paymentKindLabels;
  protected readonly payment = signal<Payment | null>(null);
  protected readonly loading = signal(false);
  protected readonly error = signal<string | null>(null);

  constructor() {
    effect(() => {
      const id = this.id();
      untracked(() => this.load(id));
    });
  }

  protected fmt(amount: number, currency: string): string {
    return formatAmount(amount, currency);
  }

  protected print(): void {
    window.print();
  }

  protected cancel(p: Payment): void {
    askReason(this.dialog, {
      title: 'Kaydı iptal et',
      message: 'Kayıt iptal edilecek; kapattığı faturalar/giderler yeniden açık hale gelir ve hesap bakiyesi düzelir. Numara korunur.',
      confirmText: 'İptal et',
    })
      .pipe(
        filter((r): r is string => !!r),
        switchMap((reason) => this.api.cancelPayment(p.id, reason)),
      )
      .subscribe({
        next: (updated) => {
          this.payment.set(updated);
          this.notifier.success('Kayıt iptal edildi.');
        },
        error: (e: unknown) => this.notifier.error(toApiError(e)),
      });
  }

  private load(id: string): void {
    this.loading.set(true);
    this.api.payment(id).subscribe({
      next: (p) => {
        this.payment.set(p);
        this.loading.set(false);
      },
      error: (e: unknown) => {
        this.error.set(toApiError(e, { 404: 'Kayıt bulunamadı.' }).message);
        this.loading.set(false);
      },
    });
  }
}
