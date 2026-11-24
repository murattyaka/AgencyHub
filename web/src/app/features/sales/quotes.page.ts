import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatDialog, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatPaginatorModule, PageEvent } from '@angular/material/paginator';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatSelectModule } from '@angular/material/select';
import { MatTableModule } from '@angular/material/table';
import { RouterLink } from '@angular/router';
import { filter, forkJoin } from 'rxjs';
import { PagedResult } from '../../core/api/api-models';
import { toApiError } from '../../core/api/api-error';
import { formatMoney, formatTotals } from '../../core/api/crm-api';
import { QuoteListItem, QuoteStatus, SalesApi, SalesSettings, SalesSummary, quoteStatusLabels } from '../../core/api/sales-api';
import { AuthService } from '../../core/auth/auth.service';
import { applyServerErrors, controlError } from '../../shared/form-errors';
import { entries } from '../../shared/labels';
import { Notifier } from '../../shared/notifier.service';
import { SalesNav } from './sales-nav';

@Component({
  selector: 'app-sales-settings-dialog',
  imports: [ReactiveFormsModule, MatDialogModule, MatFormFieldModule, MatInputModule, MatButtonModule],
  template: `
    <h2 mat-dialog-title>Teklif ayarları</h2>
    <form [formGroup]="form" (ngSubmit)="save()" novalidate>
      <mat-dialog-content class="form-grid">
        @if (error()) {
          <p class="form-error" role="alert">{{ error() }}</p>
        }
        <mat-form-field appearance="outline">
          <mat-label>Numara ön eki</mat-label>
          <input matInput formControlName="quotePrefix" required maxlength="10" />
          <mat-hint>Örnek: {{ (form.controls.quotePrefix.value || 'TKL').toUpperCase() }}-{{ year }}-0001. Mevcut numaralar değişmez.</mat-hint>
          <mat-error>{{ err('quotePrefix') }}</mat-error>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Varsayılan geçerlilik (gün)</mat-label>
          <input matInput type="number" min="1" max="365" formControlName="validityDays" required />
          <mat-error>{{ err('validityDays') }}</mat-error>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Varsayılan koşullar</mat-label>
          <textarea matInput formControlName="defaultTerms" rows="5" maxlength="4000" placeholder="Ödeme: %50 peşin, %50 teslimde. Fiyatlara KDV dahil değildir."></textarea>
        </mat-form-field>
      </mat-dialog-content>
      <mat-dialog-actions align="end">
        <button mat-button type="button" mat-dialog-close>Vazgeç</button>
        <button mat-flat-button type="submit" [disabled]="busy() || loading()">Kaydet</button>
      </mat-dialog-actions>
    </form>
  `,
})
export class SalesSettingsDialog {
  private readonly api = inject(SalesApi);
  private readonly ref = inject<MatDialogRef<SalesSettingsDialog, SalesSettings>>(MatDialogRef);
  protected readonly year = new Date().getFullYear();
  protected readonly busy = signal(false);
  protected readonly loading = signal(true);
  protected readonly error = signal<string | null>(null);
  protected readonly form = inject(FormBuilder).nonNullable.group({
    quotePrefix: ['TKL', [Validators.required, Validators.maxLength(10), Validators.pattern(/^[A-Za-z0-9]+$/)]],
    validityDays: [30, [Validators.required, Validators.min(1), Validators.max(365)]],
    defaultTerms: ['', Validators.maxLength(4000)],
  });

  constructor() {
    this.api.settings().subscribe({
      next: (s) => {
        this.form.patchValue({ quotePrefix: s.quotePrefix, validityDays: s.validityDays, defaultTerms: s.defaultTerms ?? '' });
        this.loading.set(false);
      },
      error: (e: unknown) => this.error.set(toApiError(e).message),
    });
  }

  protected err(name: string): string | null {
    return controlError(this.form.get(name));
  }

