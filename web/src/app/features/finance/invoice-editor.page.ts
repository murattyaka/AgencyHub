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
import {
  CURRENCIES,
  EDocument,
  FinanceApi,
  Invoice,
  InvoiceInput,
  InvoiceLineInput,
  calculateInvoice,
  eDocumentStatusLabels,
  eDocumentTypeLabels,
  formatAmount,
  saveBlob,
  invoiceStatusLabels,
  paymentKindLabels,
  ReminderStage,
  reminderStageLabels,
  todayIso,
} from '../../core/api/finance-api';
import { ClientsApi } from '../../core/api/resource-api';
import { Product, ProductUnit, QuoteTotals, SalesApi, VAT_RATES, unitLabels } from '../../core/api/sales-api';
import { AuthService } from '../../core/auth/auth.service';
import { confirm } from '../../shared/confirm-dialog';
import { applyServerErrors, controlError } from '../../shared/form-errors';
import { entries } from '../../shared/labels';
import { LOOKUP_PAGE } from '../../shared/lookups';
import { Notifier } from '../../shared/notifier.service';
import { askReason } from '../crm/crm-dialogs';
import { PaymentDialog, PaymentDialogData } from './finance-dialogs';
import { FinanceNav } from './finance-nav';

type LineForm = FormGroup<{
  productId: FormControl<string | null>;
  description: FormControl<string>;
  quantity: FormControl<number>;
  unit: FormControl<ProductUnit>;
  unitPrice: FormControl<number>;
  discountPercent: FormControl<number | null>;
  vatRate: FormControl<number>;
}>;

