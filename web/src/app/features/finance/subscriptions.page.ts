import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { FormArray, FormBuilder, FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MAT_DIALOG_DATA, MatDialog, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatSelectModule } from '@angular/material/select';
import { RouterLink } from '@angular/router';
import { filter, switchMap } from 'rxjs';
import { toApiError } from '../../core/api/api-error';
import {
  BillingPeriod,
  CURRENCIES,
  FinanceApi,
  InvoiceLineInput,
  Subscription,
  SubscriptionInput,
  SubscriptionStatus,
  calculateInvoice,
  formatAmount,
  periodLabels,
  subscriptionStatusLabels,
  todayIso,
} from '../../core/api/finance-api';
import { ClientsApi } from '../../core/api/resource-api';
import { ProductUnit, VAT_RATES, unitLabels } from '../../core/api/sales-api';
import { AuthService } from '../../core/auth/auth.service';
import { confirm } from '../../shared/confirm-dialog';
import { applyServerErrors, controlError } from '../../shared/form-errors';
import { entries } from '../../shared/labels';
import { LOOKUP_PAGE } from '../../shared/lookups';
import { Notifier } from '../../shared/notifier.service';
import { FinanceNav } from './finance-nav';

type LineForm = FormGroup<{
  description: FormControl<string>;
  quantity: FormControl<number>;
  unit: FormControl<ProductUnit>;
  unitPrice: FormControl<number>;
  discountPercent: FormControl<number | null>;
  vatRate: FormControl<number>;
}>;

