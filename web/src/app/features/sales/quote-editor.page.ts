import { DatePipe, DecimalPipe } from '@angular/common';
import { Component, DestroyRef, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormArray, FormBuilder, FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatDialog } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatSelectModule } from '@angular/material/select';
import { Router, RouterLink } from '@angular/router';
import { Observable, filter, forkJoin, switchMap } from 'rxjs';
import { toApiError } from '../../core/api/api-error';
import { Contact, CrmApi, CrmOpportunity, formatMoney } from '../../core/api/crm-api';
import { FinanceApi } from '../../core/api/finance-api';
import { ClientsApi } from '../../core/api/resource-api';
import {
  Product,
  ProductUnit,
  Quote,
  QuoteInput,
  QuoteLineInput,
  QuoteTotals,
  Recurrence,
  SalesApi,
  VAT_RATES,
  calculateQuote,
  quoteStatusLabels,
  recurrenceLabels,
  unitLabels,
} from '../../core/api/sales-api';
import { AuthService } from '../../core/auth/auth.service';
import { confirm } from '../../shared/confirm-dialog';
import { applyServerErrors, controlError } from '../../shared/form-errors';
import { entries } from '../../shared/labels';
import { LOOKUP_PAGE } from '../../shared/lookups';
import { Notifier } from '../../shared/notifier.service';
import { askReason } from '../crm/crm-dialogs';
import { SalesNav } from './sales-nav';
import { SendQuoteChoice, SendQuoteDialog, SendQuoteDialogData } from './send-quote-dialog';
import { todayInZone } from '../../core/region';

interface NamedRef {
  id: string;
  name: string;
}

type LineForm = FormGroup<{
  productId: FormControl<string | null>;
  description: FormControl<string>;
  quantity: FormControl<number>;
  unit: FormControl<ProductUnit>;
  unitPrice: FormControl<number>;
  discountPercent: FormControl<number | null>;
  vatRate: FormControl<number>;
  recurrence: FormControl<Recurrence>;
}>;

