import { Component } from '@angular/core';
import { RouterLink, RouterLinkActive } from '@angular/router';

/** Tabs shared by the sales pages (quotes · catalog). */
@Component({
  selector: 'app-sales-nav',
  imports: [RouterLink, RouterLinkActive],
  styleUrl: '../crm/crm.scss',
  template: `
    <nav class="subnav no-print" aria-label="Satış bölümleri">
      <a routerLink="/sales/quotes" routerLinkActive="active">Teklifler</a>
      <a routerLink="/sales/products" routerLinkActive="active">Ürün ve hizmetler</a>
    </nav>
  `,
})
export class SalesNav {}