/** Edits draft invoices (and return drafts); shows issued/cancelled invoices as a printable document. */
@Component({
  selector: 'app-invoice-editor-page',
  imports: [DatePipe, DecimalPipe, RouterLink, ReactiveFormsModule, MatButtonModule, MatFormFieldModule, MatInputModule, MatSelectModule, MatProgressBarModule, FinanceNav],
  styleUrls: ['../crm/crm.scss', './finance.scss'],
  styles: `
    .grid {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(200px, 1fr));
      gap: 0 12px;
    }
    .full {
      grid-column: 1 / -1;
    }
    .line {
      display: grid;
      grid-template-columns: minmax(160px, 1.2fr) minmax(200px, 2fr) 90px 110px 130px 90px 90px 120px 40px;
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
      white-space: nowrap;
    }
    .totals {
      margin-left: auto;
      min-width: 280px;
      max-width: 400px;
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
    .stamp {
      font-size: 1.4rem;
      font-weight: 800;
      color: #c62828;
      border: 3px solid #c62828;
      display: inline-block;
      padding: 2px 12px;
      transform: rotate(-4deg);
    }
  `,
  template: `
    <section class="page">
      <header class="page-header no-print">
        <div>
          <a routerLink="/finance/invoices" class="muted" style="text-decoration: none">← Faturalar</a>
          <h1>
            {{ heading() }}
            @if (invoice(); as i) {
              <span [class]="'chip ' + i.status" style="font-size: 0.8rem; vertical-align: middle">{{ statusLabels[i.status] }}</span>
              @if (i.isOverdue) {
                <span class="overdue" style="font-size: 0.85rem">Vadesi geçti</span>
              }
            }
          </h1>
        </div>
        <div class="actions">
          @if (invoice(); as i) {
            <button mat-stroked-button type="button" (click)="print()">Yazdır / PDF</button>
            @if (auth.canEdit()) {
              @if (i.status === 'Draft') {
                <button mat-stroked-button type="button" (click)="remove(i)">Sil</button>
                <button mat-flat-button type="button" [disabled]="busy()" (click)="issue(i)">Faturayı kes</button>
              }
              @if (i.status === 'Issued' && i.kind === 'Sales') {
                @if (i.openAmount > 0) {
                  <button mat-flat-button type="button" (click)="collect(i)">Tahsilat ekle</button>
                }
                @if (i.returnedAmount < i.grandTotal) {
                  <button mat-stroked-button type="button" (click)="createReturn(i)">İade faturası</button>
                }
              }
              @if (i.status === 'Issued' && auth.canAdmin()) {
                <button mat-stroked-button type="button" (click)="cancel(i)">İptal et</button>
              }
            }
          }
          @if (editable()) {
            <button mat-stroked-button type="submit" form="invoice-form" [disabled]="busy()">Taslağı kaydet</button>
          }
        </div>
      </header>
      <app-finance-nav />

      @if (loading()) {
        <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" class="no-print" />
      }
      @if (error()) {
        <p class="form-error no-print" role="alert">{{ error() }}</p>
      }

      @if (editable()) {
        <form [formGroup]="form" id="invoice-form" (ngSubmit)="save()" novalidate>
          <section class="card">
            <h2>{{ invoice()?.kind === 'Return' ? 'İade faturası · ' + (invoice()?.originalInvoiceNumber ?? '') : 'Fatura bilgileri' }}</h2>
            <div class="grid">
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
                <mat-label>Para birimi</mat-label>
                <mat-select formControlName="currency">
                  @for (c of currencies; track c) {
                    <mat-option [value]="c">{{ c }}</mat-option>
                  }
                </mat-select>
              </mat-form-field>
              @if (form.controls.currency.value !== 'TRY') {
                <mat-form-field appearance="outline">
                  <mat-label>Kur (1 {{ form.controls.currency.value }} = ? TL)</mat-label>
                  <input matInput type="number" step="0.0001" min="0" formControlName="exchangeRate" />
                  <mat-hint>{{ rateHint() }}</mat-hint>
                </mat-form-field>
              }
              <mat-form-field appearance="outline">
                <mat-label>Fatura tarihi</mat-label>
                <input matInput type="date" formControlName="issueDate" />
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>Vade</mat-label>
                <input matInput type="date" formControlName="dueDate" />
                <mat-hint>Boş: ayarlardaki vade günü.</mat-hint>
                <mat-error>{{ err('dueDate') }}</mat-error>
              </mat-form-field>
            </div>
          </section>

          <section class="card" formGroupName="billing">
            <h2>Fatura adresi</h2>
            <div class="grid">
              <mat-form-field appearance="outline" class="full">
                <mat-label>Unvan / ad soyad</mat-label>
                <input matInput formControlName="legalName" required maxlength="200" />
                <mat-error>{{ err('billing.legalName') }}</mat-error>
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>VKN / TCKN</mat-label>
                <input matInput formControlName="taxNumber" maxlength="11" inputmode="numeric" />
                <mat-error>{{ err('billing.taxNumber') }}</mat-error>
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>Vergi dairesi</mat-label>
                <input matInput formControlName="taxOffice" maxlength="100" />
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>İl</mat-label>
                <input matInput formControlName="city" maxlength="100" />
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>E-posta</mat-label>
                <input matInput type="email" formControlName="email" maxlength="256" />
                <mat-error>{{ err('billing.email') }}</mat-error>
              </mat-form-field>
              <mat-form-field appearance="outline" class="full">
                <mat-label>Adres</mat-label>
                <textarea matInput formControlName="address" rows="2" maxlength="500"></textarea>
              </mat-form-field>
            </div>
            <p class="muted" style="margin: 0">İlk kesilen faturada bu bilgiler müşterinin cari kartına kaydedilir.</p>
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
                  <div class="amount">{{ money(totals().lines[i]?.net ?? 0) }}</div>
                  <button mat-button type="button" (click)="lines.removeAt(i)" [attr.aria-label]="'Kalem ' + (i + 1) + ' sil'">✕</button>
                </div>
              }
            </div>
            <div class="actions" style="margin-top: 12px">
              <button mat-stroked-button type="button" (click)="addLine()" [disabled]="lines.length >= 100">Kalem ekle</button>
              <span class="muted">Fiyatlar KDV hariç.</span>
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
                  <mat-label>Açıklama (faturada görünür)</mat-label>
                  <textarea matInput formControlName="notes" rows="3" maxlength="2000"></textarea>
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
                  @if (form.controls.currency.value !== 'TRY' && form.controls.exchangeRate.value) {
                    <tr><td class="muted">TL karşılığı</td><td class="v muted">{{ tl(totals().grandTotal) }}</td></tr>
                  }
                </table>
              </div>
            </div>
          </section>
        </form>
      } @else if (invoice(); as i) {
        <article class="card doc">
          <div class="doc-head">
            <div>
              <div style="font-size: 1.3rem; font-weight: 700">{{ i.agencyName ?? 'Ajans' }}</div>
              <div class="muted">{{ i.kind === 'Return' ? 'İade faturası' : 'Fatura' }}</div>
            </div>
            <div style="text-align: right">
              <div><strong>{{ i.number ?? 'TASLAK' }}</strong></div>
              <div>Tarih: {{ i.issueDate | date: 'dd.MM.yyyy' }}</div>
              @if (i.kind === 'Sales') {
                <div>Vade: {{ i.dueDate | date: 'dd.MM.yyyy' }}</div>
              }
              @if (i.originalInvoiceNumber) {
                <div>İade edilen: <a [routerLink]="['/finance/invoices', i.originalInvoiceId]">{{ i.originalInvoiceNumber }}</a></div>
              }
            </div>
          </div>
          @if (i.status === 'Cancelled') {
            <p><span class="stamp">İPTAL</span> <span class="muted">{{ i.cancelReason }}</span></p>
          }
          <div class="doc-head">
            <div>
              <div class="muted">Sayın</div>
              <div><strong>{{ i.billingName }}</strong></div>
              @if (i.billingAddress) {
                <div class="pre">{{ i.billingAddress }}{{ i.billingCity ? ' / ' + i.billingCity : '' }}</div>
              }
              @if (i.taxNumber) {
                <div>{{ i.taxOffice ? i.taxOffice + ' V.D. · ' : '' }}{{ i.taxNumber.length === 11 ? 'TCKN' : 'VKN' }} {{ i.taxNumber }}</div>
              }
            </div>
          </div>
          <table class="items">
            <thead>
              <tr><th>#</th><th>Açıklama</th><th class="r">Miktar</th><th class="r">Birim fiyat</th><th class="r">İsk.</th><th class="r">KDV</th><th class="r">Tutar</th></tr>
            </thead>
            <tbody>
              @for (l of i.lines; track l.id) {
                <tr>
                  <td>{{ l.sortOrder }}</td>
                  <td>{{ l.description }}</td>
                  <td class="r">{{ l.quantity | number: '1.0-3' }} {{ unitLabels[l.unit] }}</td>
                  <td class="r">{{ fmt(l.unitPrice, i.currency) }}</td>
                  <td class="r">{{ l.discountPercent > 0 ? '%' + (l.discountPercent | number: '1.0-2') : '' }}</td>
                  <td class="r">%{{ l.vatRate }}</td>
                  <td class="r">{{ fmt(l.netAmount, i.currency) }}</td>
                </tr>
              }
            </tbody>
          </table>
          <table class="totals">
            <tr><td>Ara toplam</td><td class="v">{{ fmt(i.subtotal, i.currency) }}</td></tr>
            @if (i.discountTotal > 0) {
              <tr><td>Genel iskonto (%{{ i.discountPercent | number: '1.0-2' }})</td><td class="v">−{{ fmt(i.discountTotal, i.currency) }}</td></tr>
            }
            @for (v of i.vat; track v.rate) {
              <tr><td>KDV %{{ v.rate }} (matrah {{ fmt(v.base, i.currency) }})</td><td class="v">{{ fmt(v.vat, i.currency) }}</td></tr>
            }
            <tr class="grand"><td>Genel toplam</td><td class="v">{{ fmt(i.grandTotal, i.currency) }}</td></tr>
            @if (i.currency !== 'TRY') {
              <tr><td class="muted">Kur {{ i.exchangeRate | number: '1.4-4' }} · TL karşılığı</td><td class="v muted">{{ fmt(i.grandTotalBase, 'TRY') }}</td></tr>
            }
          </table>
          @if (i.notes) {
            <p class="pre">{{ i.notes }}</p>
          }
          @if (i.footerNotes) {
            <p class="pre muted">{{ i.footerNotes }}</p>
          }
        </article>

        @if (i.status !== 'Draft') {
          <section class="card no-print">
            <div class="row-between">
              <h2>e-Fatura / e-Arşiv</h2>
              <button mat-button type="button" (click)="loadEDocument(i.id)">Yenile</button>
            </div>
            @if (eDoc(); as d) {
              <p>
                <span [class]="'chip ' + d.status">{{ eStatus[d.status] }}</span>
                @if (d.type) {
                  {{ eType[d.type] }} · {{ d.profileId }}
                }
                @if (d.officialNumber) {
                  · <strong>{{ d.officialNumber }}</strong>
                }
              </p>
              <p class="muted">
                ETTN {{ d.ettn }}
                @if (d.receiverAlias) {
                  · alıcı etiketi {{ d.receiverAlias }}
                }
                @if (d.submittedAtUtc) {
                  · gönderim {{ d.submittedAtUtc | date: 'dd.MM.yyyy HH:mm' }}
                }
                @if (d.status === 'Queued' && d.nextAttemptAtUtc) {
                  · sıradaki deneme {{ d.nextAttemptAtUtc | date: 'HH:mm' }} ({{ d.attempts }} deneme)
                }
                @if (d.cancelRequestedAtUtc && d.status !== 'Cancelled') {
                  · iptal talebi işleniyor
                }
              </p>
              @if (d.lastError) {
                <p class="form-error">{{ d.lastError }}</p>
              }
              <div class="actions">
                @if (d.officialNumber) {
                  <button mat-stroked-button type="button" (click)="downloadXml(i, d.officialNumber)">UBL XML indir</button>
                }
                @if (d.status === 'Failed' && auth.canEdit() && i.status === 'Issued') {
                  <button mat-flat-button type="button" (click)="sendEDocument(i)">Yeniden gönder</button>
                }
                @if (d.type === 'EArchive' && (d.status === 'Submitted' || d.status === 'Delivered') && !d.cancelRequestedAtUtc && auth.canAdmin()) {
                  <button mat-stroked-button type="button" (click)="cancelEDocument(i)">e-Arşivi iptal et</button>
                }
              </div>
            } @else {
              <p class="muted">Bu fatura henüz e-belge olarak gönderilmedi. Alıcı e-Fatura mükellefiyse e-Fatura, değilse e-Arşiv olarak gider.</p>
              @if (i.status === 'Issued' && auth.canEdit()) {
                <button mat-flat-button type="button" [disabled]="busy()" (click)="sendEDocument(i)">e-Belge olarak gönder</button>
              }
            }
          </section>
        }
        @if (i.kind === 'Sales' && i.status !== 'Draft') {
          <section class="card no-print">
            <h2>Tahsilat durumu</h2>
            <p>
              Tahsil edilen {{ fmt(i.paidAmount, i.currency) }}
              @if (i.returnedAmount > 0) {
                · iade {{ fmt(i.returnedAmount, i.currency) }}
              }
              · <strong [class.neg]="i.isOverdue">açık {{ fmt(i.openAmount, i.currency) }}</strong>
            </p>
            @if (i.payments.length > 0 || i.returns.length > 0) {
              <table class="list">
                @for (p of i.payments; track p.id) {
                  <tr [class.muted]="p.status === 'Cancelled'">
                    <td>{{ p.date | date: 'dd.MM.yyyy' }}</td>
                    <td><a [routerLink]="['/finance/payments', p.id]">{{ p.number ?? kindLabel(p.kind) }}</a>{{ p.status === 'Cancelled' ? ' (iptal)' : '' }}</td>
                    <td class="r">{{ fmt(p.amount, i.currency) }}</td>
                  </tr>
                }
                @for (r of i.returns; track r.id) {
                  <tr [class.muted]="r.status !== 'Issued'">
                    <td>{{ r.date | date: 'dd.MM.yyyy' }}</td>
                    <td><a [routerLink]="['/finance/invoices', r.id]">{{ r.number ?? 'İade taslağı' }}</a> · iade{{ r.status === 'Cancelled' ? ' (iptal)' : '' }}</td>
                    <td class="r">{{ fmt(r.amount, i.currency) }}</td>
                  </tr>
                }
              </table>
            }
          </section>
        }
        <p class="muted no-print">
          <a [routerLink]="['/finance/clients', i.clientId]">Cari ekstre</a> ·
          <a [routerLink]="['/clients', i.clientId]">Müşteri kartı</a>
          @if (i.quoteId) {
            · Teklif: <a [routerLink]="['/sales/quotes', i.quoteId]">{{ i.quoteNumber ?? 'teklif' }}</a>
          }
          @if (i.issuedAtUtc) {
            · Kesildi: {{ i.issuedAtUtc | date: 'dd.MM.yyyy HH:mm' }}
          }
          @if (i.subscriptionId) {
            · <a routerLink="/finance/subscriptions">Abonelik</a> dönemi {{ i.periodStart | date: 'dd.MM.yyyy' }} – {{ i.periodEnd | date: 'dd.MM.yyyy' }}
          }
        </p>
        @if (i.reminders?.length) {
          <p class="muted no-print">
            Ödeme hatırlatmaları:
            @for (r of i.reminders; track r.stage) {
              {{ reminderLabel(r.stage) }} ({{ r.sentAtUtc | date: 'dd.MM.yyyy' }}, {{ r.recipient }}){{ $last ? '' : ' · ' }}
            }
          </p>
        }
      }
    </section>
  `,
})
export class InvoiceEditorPage {
  private readonly api = inject(FinanceApi);
  private readonly sales = inject(SalesApi);
  private readonly clientsApi = inject(ClientsApi);
  private readonly dialog = inject(MatDialog);
  private readonly notifier = inject(Notifier);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  private readonly fb = inject(FormBuilder);
  protected readonly auth = inject(AuthService);