/** Creates and edits draft quotes; shows sent/decided quotes as a printable document with the next actions. */
@Component({
  selector: 'app-quote-editor-page',
  imports: [DatePipe, DecimalPipe, RouterLink, ReactiveFormsModule, MatButtonModule, MatFormFieldModule, MatInputModule, MatSelectModule, MatProgressBarModule, SalesNav],
  styleUrl: '../crm/crm.scss',
  styles: `
    .grid {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(200px, 1fr));
      gap: 0 12px;
    }
    .full {
      grid-column: 1 / -1;
    }
    .card {
      border: 1px solid var(--ah-border, rgba(127, 127, 127, 0.25));
      border-radius: 12px;
      padding: 14px 16px;
      margin-bottom: 16px;
    }
    .card h2 {
      font-size: 1rem;
      margin: 0 0 12px;
    }
    .line {
      display: grid;
      grid-template-columns: minmax(160px, 1.2fr) minmax(200px, 2fr) 90px 110px 130px 90px 90px 120px 120px 40px;
      gap: 8px;
      align-items: start;
      padding: 8px 0;
      border-bottom: 1px solid var(--ah-border, rgba(127, 127, 127, 0.15));
    }
    @media (max-width: 1300px) {
      .line {
        grid-template-columns: repeat(auto-fit, minmax(130px, 1fr));
      }
    }
    .line .amount {
      padding-top: 16px;
      text-align: right;
      font-variant-numeric: tabular-nums;
      white-space: nowrap;
    }
    .actions {
      display: flex;
      gap: 8px;
      flex-wrap: wrap;
      align-items: center;
    }
    .totals {
      margin-left: auto;
      min-width: 280px;
      max-width: 380px;
      border-collapse: collapse;
    }
    .totals td {
      padding: 4px 0;
    }
    .totals td.v {
      text-align: right;
      font-variant-numeric: tabular-nums;
    }
    .totals tr.grand td {
      font-weight: 700;
      border-top: 2px solid currentColor;
      padding-top: 6px;
    }
    .doc {
      background: var(--ah-surface, transparent);
    }
    .doc-head {
      display: flex;
      justify-content: space-between;
      gap: 16px;
      flex-wrap: wrap;
      margin-bottom: 16px;
    }
    .doc table.items {
      width: 100%;
      border-collapse: collapse;
      margin: 12px 0;
    }
    .doc table.items th,
    .doc table.items td {
      padding: 6px 8px;
      border-bottom: 1px solid var(--ah-border, rgba(127, 127, 127, 0.2));
      text-align: left;
      vertical-align: top;
    }
    .doc table.items .r {
      text-align: right;
      white-space: nowrap;
    }
    .pre {
      white-space: pre-line;
    }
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
    @media print {
      .no-print {
        display: none !important;
      }
      .doc {
        border: none;
        color: #000;
      }
      .page {
        padding: 0;
      }
    }
  `,
  template: `
    <section class="page">
      <header class="page-header no-print">
        <div>
          <a routerLink="/sales/quotes" class="muted" style="text-decoration: none">← Teklifler</a>
          <h1>
            {{ quote()?.displayNumber ?? 'Yeni teklif' }}
            @if (quote(); as q) {
              <span class="chip" [class]="'chip ' + q.status" style="font-size: 0.8rem; vertical-align: middle">{{ statusLabels[q.status] }}</span>
              @if (q.isExpired) {
                <span class="overdue" style="font-size: 0.85rem">Süresi doldu</span>
              }
            }
          </h1>
        </div>
        <div class="actions">
          @if (quote(); as q) {
            @if (editable()) {
              <button mat-stroked-button type="button" (click)="preview.set(!preview())">{{ preview() ? 'Düzenlemeye dön' : 'Önizle' }}</button>
            }
            <button mat-stroked-button type="button" (click)="print()">Yazdır / PDF</button>
            @if (auth.canEdit()) {
              @switch (q.status) {
                @case ('Draft') {
                  <button mat-stroked-button type="button" (click)="remove(q)">Sil</button>
                  <button mat-flat-button type="button" [disabled]="busy()" (click)="send(q)">Gönder</button>
                }
                @case ('Sent') {
                  <button mat-stroked-button type="button" (click)="revise(q)">Revize et</button>
                  <button mat-stroked-button type="button" (click)="reject(q)">Reddedildi</button>
                  <button mat-flat-button type="button" (click)="accept(q)">Kabul edildi</button>
                }
                @case ('Rejected') {
                  <button mat-flat-button type="button" (click)="revise(q)">Revize et</button>
                }
                @case ('Accepted') {
                  @if (q.recurringMonthlyNet > 0 || q.recurringYearlyNet > 0) {
                    <button mat-stroked-button type="button" [disabled]="busy()" (click)="startSubscription(q)">Abonelik başlat</button>
                  }
                  <button mat-flat-button type="button" [disabled]="busy()" (click)="invoice(q)">Faturaya dönüştür</button>
                }
              }
            }
          }
          @if (editable() && !preview()) {
            <button mat-flat-button type="submit" form="quote-form" [disabled]="busy()">Kaydet</button>
          }
        </div>
      </header>
      <app-sales-nav />

      @if (loading()) {
        <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" class="no-print" />
      }
      @if (error()) {
        <p class="form-error no-print" role="alert">{{ error() }}</p>
      }

      @if (quote(); as q) {
        @if (q.revisions.length > 1) {
          <p class="muted no-print">
            Sürümler:
            @for (r of q.revisions; track r.id) {
              @if (r.id === q.id) {
                <strong>{{ r.displayNumber }}</strong>
              } @else {
                <a [routerLink]="['/sales/quotes', r.id]">{{ r.displayNumber }}</a>
              }
              ({{ statusLabels[r.status] }}){{ $last ? '' : ' · ' }}
            }
          </p>
        }
        @if (q.decisionNote) {
          <p class="no-print"><strong>{{ q.status === 'Rejected' ? 'Red nedeni' : 'Not' }}:</strong> {{ q.decisionNote }}</p>
        }
      }

      @if (editable() && !preview()) {
        <form [formGroup]="form" id="quote-form" (ngSubmit)="save()" novalidate>
          <section class="card">
            <h2>Teklif bilgileri</h2>
            <div class="grid">
              <mat-form-field appearance="outline" class="full">
                <mat-label>Başlık</mat-label>
                <input matInput formControlName="title" required maxlength="200" />
                <mat-error>{{ err('title') }}</mat-error>
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>Müşteri</mat-label>
                <mat-select formControlName="clientId" required>
                  @for (c of clients(); track c.id) {
                    <mat-option [value]="c.id">{{ c.name }}</mat-option>
                  }
                </mat-select>
                @if (quote()) {
                  <mat-hint>Teklifin müşterisi değiştirilemez.</mat-hint>
                }
                <mat-error>{{ err('clientId') }}</mat-error>
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>Satış fırsatı</mat-label>
                <mat-select formControlName="opportunityId">
                  <mat-option [value]="null">—</mat-option>
                  @for (o of opportunities(); track o.id) {
                    <mat-option [value]="o.id">{{ o.title }}</mat-option>
                  }
                </mat-select>
                <mat-hint>Gönderilince fırsat "Teklif" aşamasına, kabulde "Kazanıldı"ya geçer.</mat-hint>
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>İlgili kişi</mat-label>
                <mat-select [value]="null" (valueChange)="pickContact($event)">
                  <mat-option [value]="null">— elle gir —</mat-option>
                  @for (c of contacts(); track c.id) {
                    <mat-option [value]="c">{{ c.fullName }}{{ c.email ? ' · ' + c.email : '' }}</mat-option>
                  }
                </mat-select>
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>Alıcı adı</mat-label>
                <input matInput formControlName="recipientName" maxlength="100" />
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>Alıcı e-posta</mat-label>
                <input matInput type="email" formControlName="recipientEmail" maxlength="256" />
                <mat-error>{{ err('recipientEmail') }}</mat-error>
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
                <mat-label>Düzenleme tarihi</mat-label>
                <input matInput type="date" formControlName="issueDate" />
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>Geçerlilik</mat-label>
                <input matInput type="date" formControlName="validUntil" />
                <mat-hint>Boş: ayarlardaki gün sayısı.</mat-hint>
                <mat-error>{{ err('validUntil') }}</mat-error>
              </mat-form-field>
            </div>
          </section>

          <section class="card">
            <h2>Kalemler</h2>
            <div formArrayName="lines">
              @for (line of lines.controls; track line; let i = $index) {
                <div class="line" [formGroupName]="i">
                  <mat-form-field appearance="outline" subscriptSizing="dynamic">
                    <mat-label>Katalog</mat-label>
                    <mat-select formControlName="productId" (valueChange)="applyProduct(i, $event)">
                      <mat-option [value]="null">Serbest kalem</mat-option>
                      @for (p of products(); track p.id) {
                        <mat-option [value]="p.id">{{ p.name }}</mat-option>
                      }
                    </mat-select>
                  </mat-form-field>
                  <mat-form-field appearance="outline" subscriptSizing="dynamic">
                    <mat-label>Açıklama</mat-label>
                    <input matInput formControlName="description" required maxlength="500" />
                  </mat-form-field>
                  <mat-form-field appearance="outline" subscriptSizing="dynamic">
                    <mat-label>Miktar</mat-label>
                    <input matInput type="number" min="0.001" step="1" formControlName="quantity" required />
                  </mat-form-field>
                  <mat-form-field appearance="outline" subscriptSizing="dynamic">
                    <mat-label>Birim</mat-label>
                    <mat-select formControlName="unit">
                      @for (o of units; track o.value) {
                        <mat-option [value]="o.value">{{ o.label }}</mat-option>
                      }
                    </mat-select>
                  </mat-form-field>
                  <mat-form-field appearance="outline" subscriptSizing="dynamic">
                    <mat-label>Birim fiyat</mat-label>
                    <input matInput type="number" min="0" step="0.01" formControlName="unitPrice" required />
                  </mat-form-field>
                  <mat-form-field appearance="outline" subscriptSizing="dynamic">
                    <mat-label>İsk. %</mat-label>
                    <input matInput type="number" min="0" max="100" step="1" formControlName="discountPercent" />
                  </mat-form-field>
                  <mat-form-field appearance="outline" subscriptSizing="dynamic">
                    <mat-label>KDV</mat-label>
                    <mat-select formControlName="vatRate">
                      @for (r of vatRates; track r) {
                        <mat-option [value]="r">%{{ r }}</mat-option>
                      }
                    </mat-select>
                  </mat-form-field>
                  <mat-form-field appearance="outline" subscriptSizing="dynamic">
                    <mat-label>Dönem</mat-label>
                    <mat-select formControlName="recurrence">
                      @for (o of recurrences; track o.value) {
                        <mat-option [value]="o.value">{{ o.label }}</mat-option>
                      }
                    </mat-select>
                  </mat-form-field>
                  <div class="amount">{{ money(totals().lines[i]?.net ?? 0) }}</div>
                  <button mat-button type="button" (click)="removeLine(i)" [attr.aria-label]="'Kalem ' + (i + 1) + ' sil'">✕</button>
                </div>
              }
            </div>
            <div class="actions" style="margin-top: 12px">
              <button mat-stroked-button type="button" (click)="addLine()" [disabled]="lines.length >= 100">Kalem ekle</button>
              <span class="muted">Fiyatlar KDV hariç. Aylık/yıllık kalemler dönem başına fiyatlanır.</span>
            </div>
          </section>

          <section class="card">
            <div class="grid">
              <div>
                <mat-form-field appearance="outline" style="width: 100%">
                  <mat-label>Genel iskonto (%)</mat-label>
                  <input matInput type="number" min="0" max="100" step="1" formControlName="discountPercent" />
                </mat-form-field>
                <mat-form-field appearance="outline" style="width: 100%">
                  <mat-label>Notlar (müşteri görür)</mat-label>
                  <textarea matInput formControlName="notes" rows="3" maxlength="2000"></textarea>
                </mat-form-field>
                <mat-form-field appearance="outline" style="width: 100%">
                  <mat-label>Koşullar</mat-label>
                  <textarea matInput formControlName="terms" rows="4" maxlength="4000"></textarea>
                  <mat-hint>Boş bırakılırsa ayarlardaki varsayılan koşullar kullanılır.</mat-hint>
                </mat-form-field>
              </div>
              <div>
                <table class="totals">
                  <tr><td>Ara toplam</td><td class="v">{{ money(totals().subtotal) }}</td></tr>
                  @if (totals().discountTotal > 0) {
                    <tr><td>Genel iskonto</td><td class="v">−{{ money(totals().discountTotal) }}</td></tr>
                  }
                  @for (v of totals().vat; track v.rate) {
                    <tr><td>KDV %{{ v.rate }} ({{ money(v.base) }})</td><td class="v">{{ money(v.vat) }}</td></tr>
                  }
                  <tr class="grand"><td>Genel toplam</td><td class="v">{{ money(totals().grandTotal) }}</td></tr>
                  @if (totals().recurringMonthly > 0) {
                    <tr><td class="muted">Aylık tekrarlayan (KDV hariç)</td><td class="v muted">{{ money(totals().recurringMonthly) }}</td></tr>
                  }
                  @if (totals().recurringYearly > 0) {
                    <tr><td class="muted">Yıllık tekrarlayan (KDV hariç)</td><td class="v muted">{{ money(totals().recurringYearly) }}</td></tr>
                  }
                </table>
              </div>
            </div>
          </section>
        </form>
      } @else if (quote(); as q) {
        <article class="card doc">
          <div class="doc-head">
            <div>
              <div style="font-size: 1.3rem; font-weight: 700">{{ q.agencyName ?? 'Ajans' }}</div>
              <div class="muted">Fiyat teklifi</div>
            </div>
            <div style="text-align: right">
              <div><strong>{{ q.displayNumber }}</strong></div>
              <div>Düzenleme: {{ q.issueDate | date: 'dd.MM.yyyy' }}</div>
              <div>Geçerlilik: {{ q.validUntil | date: 'dd.MM.yyyy' }}</div>
            </div>
          </div>
          <div class="doc-head">
            <div>
              <div class="muted">Sayın</div>
              <div><strong>{{ q.clientName }}</strong></div>
              @if (q.recipientName) {
                <div>{{ q.recipientName }}</div>
              }
              @if (q.recipientEmail) {
                <div class="muted">{{ q.recipientEmail }}</div>
              }
            </div>
          </div>
          <h2 style="margin: 0">{{ q.title }}</h2>
          <table class="items">
            <thead>
              <tr><th>#</th><th>Açıklama</th><th class="r">Miktar</th><th class="r">Birim fiyat</th><th class="r">İsk.</th><th class="r">KDV</th><th class="r">Tutar</th></tr>
            </thead>
            <tbody>
              @for (l of q.lines; track l.id) {
                <tr>
                  <td>{{ l.sortOrder }}</td>
                  <td>{{ l.description }}@if (l.recurrence !== 'None') { <span class="muted"> ({{ recurrenceLabels[l.recurrence].toLowerCase() }})</span> }</td>
                  <td class="r">{{ l.quantity | number: '1.0-3' }} {{ unitLabels[l.unit] }}</td>
                  <td class="r">{{ moneyIn(l.unitPrice, q.currency) }}</td>
                  <td class="r">{{ l.discountPercent > 0 ? '%' + (l.discountPercent | number: '1.0-2') : '' }}</td>
                  <td class="r">%{{ l.vatRate }}</td>
                  <td class="r">{{ moneyIn(l.netAmount, q.currency) }}</td>
                </tr>
              }
            </tbody>
          </table>
          <table class="totals">
            <tr><td>Ara toplam</td><td class="v">{{ moneyIn(q.subtotal, q.currency) }}</td></tr>
            @if (q.discountTotal > 0) {
              <tr><td>Genel iskonto (%{{ q.discountPercent | number: '1.0-2' }})</td><td class="v">−{{ moneyIn(q.discountTotal, q.currency) }}</td></tr>
            }
            @for (v of q.vat; track v.rate) {
              <tr><td>KDV %{{ v.rate }}</td><td class="v">{{ moneyIn(v.vat, q.currency) }}</td></tr>
            }
            <tr class="grand"><td>Genel toplam</td><td class="v">{{ moneyIn(q.grandTotal, q.currency) }}</td></tr>
          </table>
          @if (q.recurringMonthlyNet > 0 || q.recurringYearlyNet > 0) {
            <p class="muted">
              Tekrarlayan kalemler (KDV hariç):
              @if (q.recurringMonthlyNet > 0) {
                {{ moneyIn(q.recurringMonthlyNet, q.currency) }} / ay
              }
              @if (q.recurringYearlyNet > 0) {
                {{ moneyIn(q.recurringYearlyNet, q.currency) }} / yıl
              }
            </p>
          }
          @if (q.notes) {
            <h3>Notlar</h3>
            <p class="pre">{{ q.notes }}</p>
          }
          @if (q.terms) {
            <h3>Koşullar</h3>
            <p class="pre muted">{{ q.terms }}</p>
          }
        </article>
        <p class="muted no-print">
          @if (q.opportunityId) {
            Bağlı fırsat: {{ q.opportunityTitle ?? '—' }} ·
          }
          <a [routerLink]="['/clients', q.clientId]">Müşteri kartı</a>
          @if (q.sentAtUtc) {
            · Gönderim: {{ q.sentAtUtc | date: 'dd.MM.yyyy HH:mm' }}
          }
          @if (q.decidedAtUtc) {
            · Karar: {{ q.decidedAtUtc | date: 'dd.MM.yyyy HH:mm' }}
          }
        </p>
      }
    </section>
  `,
})
export class QuoteEditorPage {
  private readonly api = inject(SalesApi);
  private readonly finance = inject(FinanceApi);
  private readonly crm = inject(CrmApi);
  private readonly clientsApi = inject(ClientsApi);
  private readonly dialog = inject(MatDialog);
  private readonly notifier = inject(Notifier);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  private readonly fb = inject(FormBuilder);
  protected readonly auth = inject(AuthService);