@Component({
  selector: 'app-subscription-dialog',
  imports: [ReactiveFormsModule, MatDialogModule, MatFormFieldModule, MatInputModule, MatSelectModule, MatButtonModule, MatCheckboxModule],
  styles: `
    .row {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(150px, 1fr));
      gap: 0 12px;
    }
    .line {
      display: grid;
      grid-template-columns: minmax(180px, 2fr) 80px 100px 110px 80px 80px 36px;
      gap: 6px;
      align-items: start;
    }
    @media (max-width: 760px) {
      .line {
        grid-template-columns: repeat(auto-fit, minmax(110px, 1fr));
      }
    }
  `,
  template: `
    <h2 mat-dialog-title>{{ data ? 'Aboneliği düzenle' : 'Yeni abonelik' }}</h2>
    <form [formGroup]="form" (ngSubmit)="save()" novalidate>
      <mat-dialog-content style="min-width: min(720px, 88vw)">
        @if (error()) {
          <p class="form-error" role="alert">{{ error() }}</p>
        }
        <div class="row">
          <mat-form-field appearance="outline">
            <mat-label>Müşteri</mat-label>
            <mat-select formControlName="clientId" required>
              @for (c of clients(); track c.id) {
                <mat-option [value]="c.id">{{ c.name }}</mat-option>
              }
            </mat-select>
            <mat-error>{{ err('clientId') }}</mat-error>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Başlık</mat-label>
            <input matInput formControlName="title" required maxlength="200" placeholder="Web sitesi bakımı" />
            <mat-error>{{ err('title') }}</mat-error>
          </mat-form-field>
        </div>
        <div class="row">
          <mat-form-field appearance="outline">
            <mat-label>Dönem</mat-label>
            <mat-select formControlName="period">
              @for (p of periods; track p.value) {
                <mat-option [value]="p.value">{{ p.label }}</mat-option>
              }
            </mat-select>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Para birimi</mat-label>
            <mat-select formControlName="currency">
              @for (c of currencies; track c) {
                <mat-option [value]="c">{{ c }}</mat-option>
              }
            </mat-select>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>İlk dönem başlangıcı</mat-label>
            <input matInput type="date" formControlName="startDate" required />
            <mat-hint>Fatura her dönemin ilk günü oluşur.</mat-hint>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Bitiş (son hizmet günü)</mat-label>
            <input matInput type="date" formControlName="endDate" />
            <mat-hint>Boş: süresiz</mat-hint>
          </mat-form-field>
        </div>
        @if (locked()) {
          <p class="muted">İlk fatura kesildiği için başlangıç, dönem ve para birimi değiştirilemez.</p>
        }

        <h3 style="margin: 8px 0">Kalemler (dönem başına, KDV hariç)</h3>
        <div formArrayName="lines">
          @for (line of lines.controls; track line; let i = $index) {
            <div class="line" [formGroupName]="i">
              <mat-form-field appearance="outline" subscriptSizing="dynamic">
                <mat-label>Açıklama</mat-label>
                <input matInput formControlName="description" required maxlength="500" />
              </mat-form-field>
              <mat-form-field appearance="outline" subscriptSizing="dynamic">
                <mat-label>Miktar</mat-label>
                <input matInput type="number" min="0.001" formControlName="quantity" />
              </mat-form-field>
              <mat-form-field appearance="outline" subscriptSizing="dynamic">
                <mat-label>Birim</mat-label>
                <mat-select formControlName="unit">
                  @for (u of units; track u.value) {
                    <mat-option [value]="u.value">{{ u.label }}</mat-option>
                  }
                </mat-select>
              </mat-form-field>
              <mat-form-field appearance="outline" subscriptSizing="dynamic">
                <mat-label>Birim fiyat</mat-label>
                <input matInput type="number" min="0" step="0.01" formControlName="unitPrice" />
              </mat-form-field>
              <mat-form-field appearance="outline" subscriptSizing="dynamic">
                <mat-label>İsk. %</mat-label>
                <input matInput type="number" min="0" max="100" formControlName="discountPercent" />
              </mat-form-field>
              <mat-form-field appearance="outline" subscriptSizing="dynamic">
                <mat-label>KDV</mat-label>
                <mat-select formControlName="vatRate">
                  @for (r of vatRates; track r) {
                    <mat-option [value]="r">%{{ r }}</mat-option>
                  }
                </mat-select>
              </mat-form-field>
              <button mat-button type="button" (click)="lines.removeAt(i)" [disabled]="lines.length === 1" [attr.aria-label]="'Kalem ' + (i + 1) + ' sil'">✕</button>
            </div>
          }
        </div>
        <button mat-stroked-button type="button" (click)="addLine()" style="margin: 8px 0">Kalem ekle</button>

        <div class="row">
          <mat-form-field appearance="outline">
            <mat-label>Genel iskonto (%)</mat-label>
            <input matInput type="number" min="0" max="100" formControlName="discountPercent" />
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Faturaya not</mat-label>
            <input matInput formControlName="notes" maxlength="2000" />
          </mat-form-field>
        </div>
        <mat-checkbox formControlName="autoIssue">Dönem gelince faturayı otomatik kes (kapalıysa taslak oluşur, siz kesersiniz)</mat-checkbox>
        <p><strong>Dönem başına: {{ fmt(totals().grandTotal) }}</strong> <span class="muted">(KDV hariç {{ fmt(totals().netTotal) }})</span></p>
      </mat-dialog-content>
      <mat-dialog-actions align="end">
        <button mat-button type="button" mat-dialog-close>Vazgeç</button>
        <button mat-flat-button type="submit" [disabled]="busy()">Kaydet</button>
      </mat-dialog-actions>
    </form>
  `,
})
export class SubscriptionDialog {
  private readonly api = inject(FinanceApi);
  private readonly clientsApi = inject(ClientsApi);
  private readonly ref = inject<MatDialogRef<SubscriptionDialog, Subscription>>(MatDialogRef);
  private readonly fb = inject(FormBuilder);
  protected readonly data = inject<Subscription | null>(MAT_DIALOG_DATA, { optional: true });
  protected readonly periods = entries(periodLabels);
  protected readonly units = entries(unitLabels);
  protected readonly vatRates = VAT_RATES;
  protected readonly currencies = CURRENCIES;
  protected readonly clients = signal<{ id: string; name: string }[]>([]);
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly locked = signal(!!this.data?.lastInvoicedPeriodStart);

  protected readonly form = this.fb.group({
    clientId: [{ value: this.data?.clientId ?? (null as string | null), disabled: !!this.data }, Validators.required],
    title: [this.data?.title ?? '', [Validators.required, Validators.maxLength(200)]],
    period: [{ value: this.data?.period ?? ('Monthly' as BillingPeriod), disabled: this.locked() }],
    currency: [{ value: this.data?.currency ?? 'TRY', disabled: this.locked() }],
    startDate: [{ value: this.data?.startDate ?? todayIso(), disabled: this.locked() }, Validators.required],
    endDate: [this.data?.endDate ?? (null as string | null)],
    discountPercent: [this.data?.discountPercent ?? (0 as number | null)],
    autoIssue: [this.data?.autoIssue ?? false],
    notes: [this.data?.notes ?? ''],
    lines: this.fb.array<LineForm>([]),
  });
  private readonly values = signal(this.form.getRawValue());
  protected readonly totals = computed(() =>
    calculateInvoice(this.lineInputs(this.values().lines as LineValue[]), Number(this.values().discountPercent) || 0),
  );

  protected get lines(): FormArray<LineForm> {
    return this.form.controls.lines;
  }

