import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatDialog } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatMenuModule } from '@angular/material/menu';
import { MatPaginatorModule, PageEvent } from '@angular/material/paginator';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatSelectModule } from '@angular/material/select';
import { MatTableModule } from '@angular/material/table';
import { Router, RouterLink } from '@angular/router';
import { filter, forkJoin, switchMap } from 'rxjs';
import { PagedResult } from '../../core/api/api-models';
import { toApiError } from '../../core/api/api-error';
import {
  AssignableUser,
  CrmApi,
  Lead,
  LeadStatus,
  formatMoney,
  leadSourceLabels,
  leadStatusLabels,
} from '../../core/api/crm-api';
import { ClientsApi } from '../../core/api/resource-api';
import { AuthService } from '../../core/auth/auth.service';
import { confirm } from '../../shared/confirm-dialog';
import { entries } from '../../shared/labels';
import { LOOKUP_PAGE } from '../../shared/lookups';
import { Notifier } from '../../shared/notifier.service';
import { CrmNav } from './crm-nav';
import { ActivityDialog, ActivityDialogData, ConvertDialog, ConvertDialogData, LeadDialog, LeadDialogData, NamedRef, askReason } from './crm-dialogs';
import { pickId, pickOneOf, pickText } from '../../shared/view-state';
import { SavedViews } from '../customization/saved-views';

type LeadFilter = LeadStatus | 'open' | 'all';