  /** Opportunity to keep selectable even if it is closed (already linked, or passed in the URL). */
  private pendingOpportunity: string | null = null;

  /** Route parameter :id (absent for /sales/quotes/new). */
  readonly id = input<string | undefined>(undefined);
  /** Query parameters for a new quote (e.g. from the client card or the pipeline). */
  readonly clientId = input<string | undefined>(undefined);
  readonly opportunityId = input<string | undefined>(undefined);

  protected readonly statusLabels = quoteStatusLabels;
  protected readonly unitLabels = unitLabels;
  protected readonly recurrenceLabels = recurrenceLabels;
  protected readonly units = entries(unitLabels);
  protected readonly recurrences = entries(recurrenceLabels);
  protected readonly vatRates = VAT_RATES;
  protected readonly currencies = ['TRY', 'USD', 'EUR', 'GBP'];

  protected readonly quote = signal<Quote | null>(null);
  protected readonly clients = signal<NamedRef[]>([]);
  protected readonly products = signal<Product[]>([]);
  protected readonly opportunities = signal<CrmOpportunity[]>([]);
  protected readonly contacts = signal<Contact[]>([]);
  protected readonly loading = signal(false);
  protected readonly busy = signal(false);
  protected readonly preview = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly totals = signal<QuoteTotals>(calculateQuote([], 0));

