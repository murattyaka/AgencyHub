import { Component } from '@angular/core';
import { RouterLink, RouterLinkActive } from '@angular/router';

/** Tabs shared by the CRM pages (pipeline · leads · activities). */
@Component({
  selector: 'app-crm-nav',
  imports: [RouterLink, RouterLinkActive],
  styleUrl: './crm.scss',
  template: `
    <nav class="subnav" aria-label="CRM bölümleri">
      <a routerLink="/crm" routerLinkActive="active" [routerLinkActiveOptions]="{ exact: true }">Satış hunisi</a>
      <a routerLink="/crm/leads" routerLinkActive="active">Adaylar</a>
      <a routerLink="/crm/activities" routerLinkActive="active">Aktiviteler</a>
    </nav>
  `,
})
export class CrmNav {}