@Component({
  selector: 'app-leads-page',
  imports: [
    DatePipe,
    RouterLink,
    MatTableModule,
    MatPaginatorModule,
    MatFormFieldModule,
    MatInputModule,
    MatSelectModule,
    MatMenuModule,
    MatButtonModule,
    MatProgressBarModule,
    CrmNav,
    SavedViews,
  ],
  styleUrl: './crm.scss',
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <h1>CRM · Adaylar</h1>
          <div class="subtitle">Henüz müşteri olmayan potansiyel işler. Nitelikli adayı tek adımda müşteriye ve satış fırsatına dönüştürün.</div>
        </div>
        @if (auth.canEdit()) {
          <button mat-flat-button type="button" (click)="edit(null)">Yeni aday</button>
        }
      </header>
      <app-crm-nav />

      <div class="toolbar-row">
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Ara</mat-label>
          <input matInput [value]="search()" (change)="search.set($any($event.target).value); reload(0)" maxlength="100" />
        </mat-form-field>
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Durum</mat-label>
          <mat-select [value]="status()" (valueChange)="status.set($event); reload(0)">
            <mat-option value="open">Açık adaylar</mat-option>
            <mat-option value="all">Tümü</mat-option>
            @for (o of statuses; track o.value) {
              <mat-option [value]="o.value">{{ o.label }}</mat-option>
            }
          </mat-select>
        </mat-form-field>
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Sorumlu</mat-label>
          <mat-select [value]="ownerId()" (valueChange)="ownerId.set($event); reload(0)">
            <mat-option [value]="null">Herkes</mat-option>
            @for (u of users(); track u.userId) {
              <mat-option [value]="u.userId">{{ u.displayName }}</mat-option>
            }
          </mat-select>
        </mat-form-field>
        <app-saved-views page="leads" [state]="viewState()" (apply)="applyView($event)" />
      </div>

      <div class="table-card">
        @if (loading()) {
          <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" />
        }
        <table mat-table [dataSource]="result()?.items ?? []">
          <ng-container matColumnDef="name">
            <th mat-header-cell *matHeaderCellDef>Aday</th>
            <td mat-cell *matCellDef="let l">
              <strong>{{ l.company ?? l.name }}</strong>
              @if (l.company) {
                <div class="muted">{{ l.name }}</div>
              }
            </td>
          </ng-container>
          <ng-container matColumnDef="contact">
            <th mat-header-cell *matHeaderCellDef>İletişim</th>
            <td mat-cell *matCellDef="let l">
              {{ l.email ?? '—' }}
              @if (l.phone) {
                <div class="muted">{{ l.phone }}</div>
              }
            </td>
          </ng-container>
          <ng-container matColumnDef="source">
            <th mat-header-cell *matHeaderCellDef>Kaynak</th>
            <td mat-cell *matCellDef="let l">{{ sourceLabel(l) }}</td>
          </ng-container>
          <ng-container matColumnDef="status">
            <th mat-header-cell *matHeaderCellDef>Durum</th>
            <td mat-cell *matCellDef="let l">
              <span class="chip" [class]="'chip ' + l.status">{{ statusLabel(l) }}</span>
              @if (l.lostReason) {
                <div class="muted">{{ l.lostReason }}</div>
              }
            </td>
          </ng-container>
          <ng-container matColumnDef="value">
            <th mat-header-cell *matHeaderCellDef>Tahmini değer</th>
            <td mat-cell *matCellDef="let l">{{ l.estimatedValue === null ? '—' : money(l.estimatedValue, 'TRY') }}</td>
          </ng-container>
          <ng-container matColumnDef="owner">
            <th mat-header-cell *matHeaderCellDef>Sorumlu</th>
            <td mat-cell *matCellDef="let l">{{ l.ownerName ?? '—' }}</td>
          </ng-container>
          <ng-container matColumnDef="created">
            <th mat-header-cell *matHeaderCellDef>Eklenme</th>
            <td mat-cell *matCellDef="let l">{{ l.createdAtUtc | date: 'dd.MM.yyyy' }}</td>
          </ng-container>
          <ng-container matColumnDef="actions">
            <th mat-header-cell *matHeaderCellDef><span class="cdk-visually-hidden">İşlemler</span></th>
            <td mat-cell *matCellDef="let l" class="actions-cell">
              @if (l.convertedClientId) {
                <a mat-button [routerLink]="['/clients', l.convertedClientId]">Müşteri kartı</a>
              }
              @if (auth.canEdit()) {
                <button mat-button type="button" [matMenuTriggerFor]="menu">İşlemler</button>
                <mat-menu #menu="matMenu">
                  @if (isOpen(l)) {
                    <button mat-menu-item type="button" (click)="convert(l)">Müşteriye dönüştür</button>
                    <button mat-menu-item type="button" (click)="edit(l)">Düzenle</button>
                    <button mat-menu-item type="button" (click)="logActivity(l)">Aktivite ekle</button>
                    <button mat-menu-item type="button" (click)="lose(l)">Kaybedildi</button>
                  }
                  @if (l.status === 'Lost') {
                    <button mat-menu-item type="button" (click)="reopen(l)">Yeniden aç</button>
                  }
                  @if (auth.canAdmin() && l.status !== 'Converted') {
                    <button mat-menu-item type="button" (click)="remove(l)">Sil</button>
                  }
                </mat-menu>
              }
            </td>
          </ng-container>
          <tr mat-header-row *matHeaderRowDef="columns"></tr>
          <tr mat-row *matRowDef="let row; columns: columns"></tr>
        </table>
        @if (result()?.totalCount === 0 && !loading()) {
          <p class="empty-state">Aday bulunamadı. Web sitesi formundan, telefondan veya referanstan gelen talepleri buraya ekleyin.</p>
        }
        <mat-paginator
          [length]="result()?.totalCount ?? 0"
          [pageIndex]="pageIndex()"
          [pageSize]="pageSize()"
          [pageSizeOptions]="[10, 20, 50, 100]"
          (page)="page($event)"
        />
      </div>
    </section>
  `,
})
export class LeadsPage {
  private readonly api = inject(CrmApi);
  private readonly clientsApi = inject(ClientsApi);
  private readonly dialog = inject(MatDialog);
  private readonly notifier = inject(Notifier);
  private readonly router = inject(Router);
  protected readonly auth = inject(AuthService);

  protected readonly statuses = entries(leadStatusLabels);
  protected readonly columns = ['name', 'contact', 'source', 'status', 'value', 'owner', 'created', 'actions'];
  protected readonly money = formatMoney;

  protected readonly result = signal<PagedResult<Lead> | null>(null);
  protected readonly users = signal<AssignableUser[]>([]);
  protected readonly clients = signal<NamedRef[]>([]);
  protected readonly search = signal('');
  protected readonly status = signal<LeadFilter>('open');
  protected readonly ownerId = signal<string | null>(null);
  protected readonly pageIndex = signal(0);
  protected readonly pageSize = signal(20);
  protected readonly loading = signal(false);

  constructor() {
    forkJoin({ users: this.api.users(), clients: this.clientsApi.list({ ...LOOKUP_PAGE, status: 'Active' }) }).subscribe({
      next: ({ users, clients }) => {
        this.users.set(users);
        this.clients.set(clients.items.map((c) => ({ id: c.id, name: c.name })));
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
    this.reload(0);
  }

  /** The filters a saved view stores. */
  protected readonly viewState = computed(() => ({ search: this.search(), status: this.status(), ownerId: this.ownerId() }));

  /** A saved view replaces the filters; unknown values fall back to the defaults (null = the built-in view). */
  protected applyView(state: { search?: unknown; status?: unknown; ownerId?: unknown } | null): void {
    const allowed = ['open', 'all', ...this.statuses.map((s) => s.value)] as LeadFilter[];
    this.search.set(pickText(state?.search, 100));
    this.status.set(pickOneOf(state?.status, allowed, 'open'));
    const owner = pickId(state?.ownerId);
    this.ownerId.set(owner && this.users().some((u) => u.userId === owner) ? owner : null);
    this.reload(0);
  }

  protected sourceLabel(lead: Lead): string {
    return leadSourceLabels[lead.source];
  }

  protected statusLabel(lead: Lead): string {
    return leadStatusLabels[lead.status];
  }

  protected isOpen(lead: Lead): boolean {
    return lead.status !== 'Converted' && lead.status !== 'Lost';
  }

  protected page(event: PageEvent): void {
    this.pageSize.set(event.pageSize);
    this.reload(event.pageIndex);
  }

  protected reload(pageIndex = this.pageIndex()): void {
    this.pageIndex.set(pageIndex);
    const s = this.status();
    this.loading.set(true);
    this.api
      .leads({
        page: pageIndex + 1,
        pageSize: this.pageSize(),
        status: s === 'open' || s === 'all' ? null : s,
        includeClosed: s === 'all' || null,
        ownerId: this.ownerId(),
        search: this.search() || null,
      })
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

  protected edit(lead: Lead | null): void {
    const data: LeadDialogData = { lead, users: this.users() };
    this.dialog
      .open(LeadDialog, { data, width: '640px', maxWidth: '95vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe((saved: Lead) => {
        this.notifier.success(lead ? 'Aday güncellendi.' : `"${saved.company ?? saved.name}" eklendi.`);
        this.reload();
      });
  }

  protected convert(lead: Lead): void {
    const data: ConvertDialogData = { lead, clients: this.clients() };
    this.dialog
      .open(ConvertDialog, { data, width: '560px', maxWidth: '95vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe((result) => {
        this.notifier.success('Aday müşteriye dönüştürüldü.');
        void this.router.navigate(['/clients', result.clientId]);
      });
  }

  protected logActivity(lead: Lead): void {
    const data: ActivityDialogData = { activity: null, users: this.users(), leadId: lead.id };
    this.dialog
      .open(ActivityDialog, { data, width: '640px', maxWidth: '95vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe(() => this.notifier.success('Aktivite kaydedildi.'));
  }

  protected lose(lead: Lead): void {
    askReason(this.dialog, { title: 'Aday kaybedildi', message: `"${lead.company ?? lead.name}" neden kaybedildi?`, confirmText: 'Kaybedildi' })
      .pipe(
        filter((r): r is string => !!r),
        switchMap((reason) => this.api.loseLead(lead.id, reason)),
      )
      .subscribe({ next: () => this.reload(), error: (e: unknown) => this.notifier.error(toApiError(e)) });
  }

  protected reopen(lead: Lead): void {
    this.api.reopenLead(lead.id).subscribe({ next: () => this.reload(), error: (e: unknown) => this.notifier.error(toApiError(e)) });
  }

  protected remove(lead: Lead): void {
    confirm(this.dialog, {
      title: 'Adayı sil',
      message: `"${lead.company ?? lead.name}" ve ona bağlı notlar kalıcı olarak silinecek (KVKK silme talebi için de kullanılır).`,
      confirmText: 'Sil',
    })
      .pipe(
        filter(Boolean),
        switchMap(() => this.api.deleteLead(lead.id)),
      )
      .subscribe({
        next: () => {
          this.notifier.success('Aday silindi.');
          this.reload();
        },
        error: (e: unknown) => this.notifier.error(toApiError(e)),
      });
  }
}