  protected readonly editable = computed(() => this.auth.canEdit() && (this.quote() === null || this.quote()!.status === 'Draft'));

  protected readonly form = this.fb.group({
    clientId: [null as string | null, Validators.required],
    opportunityId: [null as string | null],
    title: ['', [Validators.required, Validators.maxLength(200)]],
    recipientName: ['', Validators.maxLength(100)],
    recipientEmail: ['', [Validators.email, Validators.maxLength(256)]],
    currency: ['TRY'],
    issueDate: [null as string | null],
    validUntil: [null as string | null],
    discountPercent: [0 as number | null, [Validators.min(0), Validators.max(100)]],
    notes: ['', Validators.maxLength(2000)],
    terms: ['', Validators.maxLength(4000)],
    lines: this.fb.array<LineForm>([]),
  });

  protected get lines(): FormArray<LineForm> {
    return this.form.controls.lines;
  }

  constructor() {
    this.form.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.recalculate());
    this.form.controls.clientId.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((id) => this.loadClientData(id));

    forkJoin({
      clients: this.clientsApi.list({ ...LOOKUP_PAGE, status: 'Active' }),
      products: this.api.products({ page: 1, pageSize: 100 }),
    }).subscribe({
      next: ({ clients, products }) => {
        this.clients.update((current) => mergeRefs(current, clients.items.map((c) => ({ id: c.id, name: c.name }))));
        this.products.set(products.items);
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });

    effect(() => {
      const id = this.id();
      untracked(() => (id ? this.load(id) : this.startNew()));
    });
  }

