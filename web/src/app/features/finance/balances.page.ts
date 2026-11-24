import { Component, inject, signal } from '@angular/core';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { RouterLink } from '@angular/router';
import { toApiError } from '../../core/api/api-error';
import { FinanceApi, PartyBalance, formatAmount } from '../../core/api/finance-api';
import { Notifier } from '../../shared/notifier.service';
import { FinanceNav } from './finance-nav';

@Component({
  selector: 'app-balances-page',
  imports: [RouterLink, MatProgressBarModule, FinanceNav],
  styleUrls: ['../crm/crm.scss', './finance.scss'],
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <h1>Cari hesaplar</h1>
          <div class="subtitle">Müşteri bakiyeleri: borç = kesilen faturalar (+ iade ödemeleri), alacak = tahsilatlar ve iade faturaları. Pozitif bakiye müşterinin borcudur.</div>
        </div>
      </header>
      <app-finance-nav />
      @if (loading()) {
        <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" />
      }
      <section class="card scroll">
        <table class="list">
          <thead>
            <tr><th>Müşteri</th><th>Para birimi</th><th class="r">Borç</th><th class="r">Alacak</th><th class="r">Bakiye</th><th class="r">Vadesi geçmiş</th></tr>
          </thead>
          <tbody>
            @for (b of balances(); track b.id + b.currency) {
              <tr>
                <td><a [routerLink]="['/finance/clients', b.id]">{{ b.name }}</a></td>
                <td>{{ b.currency }}</td>
                <td class="r">{{ fmt(b.debit, b.currency) }}</td>
                <td class="r">{{ fmt(b.credit, b.currency) }}</td>
                <td class="r" [class.neg]="b.balance > 0"><strong>{{ fmt(b.balance, b.currency) }}</strong>{{ b.balance < 0 ? ' (avans)' : '' }}</td>
                <td class="r neg">{{ b.overdue > 0 ? fmt(b.overdue, b.currency) : '' }}</td>
              </tr>
            } @empty {
              <tr><td colspan="6" class="muted">Henüz kesilmiş fatura veya tahsilat yok.</td></tr>
            }
          </tbody>
        </table>
      </section>
    </section>
  `,
})
export class BalancesPage {
  private readonly api = inject(FinanceApi);
  private readonly notifier = inject(Notifier);
  protected readonly balances = signal<PartyBalance[]>([]);
  protected readonly loading = signal(true);

  constructor() {
    this.api.clientBalances().subscribe({
      next: (b) => {
        this.balances.set(b);
        this.loading.set(false);
      },
      error: (e: unknown) => {
        this.notifier.error(toApiError(e));
        this.loading.set(false);
      },
    });
  }

  protected fmt(amount: number, currency: string): string {
    return formatAmount(amount, currency);
  }
}