  constructor() {
    for (const l of this.data?.lines ?? [{ description: 'Aylık bakım', quantity: 1, unit: 'Month' as ProductUnit, unitPrice: 0, discountPercent: null, vatRate: 20, productId: null }]) {
      this.addLine(l);
    }
    this.values.set(this.form.getRawValue());
    this.form.valueChanges.subscribe(() => this.values.set(this.form.getRawValue()));
    this.clientsApi.list({ ...LOOKUP_PAGE, status: 'Active' }).subscribe({
      next: (r) => {
        const list = r.items.map((c) => ({ id: c.id, name: c.name }));
        if (this.data && !list.some((c) => c.id === this.data!.clientId)) list.push({ id: this.data.clientId, name: this.data.clientName ?? 'Müşteri' });
        this.clients.set(list);
      },
      error: (e: unknown) => this.error.set(toApiError(e).message),
    });
  }

  protected fmt(value: number): string {
    return formatAmount(value, this.values().currency || 'TRY');
  }

  protected err(name: string): string | null {
    return controlError(this.form.get(name));
  }

  protected addLine(l?: Partial<InvoiceLineInput>): void {
    this.lines.push(
      this.fb.nonNullable.group({
        description: [l?.description ?? '', [Validators.required, Validators.maxLength(500)]],
        quantity: [l?.quantity ?? 1, [Validators.required, Validators.min(0.001)]],
        unit: [l?.unit ?? ('Month' as ProductUnit)],
        unitPrice: [l?.unitPrice ?? 0, [Validators.required, Validators.min(0)]],
        discountPercent: this.fb.control<number | null>(l?.discountPercent ?? null),
        vatRate: [l?.vatRate ?? 20],
      }) as LineForm,
    );
  }

  protected save(): void {
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    const v = this.form.getRawValue();
    const input: SubscriptionInput = {
      clientId: v.clientId!,
      title: v.title ?? '',
      period: v.period ?? 'Monthly',
      currency: v.currency,
      startDate: v.startDate!,
      endDate: v.endDate || null,
      discountPercent: v.discountPercent === null ? null : Number(v.discountPercent),
      autoIssue: !!v.autoIssue,
      notes: v.notes || null,
      lines: this.lineInputs(v.lines as LineValue[]),
    };
    this.busy.set(true);
    (this.data ? this.api.updateSubscription(this.data.id, input) : this.api.createSubscription(input)).subscribe({
      next: (s) => this.ref.close(s),
      error: (e: unknown) => {
        const apiError = toApiError(e, { 422: 'Kaydedilemedi: ilk faturadan sonra başlangıç, dönem ve para birimi değişmez.' });
        applyServerErrors(this.form, apiError);
        this.error.set(apiError.message);
        this.busy.set(false);
      },
    });
  }

  private lineInputs(lines: LineValue[]): InvoiceLineInput[] {
    return lines.map((l) => ({
      productId: null,
      description: l.description,
      quantity: Number(l.quantity) || 0,
      unit: l.unit,
      unitPrice: Number(l.unitPrice) || 0,
      discountPercent: l.discountPercent === null || (l.discountPercent as unknown) === '' ? null : Number(l.discountPercent),
      vatRate: Number(l.vatRate),
    }));
  }
}

interface LineValue {
  description: string;
  quantity: number;
  unit: ProductUnit;
  unitPrice: number;
  discountPercent: number | null;
  vatRate: number;
}