  /** Route parameter :id (absent for /finance/invoices/new). */
  readonly id = input<string | undefined>(undefined);
  /** Query parameter for a new invoice from the client card. */
  readonly clientId = input<string | undefined>(undefined);

  protected readonly statusLabels = invoiceStatusLabels;
  protected readonly unitLabels = unitLabels;
  protected readonly units = entries(unitLabels);
  protected readonly vatRates = VAT_RATES;
  protected readonly currencies = CURRENCIES;

  protected readonly invoice = signal<Invoice | null>(null);
  protected readonly clients = signal<{ id: string; name: string }[]>([]);
  protected readonly products = signal<Product[]>([]);
  protected readonly loading = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly rateHint = signal('');
  protected readonly eDoc = signal<EDocument | null>(null);
  protected readonly eStatus = eDocumentStatusLabels;
  protected readonly eType = eDocumentTypeLabels;
  protected readonly totals = signal<QuoteTotals>(calculateInvoice([], 0));

  protected readonly editable = computed(() => this.auth.canEdit() && (this.invoice() === null ? !this.id() : this.invoice()!.status === 'Draft'));
  protected readonly heading = computed(() => {
    const i = this.invoice();
    if (!i) return this.id() ? 'Fatura' : 'Yeni fatura';
    return i.number ?? (i.kind === 'Return' ? 'İade taslağı' : 'Fatura taslağı');
  });

