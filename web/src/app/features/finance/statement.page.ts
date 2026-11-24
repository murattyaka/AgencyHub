import { DatePipe } from '@angular/common';
import { Component, effect, inject, input, signal, untracked } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatDialog } from '@angular/material/dialog';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { RouterLink } from '@angular/router';
import { filter } from 'rxjs';
import { toApiError } from '../../core/api/api-error';
import { Billing, FinanceApi, Statement, StatementLine, formatAmount } from '../../core/api/finance-api';
import { AuthService } from '../../core/auth/auth.service';
import { Notifier } from '../../shared/notifier.service';
import { PaymentDialog, PaymentDialogData } from './finance-dialogs';
import { FinanceNav } from './finance-nav';

const TYPE_LABELS: Record<string, string> = {
  Invoice: 'Fatura',
  Return: 'İade faturası',
  Collection: 'Tahsilat',
  Refund: 'İade ödemesi',
  Expense: 'Gider',
  Payment: 'Ödeme',
};

/** Cari ekstre of a client (/finance/clients/:id) or a supplier (/finance/suppliers/:id). */
@Component({
  selector: 'app-statement-page',
  imports: [DatePipe, RouterLink, MatButtonModule, MatCheckboxModule, MatProgressBarModule, FinanceNav],
  styleUrls: ['../crm/crm.scss', './finance.scss'],
  template: `
    <section class="page">
      <header class="page-header no-print">
        <div>
          <a [routerLink]="party() === 'client' ? '/finance/balances' : '/finance/suppliers'" class="muted" style="text-decoration: none">
            ← {{ party() === 'client' ? 'Cari hesaplar' : 'Tedarikçiler' }}
          </a>
          <h1>{{ statement()?.partyName ?? 'Cari ekstre' }}</h1>
        </div>
        <div class="actions">
          <button mat-stroked-button type="button" (click)="print()">Yazdır / PDF</button>
          @if (auth.canEdit()) {
            @if (party() === 'client') {
              <a mat-stroked-button [routerLink]="['/finance/invoices/new']" [queryParams]="{ clientId: id() }">Yeni fatura</a>
              <button mat-flat-button type="button" (click)="pay('ClientCollection')">Tahsilat ekle</button>
            } @else {
              <button mat-flat-button type="button" (click)="pay('SupplierPayment')">Ödeme ekle</button>
            }
          }
        </div>
      </header>
      <app-finance-nav />
      @if (loading()) {
        <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" />
      }
      @if (error()) {
        <p class="form-error" role="alert">{{ error() }}</p>
      }

      @if (party() === 'client' && billing(); as b) {
        <p class="no-print">
          <mat-checkbox [checked]="!!b.remindersDisabled" [disabled]="!auth.canEdit()" (change)="setReminders($event.checked)">
            Bu müşteriye ödeme hatırlatma e-postası gönderme
          </mat-checkbox>
          <span class="muted"> · hatırlatma adresi: {{ b.email ?? 'yok (faturadaki e-posta kullanılır)' }}</span>
        </p>
      }
      @if (statement(); as s) {
        <h2 class="print-only">{{ s.partyName }} · cari ekstre</h2>
        @for (c of s.currencies; track c.currency) {
          <section class="card scroll">
            <h2>{{ c.currency }} · bakiye {{ fmt(c.balance, c.currency) }} {{ balanceNote(c.balance) }}</h2>
            <table class="list">
              <thead>
                <tr>
                  <th>Tarih</th><th>Belge</th><th>Açıklama</th>
                  <th class="r">{{ party() === 'client' ? 'Borç' : 'Gider' }}</th><th class="r">{{ party() === 'client' ? 'Alacak' : 'Ödeme' }}</th><th class="r">Bakiye</th>
                </tr>
              </thead>
              <tbody>
                @for (l of c.lines; track l.documentId) {
                  <tr>
                    <td>{{ l.date | date: 'dd.MM.yyyy' }}</td>
                    <td>
                      @if (link(l); as path) {
                        <a [routerLink]="path">{{ l.number ?? typeLabel(l.type) }}</a>
                      } @else {
                        {{ l.number ?? typeLabel(l.type) }}
                      }
                      <div class="muted">{{ typeLabel(l.type) }}</div>
                    </td>
                    <td>{{ l.description ?? '' }}</td>
                    <td class="r">{{ l.debit ? fmt(l.debit, c.currency) : '' }}</td>
                    <td class="r">{{ l.credit ? fmt(l.credit, c.currency) : '' }}</td>
                    <td class="r">{{ fmt(l.balance, c.currency) }}</td>
                  </tr>
                }
              </tbody>
              <tfoot>
                <tr><th colspan="3">Toplam</th><th class="r">{{ fmt(c.debit, c.currency) }}</th><th class="r">{{ fmt(c.credit, c.currency) }}</th><th class="r">{{ fmt(c.balance, c.currency) }}</th></tr>
              </tfoot>
            </table>
          </section>
        } @empty {
          <p class="muted">Hareket yok.</p>
        }
      }
    </section>
  `,
  styles: `
    .print-only {
      display: none;
    }
    @media print {
      .print-only {
        display: block;
      }
    }
  `,
})
export class StatementPage {
  private readonly api = inject(FinanceApi);
  private readonly dialog = inject(MatDialog);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);

  readonly id = input.required<string>();
  /** Route data: 'client' or 'supplier'. */
  readonly party = input<'client' | 'supplier'>('client');

  protected readonly statement = signal<Statement | null>(null);
  protected readonly billing = signal<Billing | null>(null);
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

  protected typeLabel(type: string): string {
    return TYPE_LABELS[type] ?? type;
  }

  protected balanceNote(balance: number): string {
    if (balance === 0) return '';
    if (this.party() === 'client') return balance > 0 ? '(müşteri borçlu)' : '(müşteri alacaklı / avans)';
    return balance > 0 ? '(borcumuz)' : '(fazla ödeme)';
  }

  protected link(l: StatementLine): unknown[] | null {
    if (l.type === 'Invoice' || l.type === 'Return') return ['/finance/invoices', l.documentId];
    if (l.type === 'Collection' || l.type === 'Refund' || l.type === 'Payment') return ['/finance/payments', l.documentId];
    return null;
  }

  protected setReminders(disabled: boolean): void {
    const b = this.billing();
    if (!b) return;
    this.api
      .updateBilling(this.id(), { legalName: b.legalName, taxNumber: b.taxNumber, taxOffice: b.taxOffice, address: b.address, city: b.city, email: b.email, remindersDisabled: disabled })
      .subscribe({
        next: (updated) => {
          this.billing.set(updated);
          this.notifier.success(disabled ? 'Bu müşteriye hatırlatma gönderilmeyecek.' : 'Hatırlatmalar açıldı.');
        },
        error: (e: unknown) => this.notifier.error(toApiError(e)),
      });
  }

  protected print(): void {
    window.print();
  }

  protected pay(kind: 'ClientCollection' | 'SupplierPayment'): void {
    const data: PaymentDialogData = kind === 'ClientCollection' ? { kind, clientId: this.id() } : { kind, supplierId: this.id() };
    this.dialog
      .open(PaymentDialog, { data, width: '680px', maxWidth: '95vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe(() => {
        this.notifier.success('Kaydedildi.');
        this.load(this.id());
      });
  }

  private load(id: string): void {
    this.loading.set(true);
    if (this.party() === 'client') {
      this.api.billing(id).subscribe({ next: (b) => this.billing.set(b), error: () => this.billing.set(null) });
    }
    (this.party() === 'client' ? this.api.clientStatement(id) : this.api.supplierStatement(id)).subscribe({
      next: (s) => {
        this.statement.set(s);
        this.loading.set(false);
      },
      error: (e: unknown) => {
        this.error.set(toApiError(e, { 404: 'Kayıt bulunamadı.' }).message);
        this.loading.set(false);
      },
    });
  }
}