@Component({
  selector: 'app-subscriptions-page',
  imports: [DatePipe, RouterLink, MatButtonModule, MatSelectModule, MatFormFieldModule, MatProgressBarModule, FinanceNav],
  styleUrls: ['../crm/crm.scss', './finance.scss'],
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <h1>Abonelikler</h1>
          <div class="subtitle">Bakım, hosting gibi tekrarlayan hizmetler. Her dönemin faturası bir kez oluşur: taslak olarak (siz kesersiniz) ya da otomatik kesilerek. Günlük çalışma 08:00'de.</div>
        </div>
        @if (auth.canEdit()) {
          <button mat-flat-button type="button" (click)="edit(null)">Yeni abonelik</button>
        }
      </header>
      <app-finance-nav />

      <div class="toolbar-row">
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Durum</mat-label>
          <mat-select [value]="status()" (valueChange)="status.set($event); reload()">
            <mat-option [value]="null">Tümü</mat-option>
            @for (s of statuses; track s.value) {
              <mat-option [value]="s.value">{{ s.label }}</mat-option>
            }
          </mat-select>
        </mat-form-field>
      </div>
      @if (loading()) {
        <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" />
      }

      <section class="card scroll">
        <table class="list">
          <thead>
            <tr><th>Abonelik</th><th>Dönem</th><th>Sonraki fatura</th><th class="r">Dönem başına</th><th>Durum</th><th></th></tr>
          </thead>
          <tbody>
            @for (s of items(); track s.id) {
              <tr>
                <td>
                  <strong>{{ s.title }}</strong>
                  <div class="muted"><a [routerLink]="['/finance/clients', s.clientId]">{{ s.clientName ?? 'Müşteri' }}</a>{{ s.autoIssue ? ' · otomatik kesim' : ' · taslak' }}</div>
                  @if (s.lastError) {
                    <div class="overdue">{{ s.lastError }}</div>
                  }
                </td>
                <td>{{ periodLabel(s) }}<div class="muted">{{ s.startDate | date: 'dd.MM.yyyy' }}{{ s.endDate ? ' – ' + (s.endDate | date: 'dd.MM.yyyy') : '' }}</div></td>
                <td>{{ s.nextInvoiceDate ? (s.nextInvoiceDate | date: 'dd.MM.yyyy') : '—' }}</td>
                <td class="r">{{ fmt(s.grossPerPeriod, s.currency) }}<div class="muted">KDV hariç {{ fmt(s.netPerPeriod, s.currency) }}</div></td>
                <td><span [class]="'chip ' + (s.status === 'Active' ? 'Active' : s.status === 'Ended' ? 'Cancelled' : 'Queued')">{{ statusLabel(s) }}</span></td>
                <td style="white-space: nowrap">
                  @if (auth.canEdit()) {
                    @if (isDue(s)) {
                      <button mat-button type="button" (click)="invoiceNow(s)">Şimdi faturala</button>
                    }
                    <button mat-button type="button" (click)="edit(s)">Düzenle</button>
                    @if (s.status === 'Active') {
                      <button mat-button type="button" (click)="act(s, 'pause')">Duraklat</button>
                    }
                    @if (s.status === 'Paused') {
                      <button mat-button type="button" (click)="act(s, 'resume')">Devam</button>
                    }
                    @if (s.status !== 'Ended') {
                      <button mat-button type="button" (click)="end(s)">Bitir</button>
                    }
                  }
                </td>
              </tr>
            } @empty {
              <tr><td colspan="6" class="muted">Abonelik yok. Kabul edilmiş bir teklifteki aylık/yıllık kalemlerden ya da buradan oluşturabilirsiniz.</td></tr>
            }
          </tbody>
        </table>
      </section>
    </section>
  `,
})
export class SubscriptionsPage {
  private readonly api = inject(FinanceApi);
  private readonly dialog = inject(MatDialog);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);
  protected readonly statuses = entries(subscriptionStatusLabels);
  protected readonly items = signal<Subscription[]>([]);
  protected readonly status = signal<SubscriptionStatus | null>(null);
  protected readonly loading = signal(false);

  constructor() {
    this.reload();
  }

  protected fmt(amount: number, currency: string): string {
    return formatAmount(amount, currency);
  }

  protected periodLabel(s: Subscription): string {
    return periodLabels[s.period];
  }

  protected statusLabel(s: Subscription): string {
    return subscriptionStatusLabels[s.status];
  }

  protected isDue(s: Subscription): boolean {
    return s.status === 'Active' && !!s.nextInvoiceDate && s.nextInvoiceDate <= todayIso();
  }

  protected edit(s: Subscription | null): void {
    this.dialog
      .open(SubscriptionDialog, { data: s, width: '820px', maxWidth: '96vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe(() => {
        this.notifier.success('Abonelik kaydedildi.');
        this.reload();
      });
  }

  protected invoiceNow(s: Subscription): void {
    this.api.invoiceSubscriptionNow(s.id).subscribe({
      next: (invoice) => {
        this.notifier.success(invoice.number ? `${invoice.number} kesildi.` : 'Fatura taslağı oluşturuldu.');
        this.reload();
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  protected act(s: Subscription, action: 'pause' | 'resume'): void {
    this.api.subscriptionAction(s.id, action).subscribe({
      next: () => this.reload(),
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  protected end(s: Subscription): void {
    confirm(this.dialog, {
      title: 'Aboneliği bitir',
      message: `"${s.title}" bugün itibarıyla biter; başlamış dönem zaten faturalandıysa yeni fatura oluşmaz.`,
      confirmText: 'Bitir',
    })
      .pipe(
        filter(Boolean),
        switchMap(() => this.api.endSubscription(s.id, todayIso())),
      )
      .subscribe({
        next: () => this.reload(),
        error: (e: unknown) => this.notifier.error(toApiError(e)),
      });
  }

  protected reload(): void {
    this.loading.set(true);
    this.api.subscriptions({ status: this.status() }).subscribe({
      next: (s) => {
        this.items.set(s);
        this.loading.set(false);
      },
      error: (e: unknown) => {
        this.notifier.error(toApiError(e));
        this.loading.set(false);
      },
    });
  }
}