  protected save(): void {
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    const v = this.form.getRawValue();
    this.busy.set(true);
    this.api.updateSettings({ quotePrefix: v.quotePrefix, validityDays: Number(v.validityDays), defaultTerms: v.defaultTerms || null }).subscribe({
      next: (s) => this.ref.close(s),
      error: (e: unknown) => {
        const apiError = toApiError(e);
        applyServerErrors(this.form, apiError);
        this.error.set(apiError.message);
        this.busy.set(false);
      },
    });
  }
}

@Component({
  selector: 'app-quotes-page',
  imports: [DatePipe, RouterLink, MatTableModule, MatPaginatorModule, MatFormFieldModule, MatInputModule, MatSelectModule, MatButtonModule, MatProgressBarModule, SalesNav],
  styleUrl: '../crm/crm.scss',
  styles: `
    .chip.Sent {
      background: rgba(36, 87, 230, 0.15);
      color: var(--ah-primary, #2457e6);
    }
    .chip.Accepted {
      background: rgba(46, 125, 50, 0.15);
      color: #2e7d32;
    }
    .chip.Rejected {
      background: rgba(198, 40, 40, 0.12);
      color: #c62828;
    }
    td.num,
    th.num {
      text-align: right;
      white-space: nowrap;
    }
  `,
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <h1>Teklifler</h1>
          <div class="subtitle">Katalogdan veya serbest kalemlerle teklif hazırlayın, e-postayla gönderin, revize edin; kabul edilen teklif bağlı fırsatı kazanılmış yapar.</div>
        </div>
        <div style="display: flex; gap: 8px; flex-wrap: wrap">
          @if (auth.canAdmin()) {
            <button mat-stroked-button type="button" (click)="openSettings()">Ayarlar</button>
          }
          @if (auth.canEdit()) {
            <a mat-flat-button routerLink="/sales/quotes/new">Yeni teklif</a>
          }
        </div>
      </header>
      <app-sales-nav />

      @if (summary(); as s) {
        <div class="kpis">
          <div class="kpi"><span class="n">{{ s.open }}</span><span class="l">Yanıt bekleyen</span></div>
          <div class="kpi"><span class="n">{{ totals(s.openNet) }}</span><span class="l">Bekleyen tutar (KDV hariç)</span></div>
          <div class="kpi" [class.warn]="s.expiringSoon > 0"><span class="n">{{ s.expiringSoon }}</span><span class="l">7 gün içinde süresi dolacak</span></div>
          <div class="kpi" [class.warn]="s.expired > 0"><span class="n">{{ s.expired }}</span><span class="l">Süresi dolmuş</span></div>
          <div class="kpi"><span class="n">{{ totals(s.acceptedNetThisMonth) }}</span><span class="l">Bu ay kabul ({{ s.acceptedThisMonth }})</span></div>
          <div class="kpi"><span class="n">{{ s.drafts }}</span><span class="l">Taslak</span></div>
        </div>
      }

      <div class="toolbar-row">
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Ara (başlık, numara)</mat-label>
          <input matInput [value]="search()" (change)="search.set($any($event.target).value); reload(0)" maxlength="100" />
        </mat-form-field>
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Durum</mat-label>
          <mat-select [value]="status()" (valueChange)="status.set($event); reload(0)">
            <mat-option [value]="null">Tümü (güncel sürümler)</mat-option>
            @for (o of statuses; track o.value) {
              <mat-option [value]="o.value">{{ o.label }}</mat-option>
            }
          </mat-select>
        </mat-form-field>
      </div>

      <div class="table-card">
        @if (loading()) {
          <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" />
        }
        <table mat-table [dataSource]="result()?.items ?? []">
          <ng-container matColumnDef="number">
            <th mat-header-cell *matHeaderCellDef>No</th>
            <td mat-cell *matCellDef="let q"><a [routerLink]="['/sales/quotes', q.id]">{{ q.displayNumber }}</a></td>
          </ng-container>
          <ng-container matColumnDef="title">
            <th mat-header-cell *matHeaderCellDef>Teklif</th>
            <td mat-cell *matCellDef="let q">
              <strong>{{ q.title }}</strong>
              <div class="muted"><a [routerLink]="['/clients', q.clientId]">{{ q.clientName ?? 'Müşteri' }}</a></div>
            </td>
          </ng-container>
          <ng-container matColumnDef="status">
            <th mat-header-cell *matHeaderCellDef>Durum</th>
            <td mat-cell *matCellDef="let q">
              <span class="chip" [class]="'chip ' + q.status">{{ statusLabel(q) }}</span>
              @if (q.isExpired) {
                <div class="overdue">Süresi doldu</div>
              }
            </td>
          </ng-container>
          <ng-container matColumnDef="dates">
            <th mat-header-cell *matHeaderCellDef>Tarih / geçerlilik</th>
            <td mat-cell *matCellDef="let q">{{ q.issueDate | date: 'dd.MM.yyyy' }}<div class="muted">{{ q.validUntil | date: 'dd.MM.yyyy' }}</div></td>
          </ng-container>
          <ng-container matColumnDef="total">
            <th mat-header-cell *matHeaderCellDef class="num">Tutar</th>
            <td mat-cell *matCellDef="let q" class="num">
              {{ money(q.grandTotal, q.currency) }}
              <div class="muted">KDV hariç {{ money(q.netTotal, q.currency) }}</div>
            </td>
          </ng-container>
          <tr mat-header-row *matHeaderRowDef="columns"></tr>
          <tr mat-row *matRowDef="let row; columns: columns"></tr>
        </table>
        @if (result()?.totalCount === 0 && !loading()) {
          <p class="empty-state">Teklif bulunamadı.</p>
        }
        <mat-paginator [length]="result()?.totalCount ?? 0" [pageIndex]="pageIndex()" [pageSize]="pageSize()" [pageSizeOptions]="[20, 50, 100]" (page)="page($event)" />
      </div>
    </section>
  `,
})
export class QuotesPage {
  private readonly api = inject(SalesApi);
  private readonly dialog = inject(MatDialog);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);

  protected readonly columns = ['number', 'title', 'status', 'dates', 'total'];
  protected readonly statuses = entries(quoteStatusLabels);
  protected readonly money = formatMoney;
  protected readonly totals = formatTotals;
  protected readonly result = signal<PagedResult<QuoteListItem> | null>(null);
  protected readonly summary = signal<SalesSummary | null>(null);
  protected readonly search = signal('');
  protected readonly status = signal<QuoteStatus | null>(null);
  protected readonly pageIndex = signal(0);
  protected readonly pageSize = signal(20);
  protected readonly loading = signal(false);

  constructor() {
    this.reload(0);
  }

  protected statusLabel(q: QuoteListItem): string {
    return quoteStatusLabels[q.status];
  }

  protected page(event: PageEvent): void {
    this.pageSize.set(event.pageSize);
    this.reload(event.pageIndex);
  }

  protected reload(pageIndex = this.pageIndex()): void {
    this.pageIndex.set(pageIndex);
    this.loading.set(true);
    forkJoin({
      list: this.api.quotes({ page: pageIndex + 1, pageSize: this.pageSize(), status: this.status(), search: this.search() || null }),
      summary: this.api.summary(),
    }).subscribe({
      next: ({ list, summary }) => {
        this.result.set(list);
        this.summary.set(summary);
        this.loading.set(false);
      },
      error: (e: unknown) => {
        this.notifier.error(toApiError(e));
        this.loading.set(false);
      },
    });
  }

  protected openSettings(): void {
    this.dialog
      .open(SalesSettingsDialog, { width: '560px', maxWidth: '95vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe(() => this.notifier.success('Teklif ayarları kaydedildi.'));
  }
}
