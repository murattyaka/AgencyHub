import { Component } from '@angular/core';
import { RouterLink, RouterLinkActive } from '@angular/router';

/** Tabs shared by the finance pages. */
@Component({
  selector: 'app-finance-nav',
  imports: [RouterLink, RouterLinkActive],
  styleUrl: '../crm/crm.scss',
  template: `
    <nav class="subnav no-print" aria-label="Finans bölümleri">
      <a routerLink="/finance" routerLinkActive="active" [routerLinkActiveOptions]="{ exact: true }">Genel bakış</a>
      <a routerLink="/finance/invoices" routerLinkActive="active">Faturalar</a>
      <a routerLink="/finance/subscriptions" routerLinkActive="active">Abonelikler</a>
      <a routerLink="/finance/payments" routerLinkActive="active">Tahsilat ve ödemeler</a>
      <a routerLink="/finance/expenses" routerLinkActive="active">Giderler</a>
      <a routerLink="/finance/balances" routerLinkActive="active">Cari hesaplar</a>
      <a routerLink="/finance/accounts" routerLinkActive="active">Kasa ve banka</a>
      <a routerLink="/finance/suppliers" routerLinkActive="active">Tedarikçiler</a>
    </nav>
  `,
})
export class FinanceNav {}
