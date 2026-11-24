import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatButtonToggleModule } from '@angular/material/button-toggle';
import { MatDialog } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { RouterLink } from '@angular/router';
import { filter } from 'rxjs';
import { toApiError } from '../../core/api/api-error';
import { Aging, AutomationStatus, FinanceApi, FinanceSummary, Rate, accountTypeLabels, automationSummaryLabel, formatAmount, formatAmounts, missingLabel, saveBlob, todayIso } from '../../core/api/finance-api';
import { AuthService } from '../../core/auth/auth.service';
import { Notifier } from '../../shared/notifier.service';
import { EInvoiceSettingsDialog, FinanceSettingsDialog, PaymentDialog, PaymentDialogData } from './finance-dialogs';
import { FinanceNav } from './finance-nav';

@Component({
  selector: 'app-finance-overview-page',
  imports: [DatePipe, RouterLink, FormsModule, MatButtonModule, MatButtonToggleModule, MatFormFieldModule, MatInputModule, MatProgressBarModule, FinanceNav],
  styleUrls: ['../crm/crm.scss', './finance.scss'],
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <h1>Finans</h1>
          <div class="subtitle">Fatura, tahsilat, gider ve kasa/banka hareketleri. Bakiyeler para birimi bazında tutulur; TL karşılıkları belge kuruyla hesaplanır.</div>
        </div>
        <div class="actions">
          @if (auth.canAdmin()) {
            <button mat-stroked-button type="button" (click)="openSettings()">Ayarlar</button>
            <button mat-stroked-button type="button" (click)="openEInvoiceSettings()">e-Fatura ayarları</button>
          }
          <button mat-stroked-button type="button" (click)="pay('ClientCollection')">Tahsilat ekle</button>
          <a mat-flat-button routerLink="/finance/invoices/new">Yeni fatura</a>
        </div>
      </header>
      <app-finance-nav />

      @if (loading()) {
        <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" />
      }
      @if (summary(); as s) {
        <div class="kpis">
          <div class="kpi"><span class="n">{{ totals(s.receivable) }}</span><span class="l">Açık alacak</span></div>
          <div class="kpi" [class.warn]="s.overdueInvoices > 0">
            <span class="n">{{ totals(s.overdue) }}</span><span class="l"><a routerLink="/finance/invoices" [queryParams]="{ overdue: true }">Vadesi geçmiş ({{ s.overdueInvoices }} fatura)</a></span>
          </div>
          <div class="kpi"><span class="n">{{ totals(s.payable) }}</span><span class="l">Açık borç (giderler)</span></div>
          <div class="kpi"><span class="n">{{ totals(s.invoicedThisMonth) }}</span><span class="l">Bu ay faturalanan (KDV hariç, iade düşülmüş)</span></div>
          <div class="kpi"><span class="n">{{ totals(s.collectedThisMonth) }}</span><span class="l">Bu ay tahsilat</span></div>
          <div class="kpi"><span class="n">{{ totals(s.expensesThisMonth) }}</span><span class="l">Bu ay gider (KDV dahil)</span></div>
          <div class="kpi"><span class="n">{{ s.draftInvoices }}</span><span class="l">Taslak fatura</span></div>
        </div>

        <section class="card">
          <h2>Kasa ve banka</h2>
          @if (s.accounts.length === 0) {
            <p class="muted">Henüz hesap yok. <a routerLink="/finance/accounts">Kasa / banka hesabı ekleyin</a>.</p>
          } @else {
            <table class="list">
              @for (a of s.accounts; track a.id) {
                <tr>
                  <td>{{ a.name }} <span class="muted">· {{ typeLabels[a.type] }}</span></td>
                  <td class="r" [class.neg]="a.balance < 0">{{ fmt(a.balance, a.currency) }}</td>
                </tr>
              }
            </table>
          }
        </section>
      }

      <section class="card">
        <div class="row-between">
          <h2>Yaşlandırma</h2>
          <mat-button-toggle-group [value]="agingType()" (change)="loadAging($event.value)" aria-label="Yaşlandırma türü">
            <mat-button-toggle value="receivable">Alacaklar</mat-button-toggle>
            <mat-button-toggle value="payable">Borçlar</mat-button-toggle>
          </mat-button-toggle-group>
        </div>
        @if (aging(); as a) {
          @if (a.rows.length === 0) {
            <p class="muted">Açık {{ a.type === 'receivable' ? 'alacak' : 'borç' }} yok.</p>
          } @else {
            <div class="scroll">
              <table class="list">
                <thead>
                  <tr>
                    <th>{{ a.type === 'receivable' ? 'Müşteri' : 'Tedarikçi' }}</th><th class="r">Vadesi gelmemiş</th><th class="r">1–30 gün</th><th class="r">31–60</th>
                    <th class="r">61–90</th><th class="r">90+</th><th class="r">Toplam</th>
                  </tr>
                </thead>
                <tbody>
                  @for (r of a.rows; track r.partyId + r.currency) {
                    <tr>
                      <td>
                        @if (a.type === 'receivable') {
                          <a [routerLink]="['/finance/clients', r.partyId]">{{ r.partyName }}</a>
                        } @else if (r.partyId !== emptyId) {
                          <a [routerLink]="['/finance/suppliers', r.partyId]">{{ r.partyName }}</a>
                        } @else {
                          {{ r.partyName }}
                        }
                      </td>
                      <td class="r">{{ cell(r.current, r.currency) }}</td>
                      <td class="r">{{ cell(r.days1To30, r.currency) }}</td>
                      <td class="r warn-text">{{ cell(r.days31To60, r.currency) }}</td>
                      <td class="r warn-text">{{ cell(r.days61To90, r.currency) }}</td>
                      <td class="r neg">{{ cell(r.over90, r.currency) }}</td>
                      <td class="r"><strong>{{ fmt(r.total, r.currency) }}</strong></td>
                    </tr>
                  }
                </tbody>
                <tfoot>
                  @for (t of a.totals; track t.currency) {
                    <tr>
                      <th>Toplam {{ t.currency }}</th>
                      <th class="r">{{ cell(t.current, t.currency) }}</th>
                      <th class="r">{{ cell(t.days1To30, t.currency) }}</th>
                      <th class="r">{{ cell(t.days31To60, t.currency) }}</th>
                      <th class="r">{{ cell(t.days61To90, t.currency) }}</th>
                      <th class="r">{{ cell(t.over90, t.currency) }}</th>
                      <th class="r">{{ fmt(t.total, t.currency) }}</th>
                    </tr>
                  }
                </tfoot>
              </table>
            </div>
          }
        }
      </section>

      <section class="card">
        <div class="row-between">
          <h2>Otomasyon</h2>
          @if (auth.canAdmin()) {
            <button mat-stroked-button type="button" [disabled]="running()" (click)="runAutomation()">Şimdi çalıştır</button>
          }
        </div>
        @if (automation(); as a) {
          <p>
            Son çalışma: {{ a.lastRunAtUtc ? (a.lastRunAtUtc | date: 'dd.MM.yyyy HH:mm') : 'henüz yok' }}
            <span class="muted">· {{ summaryText(a.lastSummary) }}</span>
          </p>
          <p class="muted">
            Her gün 08:00'de: abonelik faturaları, CRM takip görevleri (7 gün geciken fatura, süresi dolacak teklif, yenilenecek abonelik),
            müşteri hatırlatmaları <strong>{{ a.clientRemindersEnabled ? 'açık' : 'kapalı' }}</strong>,
            ekip özeti <strong>{{ a.teamDigestEnabled ? 'açık' : 'kapalı' }}</strong> (Ayarlar'dan değişir).
          </p>
        }
      </section>

      <section class="card">
        <h2>Muhasebeci için Excel</h2>
        <p class="muted">Faturalar, tahsilat/ödemeler ve giderler (belge tarihine göre) ile güncel cari bakiyeler.</p>
        <div class="actions">
          <mat-form-field appearance="outline" subscriptSizing="dynamic">
            <mat-label>Başlangıç</mat-label>
            <input matInput type="date" [(ngModel)]="from" />
          </mat-form-field>
          <mat-form-field appearance="outline" subscriptSizing="dynamic">
            <mat-label>Bitiş</mat-label>
            <input matInput type="date" [(ngModel)]="to" />
          </mat-form-field>
          <button mat-stroked-button type="button" [disabled]="exporting()" (click)="export()">Excel indir</button>
        </div>
      </section>

      @if (rates().length > 0) {
        <p class="muted">
          TCMB {{ rates()[0].bulletinDate }} bülteni:
          @for (r of rates(); track r.currency) {
            {{ r.currency }} {{ r.suggested.toFixed(4) }}{{ $last ? '' : ' · ' }}
          }
        </p>
      } @else {
        <p class="muted">TCMB kuru henüz alınmadı (Worker çalışınca günlük güncellenir). Dövizli belgelerde kuru elle girebilirsiniz.</p>
      }
    </section>
  `,
})
export class FinanceOverviewPage {
  private readonly api = inject(FinanceApi);
  private readonly dialog = inject(MatDialog);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);
  protected readonly typeLabels = accountTypeLabels;
  protected readonly emptyId = '00000000-0000-0000-0000-000000000000';
  protected readonly totals = formatAmounts;
  protected readonly summary = signal<FinanceSummary | null>(null);
  protected readonly aging = signal<Aging | null>(null);
  protected readonly agingType = signal<'receivable' | 'payable'>('receivable');
  protected readonly rates = signal<Rate[]>([]);
  protected readonly loading = signal(false);
  protected readonly exporting = signal(false);
  protected readonly automation = signal<AutomationStatus | null>(null);
  protected readonly running = signal(false);
  protected from = todayIso().slice(0, 8) + '01';
  protected to = todayIso();

  constructor() {
    this.reload();
    this.api.rates(null).subscribe({ next: (r) => this.rates.set(r), error: () => this.rates.set([]) });
  }

  protected fmt(amount: number, currency: string): string {
    return formatAmount(amount, currency);
  }

  protected cell(amount: number, currency: string): string {
    return amount === 0 ? '' : formatAmount(amount, currency);
  }

  protected loadAging(type: 'receivable' | 'payable'): void {
    this.agingType.set(type);
    this.api.aging(type).subscribe({ next: (a) => this.aging.set(a), error: (e: unknown) => this.notifier.error(toApiError(e)) });
  }

  protected export(): void {
    this.exporting.set(true);
    this.api.exportExcel(this.from || null, this.to || null).subscribe({
      next: (blob) => {
        saveBlob(blob, `muhasebe-${this.from}-${this.to}.xlsx`);
        this.exporting.set(false);
      },
      error: (e: unknown) => {
        this.notifier.error(toApiError(e, { 422: 'Başlangıç tarihi bitişten sonra olamaz.' }));
        this.exporting.set(false);
      },
    });
  }

  protected pay(kind: PaymentDialogData['kind']): void {
    this.dialog
      .open(PaymentDialog, { data: { kind } satisfies PaymentDialogData, width: '680px', maxWidth: '95vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe(() => {
        this.notifier.success('Kaydedildi.');
        this.reload();
      });
  }

  protected openSettings(): void {
    this.dialog
      .open(FinanceSettingsDialog, { width: '560px', maxWidth: '95vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe(() => this.notifier.success('Finans ayarları kaydedildi.'));
  }

  protected summaryText(value: string | null): string {
    return automationSummaryLabel(value);
  }

  protected runAutomation(): void {
    this.running.set(true);
    this.api.runAutomation().subscribe({
      next: (a) => {
        this.automation.set(a);
        this.running.set(false);
        this.notifier.success('Otomasyon çalıştı: ' + automationSummaryLabel(a.lastSummary));
        this.reload();
      },
      error: (e: unknown) => {
        this.running.set(false);
        this.notifier.error(toApiError(e));
      },
    });
  }

  protected openEInvoiceSettings(): void {
    this.dialog
      .open(EInvoiceSettingsDialog, { width: '640px', maxWidth: '95vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe((s) =>
        s.missing.length === 0 ? this.notifier.success('e-Fatura ayarları kaydedildi; gönderime hazır.') : this.notifier.success(`Kaydedildi. Göndermek için eksik: ${s.missing.map(missingLabel).join(', ')}`),
      );
  }

  private reload(): void {
    this.loading.set(true);
    this.api.summary().subscribe({
      next: (s) => {
        this.summary.set(s);
        this.loading.set(false);
      },
      error: (e: unknown) => {
        this.notifier.error(toApiError(e, { 403: 'Finans verilerini görmek için düzenleyici yetkisi gerekir.' }));
        this.loading.set(false);
      },
    });
    this.loadAging(this.agingType());
    this.api.automation().subscribe({ next: (a) => this.automation.set(a), error: () => this.automation.set(null) });
  }
}