  protected readonly form = this.fb.group({
    clientId: [null as string | null, Validators.required],
    currency: ['TRY'],
    exchangeRate: [null as number | null],
    issueDate: [todayIso() as string | null],
    dueDate: [null as string | null],
    discountPercent: [0 as number | null, [Validators.min(0), Validators.max(100)]],
    notes: ['', Validators.maxLength(2000)],
    billing: this.fb.group({
      legalName: ['', [Validators.required, Validators.maxLength(200)]],
      taxNumber: ['', Validators.pattern(/^([0-9]{10}|[0-9]{11})$/)],
      taxOffice: [''],
      address: [''],
      city: [''],
      email: ['', Validators.email],
    }),
    lines: this.fb.array<LineForm>([]),
  });

  protected get lines(): FormArray<LineForm> {
    return this.form.controls.lines;
  }

  constructor() {
    this.form.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.recalculate());
    this.form.controls.clientId.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((id) => this.loadBilling(id));
    this.form.controls.currency.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.suggestRate());
    this.form.controls.issueDate.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.suggestRate());

    forkJoin({
      clients: this.clientsApi.list({ ...LOOKUP_PAGE, status: 'Active' }),
      products: this.sales.products({ page: 1, pageSize: 100 }),
    }).subscribe({
      next: ({ clients, products }) => {
        this.mergeClients(clients.items.map((c) => ({ id: c.id, name: c.name })));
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
    return formatAmount(value, this.form.controls.currency.value || 'TRY');
  }

  protected tl(value: number): string {
    return formatAmount(Math.round(value * Number(this.form.controls.exchangeRate.value) * 100) / 100, 'TRY');
  }

  protected fmt(value: number, currency: string): string {
    return formatAmount(value, currency);
  }

  protected kindLabel(kind: string): string {
    return paymentKindLabels[kind as keyof typeof paymentKindLabels] ?? kind;
  }

  protected err(name: string): string | null {
    return controlError(this.form.get(name));
  }

  protected addLine(values?: Partial<InvoiceLineInput>): void {
    this.lines.push(
      this.fb.nonNullable.group({
        productId: this.fb.control<string | null>(values?.productId ?? null),
        description: [values?.description ?? '', [Validators.required, Validators.maxLength(500)]],
        quantity: [values?.quantity ?? 1, [Validators.required, Validators.min(0.001)]],
        unit: [values?.unit ?? ('Piece' as ProductUnit)],
        unitPrice: [values?.unitPrice ?? 0, [Validators.required, Validators.min(0)]],
        discountPercent: this.fb.control<number | null>(values?.discountPercent ?? null, [Validators.min(0), Validators.max(100)]),
        vatRate: [values?.vatRate ?? 20],
      }) as LineForm,
    );
  }

  protected applyProduct(index: number, productId: string | null): void {
    const product = this.products().find((p) => p.id === productId);
    if (!product) return;
    if (product.currency !== this.form.controls.currency.value) {
      this.notifier.error(`"${product.name}" fiyatı ${product.currency}; fatura ${this.form.controls.currency.value}. Fiyatı kontrol edin.`);
    }
    this.lines.at(index).patchValue({ description: product.name, unit: product.unit, unitPrice: product.unitPrice, vatRate: product.vatRate });
  }

  protected save(after?: (i: Invoice) => void): void {
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      this.notifier.error('Formdaki hataları düzeltin.');
      return;
    }
    this.persist().subscribe((i) => (after ? after(i) : this.notifier.success('Taslak kaydedildi.')));
  }

  protected issue(i: Invoice): void {
    const run = (current: Invoice) =>
      confirm(this.dialog, {
        title: current.kind === 'Return' ? 'İade faturasını kes' : 'Faturayı kes',
        message: `${current.billingName} için ${formatAmount(current.grandTotal, current.currency)} tutarındaki ${current.kind === 'Return' ? 'iade faturasına' : 'faturaya'} sıradaki numara verilecek. Kesilen fatura silinemez, yalnızca iptal edilebilir.`,
        confirmText: 'Kes',
      })
        .pipe(
          filter(Boolean),
          switchMap(() => this.api.issue(current.id)),
        )
        .subscribe({
          next: (issued) => {
            this.setInvoice(issued);
            this.notifier.success(`${issued.number} kesildi.`);
          },
          error: (e: unknown) => this.notifier.error(toApiError(e, { 422: 'Fatura kesilemedi: kalem, unvan ve olumlu tutar gerekir; iade, kalan tutarı aşamaz.' })),
        });
    if (this.form.dirty || !i) {
      this.save((saved) => run(saved));
    } else {
      run(i);
    }
  }

  protected collect(i: Invoice): void {
    this.dialog
      .open(PaymentDialog, { data: { kind: 'ClientCollection', clientId: i.clientId, documentId: i.id } satisfies PaymentDialogData, width: '680px', maxWidth: '95vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe((p) => {
        this.notifier.success(`Tahsilat ${p.number ?? ''} kaydedildi.`);
        this.load(i.id);
      });
  }

  protected createReturn(i: Invoice): void {
    this.api.createReturn(i.id).subscribe({
      next: (draft) => {
        this.notifier.success('İade taslağı oluşturuldu; iade edilecek kalemleri düzenleyip kesin.');
        void this.router.navigate(['/finance/invoices', draft.id]);
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  protected cancel(i: Invoice): void {
    askReason(this.dialog, {
      title: 'Faturayı iptal et',
      message: `${i.number} iptal edilecek; numara korunur, bakiyelerden düşülür. Önce tahsilat ve iadeler iptal edilmelidir.`,
      confirmText: 'İptal et',
    })
      .pipe(
        filter((r): r is string => !!r),
        switchMap((reason) => this.api.cancelInvoice(i.id, reason)),
      )
      .subscribe({
        next: (updated) => this.setInvoice(updated),
        error: (e: unknown) => this.notifier.error(toApiError(e, { 422: 'Önce bu faturaya bağlı tahsilatları ve iadeleri iptal edin.' })),
      });
  }

  protected remove(i: Invoice): void {
    confirm(this.dialog, { title: 'Taslağı sil', message: 'Taslak kalıcı olarak silinecek.', confirmText: 'Sil' })
      .pipe(
        filter(Boolean),
        switchMap(() => this.api.deleteInvoice(i.id)),
      )
      .subscribe({
        next: () => {
          this.notifier.success('Taslak silindi.');
          void this.router.navigate(i.originalInvoiceId ? ['/finance/invoices', i.originalInvoiceId] : ['/finance/invoices']);
        },
        error: (e: unknown) => this.notifier.error(toApiError(e)),
      });
  }

  protected print(): void {
    window.print();
  }

  protected reminderLabel(stage: ReminderStage): string {
    return reminderStageLabels[stage];
  }

  protected loadEDocument(invoiceId: string): void {
    this.api.eDocument(invoiceId).subscribe({ next: (d) => this.eDoc.set(d), error: () => this.eDoc.set(null) });
  }

  protected sendEDocument(i: Invoice): void {
    this.busy.set(true);
    this.api.queueEDocument(i.id).subscribe({
      next: (d) => {
        this.busy.set(false);
        this.eDoc.set(d);
        this.notifier.success('e-Belge gönderim sırasına alındı; birkaç saniye içinde gönderilir.');
      },
      error: (e: unknown) => {
        this.busy.set(false);
        this.notifier.error(toApiError(e, { 422: 'Gönderilemedi: e-Fatura ayarları eksik (Finans → e-Fatura ayarları).', 409: 'Bu faturanın zaten bir e-belgesi var.' }));
      },
    });
  }

  protected cancelEDocument(i: Invoice): void {
    confirm(this.dialog, {
      title: 'e-Arşivi iptal et',
      message: `${this.eDoc()?.officialNumber ?? ''} entegratörde iptal edilecek. Ardından faturayı da iptal edebilirsiniz.`,
      confirmText: 'İptal et',
    })
      .pipe(
        filter(Boolean),
        switchMap(() => this.api.cancelEDocument(i.id)),
      )
      .subscribe({
        next: (d) => {
          this.eDoc.set(d);
          this.notifier.success('İptal talebi alındı.');
        },
        error: (e: unknown) => this.notifier.error(toApiError(e)),
      });
  }

  protected downloadXml(i: Invoice, number: string): void {
    this.api.eDocumentXml(i.id).subscribe({
      next: (blob) => saveBlob(blob, `${number}.xml`),
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  private persist(): Observable<Invoice> {
    const v = this.form.getRawValue();
    const b = v.billing;
    const input: InvoiceInput = {
      clientId: v.clientId ?? '',
      billing: {
        legalName: b.legalName ?? '',
        taxNumber: b.taxNumber || null,
        taxOffice: b.taxOffice || null,
        address: b.address || null,
        city: b.city || null,
        email: b.email || null,
      },
      currency: v.currency,
      exchangeRate: v.currency !== 'TRY' && v.exchangeRate ? Number(v.exchangeRate) : null,
      issueDate: v.issueDate || null,
      dueDate: v.dueDate || null,
      discountPercent: numberOrNull(v.discountPercent),
      notes: v.notes || null,
      lines: this.lineInputs(),
    };
    const existing = this.invoice();
    this.busy.set(true);
    this.error.set(null);
    return new Observable<Invoice>((subscriber) => {
      (existing ? this.api.updateInvoice(existing.id, input) : this.api.createInvoice(input)).subscribe({
        next: (saved) => {
          this.busy.set(false);
          this.form.markAsPristine();
          if (!existing) {
            void this.router.navigate(['/finance/invoices', saved.id], { replaceUrl: true });
          } else {
            this.setInvoice(saved);
          }
          subscriber.next(saved);
          subscriber.complete();
        },
        error: (e: unknown) => {
          const apiError = toApiError(e, { 404: 'Müşteri veya fatura bulunamadı.', 422: 'Kaydedilemedi: dövizli faturada kur gerekli (TCMB kuru yoksa elle girin).' });
          applyServerErrors(this.form, apiError);
          this.error.set(apiError.message);
          this.notifier.error(apiError);
          this.busy.set(false);
          subscriber.complete();
        },
      });
    });
  }

  private lineInputs(): InvoiceLineInput[] {
    return this.lines.getRawValue().map((l) => ({
      productId: l.productId,
      description: l.description,
      quantity: Number(l.quantity) || 0,
      unit: l.unit,
      unitPrice: Number(l.unitPrice) || 0,
      discountPercent: numberOrNull(l.discountPercent),
      vatRate: Number(l.vatRate),
    }));
  }

  private recalculate(): void {
    this.totals.set(calculateInvoice(this.lineInputs(), Number(this.form.controls.discountPercent.value) || 0));
  }

  private startNew(): void {
    this.invoice.set(null);
    this.lines.clear();
    this.form.reset({ currency: 'TRY', discountPercent: 0, issueDate: todayIso(), clientId: this.clientId() ?? null });
    this.form.controls.clientId.enable();
    this.form.controls.currency.enable();
    this.addLine();
    this.form.markAsPristine();
  }

  private load(id: string): void {
    this.loading.set(true);
    this.api.invoice(id).subscribe({
      next: (i) => {
        this.setInvoice(i);
        this.loading.set(false);
      },
      error: (e: unknown) => {
        this.error.set(toApiError(e, { 404: 'Fatura bulunamadı.' }).message);
        this.loading.set(false);
      },
    });
  }

  private setInvoice(i: Invoice): void {
    this.invoice.set(i);
    if (i.status !== 'Draft') {
      this.loadEDocument(i.id);
    }
    this.mergeClients([{ id: i.clientId, name: i.clientName ?? 'Müşteri' }]);
    this.lines.clear({ emitEvent: false });
    for (const l of i.lines) {
      this.addLine(l);
    }
    this.form.patchValue(
      {
        clientId: i.clientId,
        currency: i.currency,
        exchangeRate: i.currency === 'TRY' ? null : i.exchangeRate,
        issueDate: i.issueDate,
        dueDate: i.dueDate,
        discountPercent: i.discountPercent,
        notes: i.notes ?? '',
        billing: {
          legalName: i.billingName,
          taxNumber: i.taxNumber ?? '',
          taxOffice: i.taxOffice ?? '',
          address: i.billingAddress ?? '',
          city: i.billingCity ?? '',
          email: i.billingEmail ?? '',
        },
      },
      { emitEvent: false },
    );
    this.form.controls.clientId.disable({ emitEvent: false });
    if (i.kind === 'Return') this.form.controls.currency.disable({ emitEvent: false });
    this.form.markAsPristine();
    this.recalculate();
  }

  /** New invoice: fill the billing block from the client's saved details (or its name). */
  private loadBilling(clientId: string | null): void {
    if (!clientId || this.invoice()) return;
    this.api.billing(clientId).subscribe({
      next: (b) =>
        this.form.controls.billing.patchValue({
          legalName: b.legalName,
          taxNumber: b.taxNumber ?? '',
          taxOffice: b.taxOffice ?? '',
          address: b.address ?? '',
          city: b.city ?? '',
          email: b.email ?? '',
        }),
      error: () => undefined,
    });
  }

  private suggestRate(): void {
    const currency = this.form.controls.currency.value;
    if (!currency || currency === 'TRY') {
      this.rateHint.set('');
      return;
    }
    this.api.rates(this.form.controls.issueDate.value || null).subscribe({
      next: (rates) => {
        const rate = rates.find((r) => r.currency === currency);
        if (!rate) {
          this.rateHint.set('TCMB kuru bulunamadı; elle girin.');
          return;
        }
        this.rateHint.set(`TCMB ${rate.bulletinDate}: ${rate.suggested.toFixed(4)}`);
        if (!this.form.controls.exchangeRate.value) this.form.controls.exchangeRate.setValue(rate.suggested);
      },
      error: () => this.rateHint.set('Kur alınamadı; elle girin.'),
    });
  }

  private mergeClients(extra: { id: string; name: string }[]): void {
    this.clients.update((current) => {
      const map = new Map(current.map((c) => [c.id, c]));
      for (const e of extra) if (!map.has(e.id)) map.set(e.id, e);
      return [...map.values()].sort((a, b) => a.name.localeCompare(b.name, 'tr'));
    });
  }
}

function numberOrNull(value: unknown): number | null {
  return value === null || value === undefined || value === '' ? null : Number(value);
}