  protected money(value: number): string {
    return formatMoney(value, this.form.controls.currency.value || 'TRY');
  }

  protected moneyIn(value: number, currency: string): string {
    return formatMoney(value, currency);
  }

  protected err(name: string): string | null {
    return controlError(this.form.get(name));
  }

  protected addLine(values?: Partial<QuoteLineInput>): void {
    this.lines.push(
      this.fb.nonNullable.group({
        productId: this.fb.control<string | null>(values?.productId ?? null),
        description: [values?.description ?? '', [Validators.required, Validators.maxLength(500)]],
        quantity: [values?.quantity ?? 1, [Validators.required, Validators.min(0.001)]],
        unit: [values?.unit ?? ('Piece' as ProductUnit)],
        unitPrice: [values?.unitPrice ?? 0, [Validators.required, Validators.min(0)]],
        discountPercent: this.fb.control<number | null>(values?.discountPercent ?? null, [Validators.min(0), Validators.max(100)]),
        vatRate: [values?.vatRate ?? 20],
        recurrence: [values?.recurrence ?? ('None' as Recurrence)],
      }) as LineForm,
    );
  }

  protected removeLine(index: number): void {
    this.lines.removeAt(index);
  }

  protected applyProduct(index: number, productId: string | null): void {
    const product = this.products().find((p) => p.id === productId);
    if (!product) {
      return;
    }
    if (product.currency !== this.form.controls.currency.value) {
      this.notifier.error(`"${product.name}" fiyatı ${product.currency}; teklif ${this.form.controls.currency.value}. Fiyatı kontrol edin.`);
    }
    this.lines.at(index).patchValue({
      description: product.name,
      unit: product.unit,
      unitPrice: product.unitPrice,
      vatRate: product.vatRate,
      recurrence: product.recurrence,
    });
  }

  protected pickContact(contact: Contact | null): void {
    if (contact) {
      this.form.patchValue({ recipientName: contact.fullName, recipientEmail: contact.email ?? '' });
    }
  }

  protected save(after?: (q: Quote) => void): void {
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      this.notifier.error('Formdaki hataları düzeltin.');
      return;
    }
    this.persist().subscribe({
      next: (q) => (after ? after(q) : this.notifier.success('Teklif kaydedildi.')),
    });
  }

  protected send(q: Quote): void {
    const proceed = (current: Quote) =>
      this.dialog
        .open<SendQuoteDialog, SendQuoteDialogData, SendQuoteChoice>(SendQuoteDialog, {
          data: { displayNumber: current.displayNumber, recipientEmail: current.recipientEmail },
          width: '520px',
          maxWidth: '95vw',
        })
        .afterClosed()
        .pipe(
          filter((c): c is SendQuoteChoice => !!c),
          switchMap((c) => this.api.send(current.id, c.sendEmail, c.to, c.message)),
        )
        .subscribe({
          next: (result) => {
            this.setQuote(result.quote);
            if (result.emailError) {
              this.notifier.error('Teklif gönderildi olarak işaretlendi ancak e-posta gönderilemedi. Yazdırıp elle iletebilirsiniz.');
            } else {
              this.notifier.success(result.emailSent ? 'Teklif e-postayla gönderildi.' : 'Teklif gönderildi olarak işaretlendi.');
            }
          },
          error: (e: unknown) => this.notifier.error(toApiError(e, { 422: 'Teklif gönderilemedi: kalem ve alıcı e-postası olmalı.' })),
        });

    if (this.form.dirty) {
      this.save((saved) => proceed(saved));
    } else {
      proceed(q);
    }
  }

  protected accept(q: Quote): void {
    confirm(this.dialog, {
      title: 'Teklif kabul edildi',
      message: q.opportunityId
        ? `${q.displayNumber} kabul edildi olarak işaretlenecek ve bağlı fırsat "Kazanıldı" olacak.`
        : `${q.displayNumber} kabul edildi olarak işaretlenecek.`,
      confirmText: 'Kabul edildi',
    })
      .pipe(
        filter(Boolean),
        switchMap(() => this.api.accept(q.id, null)),
      )
      .subscribe({
        next: (updated) => {
          this.setQuote(updated);
          this.notifier.success('Teklif kabul edildi.');
        },
        error: (e: unknown) => this.notifier.error(toApiError(e)),
      });
  }

  protected reject(q: Quote): void {
    askReason(this.dialog, { title: 'Teklif reddedildi', message: `${q.displayNumber} neden reddedildi?`, confirmText: 'Reddedildi' })
      .pipe(
        filter((r): r is string => !!r),
        switchMap((reason) => this.api.reject(q.id, reason)),
      )
      .subscribe({
        next: (updated) => this.setQuote(updated),
        error: (e: unknown) => this.notifier.error(toApiError(e)),
      });
  }

  protected revise(q: Quote): void {
    this.api.revise(q.id).subscribe({
      next: (revision) => {
        this.notifier.success(`${revision.displayNumber} taslağı oluşturuldu.`);
        void this.router.navigate(['/sales/quotes', revision.id]);
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  /** Turns the accepted quote's monthly/yearly lines into subscriptions starting next month (editable afterwards). */
  protected startSubscription(q: Quote): void {
    const [year, month] = todayInZone().split('-').map(Number); // the agency's calendar month
    const start = new Date(Date.UTC(year, month, 1)).toISOString().slice(0, 10); // first day of the next month
    confirm(this.dialog, {
      title: 'Abonelik başlat',
      message: `${q.displayNumber} teklifindeki aylık/yıllık kalemlerden abonelik oluşturulacak. İlk dönem ${start.split('-').reverse().join('.')} tarihinde başlar ve taslak fatura oluşur; Abonelikler sayfasından değiştirebilirsiniz. Tekliften kestiğiniz ilk faturada bu dönemin kalemleri varsa çift faturalamamaya dikkat edin.`,
      confirmText: 'Oluştur',
    })
      .pipe(
        filter(Boolean),
        switchMap(() => this.finance.subscriptionsFromQuote(q.id, start, false)),
      )
      .subscribe({
        next: (created) => {
          this.notifier.success(`${created.length} abonelik oluşturuldu.`);
          void this.router.navigate(['/finance/subscriptions']);
        },
        error: (e: unknown) => this.notifier.error(toApiError(e)),
      });
  }

  /** Creates a draft invoice from the accepted quote; warns when this quote was invoiced before. */
  protected invoice(q: Quote): void {
    this.busy.set(true);
    this.finance.invoices({ quoteId: q.id, pageSize: 5 }).subscribe({
      next: (existing) => {
        this.busy.set(false);
        const active = existing.items.filter((i) => i.status !== 'Cancelled');
        const create = () =>
          this.finance.createFromQuote(q.id).subscribe({
            next: (inv) => {
              this.notifier.success('Fatura taslağı oluşturuldu; kontrol edip kesin.');
              void this.router.navigate(['/finance/invoices', inv.id]);
            },
            error: (e: unknown) => this.notifier.error(toApiError(e, { 422: 'Fatura oluşturulamadı (dövizli teklifte TCMB kuru yoksa faturayı elle oluşturun).' })),
          });
        if (active.length === 0) {
          create();
          return;
        }
        confirm(this.dialog, {
          title: 'Bu teklif zaten faturalandı',
          message: `Bu tekliften ${active.map((i) => i.number ?? 'taslak').join(', ')} oluşturulmuş. Yine de yeni bir fatura taslağı oluşturulsun mu?`,
          confirmText: 'Yeni taslak',
        })
          .pipe(filter(Boolean))
          .subscribe(() => create());
      },
      error: (e: unknown) => {
        this.busy.set(false);
        this.notifier.error(toApiError(e, { 403: 'Fatura oluşturmak için düzenleyici yetkisi gerekir.' }));
      },
    });
  }

  protected remove(q: Quote): void {
    confirm(this.dialog, {
      title: 'Taslağı sil',
      message: q.revision > 0 ? `${q.displayNumber} silinecek; önceki sürüm eski durumuna döner.` : `${q.displayNumber} kalıcı olarak silinecek.`,
      confirmText: 'Sil',
    })
      .pipe(
        filter(Boolean),
        switchMap(() => this.api.deleteQuote(q.id)),
      )
      .subscribe({
        next: () => {
          this.notifier.success('Taslak silindi.');
          const previous = q.revision > 0 ? q.revisions[q.revisions.length - 2] : undefined;
          void this.router.navigate(previous ? ['/sales/quotes', previous.id] : ['/sales/quotes']);
        },
        error: (e: unknown) => this.notifier.error(toApiError(e)),
      });
  }

  protected print(): void {
    if (this.editable() && !this.preview()) {
      this.preview.set(true);
      setTimeout(() => window.print(), 50);
      return;
    }
    window.print();
  }

  private persist(): Observable<Quote> {
    const v = this.form.getRawValue();
    const input: QuoteInput = {
      clientId: v.clientId ?? '',
      opportunityId: v.opportunityId,
      title: v.title ?? '',
      recipientName: v.recipientName || null,
      recipientEmail: v.recipientEmail || null,
      currency: v.currency,
      issueDate: v.issueDate || null,
      validUntil: v.validUntil || null,
      discountPercent: numberOrNull(v.discountPercent),
      notes: v.notes || null,
      terms: v.terms || null,
      lines: this.lineInputs(),
    };
    const existing = this.quote();
    this.busy.set(true);
    this.error.set(null);
    return new Observable<Quote>((subscriber) => {
      (existing ? this.api.updateQuote(existing.id, input) : this.api.createQuote(input)).subscribe({
        next: (saved) => {
          this.busy.set(false);
          this.form.markAsPristine();
          if (!existing) {
            void this.router.navigate(['/sales/quotes', saved.id], { replaceUrl: true });
          } else {
            this.setQuote(saved);
          }
          subscriber.next(saved);
          subscriber.complete();
        },
        error: (e: unknown) => {
          const apiError = toApiError(e, { 404: 'Müşteri, fırsat veya teklif bulunamadı.', 422: 'Teklif kaydedilemedi (kurallara uymuyor).' });
          applyServerErrors(this.form, apiError);
          this.error.set(apiError.message);
          this.notifier.error(apiError);
          this.busy.set(false);
          subscriber.complete();
        },
      });
    });
  }

  private lineInputs(): QuoteLineInput[] {
    return this.lines.getRawValue().map((l) => ({
      productId: l.productId,
      description: l.description,
      quantity: Number(l.quantity) || 0,
      unit: l.unit,
      unitPrice: Number(l.unitPrice) || 0,
      discountPercent: numberOrNull(l.discountPercent),
      vatRate: Number(l.vatRate),
      recurrence: l.recurrence,
    }));
  }

  private recalculate(): void {
    this.totals.set(calculateQuote(this.lineInputs(), Number(this.form.controls.discountPercent.value) || 0));
  }

  private startNew(): void {
    this.quote.set(null);
    this.lines.clear();
    this.form.reset({ currency: 'TRY', discountPercent: 0, clientId: this.clientId() ?? null, opportunityId: null });
    this.form.controls.clientId.enable();
    this.addLine();
    this.api.settings().subscribe((s) => {
      if (!this.form.controls.terms.value && s.defaultTerms) {
        this.form.controls.terms.setValue(s.defaultTerms);
      }
    });
    const opp = this.opportunityId();
    if (opp) {
      this.pendingOpportunity = opp;
      this.form.controls.opportunityId.setValue(opp);
    }
    this.form.markAsPristine();
  }

  private load(id: string): void {
    this.loading.set(true);
    this.api.quote(id).subscribe({
      next: (q) => {
        this.setQuote(q);
        this.loading.set(false);
      },
      error: (e: unknown) => {
        this.error.set(toApiError(e, { 404: 'Teklif bulunamadı.' }).message);
        this.loading.set(false);
      },
    });
  }

  private setQuote(q: Quote): void {
    this.quote.set(q);
    this.preview.set(false);
    this.clients.update((current) => mergeRefs(current, [{ id: q.clientId, name: q.clientName ?? 'Müşteri' }]));
    this.pendingOpportunity = q.opportunityId;
    this.lines.clear({ emitEvent: false });
    for (const l of q.lines) {
      this.addLine(l);
    }
    this.form.patchValue({
      clientId: q.clientId,
      opportunityId: q.opportunityId,
      title: q.title,
      recipientName: q.recipientName ?? '',
      recipientEmail: q.recipientEmail ?? '',
      currency: q.currency,
      issueDate: q.issueDate,
      validUntil: q.validUntil,
      discountPercent: q.discountPercent,
      notes: q.notes ?? '',
      terms: q.terms ?? '',
    });
    this.form.controls.clientId.disable({ emitEvent: false });
    this.form.markAsPristine();
    this.recalculate();
  }

  private loadClientData(clientId: string | null): void {
    if (!clientId) {
      this.opportunities.set([]);
      this.contacts.set([]);
      return;
    }
    forkJoin({
      opportunities: this.crm.opportunities({ clientId, includeClosed: false, page: 1, pageSize: 100 }),
      contacts: this.crm.contacts(clientId),
    }).subscribe({
        next: ({ opportunities, contacts }) => {
          const list = opportunities.items;
          const keep = this.pendingOpportunity;
          if (keep && !list.some((o) => o.id === keep)) {
            // a closed or foreign opportunity linked earlier stays visible as-is
            list.push({ id: keep, title: this.quote()?.opportunityTitle ?? 'Bağlı fırsat' } as CrmOpportunity);
          }
          this.opportunities.set(list);
          this.contacts.set(contacts);
          if (!this.quote()) {
            const primary = contacts.find((c) => c.isPrimary);
            if (primary && !this.form.controls.recipientEmail.value) {
              this.form.patchValue({ recipientName: primary.fullName, recipientEmail: primary.email ?? '' });
            }
          }
        },
        error: () => {
          this.opportunities.set([]);
          this.contacts.set([]);
        },
      });
  }
}

function numberOrNull(value: unknown): number | null {
  return value === null || value === undefined || value === '' ? null : Number(value);
}

function mergeRefs(current: NamedRef[], extra: NamedRef[]): NamedRef[] {
  const map = new Map(current.map((c) => [c.id, c]));
  for (const e of extra) {
    if (!map.has(e.id)) map.set(e.id, e);
  }
  return [...map.values()].sort((a, b) => a.name.localeCompare(b.name, 'tr'));
}
