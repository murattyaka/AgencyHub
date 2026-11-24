import { Component, computed, inject, signal } from '@angular/core';
import { FormBuilder, FormsModule, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MAT_DIALOG_DATA, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { forkJoin } from 'rxjs';
import { toApiError } from '../../core/api/api-error';
import {
  Account,
  AccountType,
  CURRENCIES,
  EInvoiceProfile,
  EInvoiceSettings,
  EInvoiceSettingsInput,
  Expense,
  ExpenseCategory,
  FinanceApi,
  FinanceSettings,
  PaymentKind,
  Payment,
  RateKind,
  Supplier,
  accountTypeLabels,
  autoAllocate,
  formatAmount,
  missingLabel,
  paymentKindLabels,
  todayIso,
} from '../../core/api/finance-api';
import { ClientsApi } from '../../core/api/resource-api';
import { VAT_RATES, roundMoney } from '../../core/api/sales-api';
import { applyServerErrors, controlError } from '../../shared/form-errors';
import { entries } from '../../shared/labels';
import { LOOKUP_PAGE } from '../../shared/lookups';

const DIALOG_IMPORTS = [ReactiveFormsModule, MatDialogModule, MatFormFieldModule, MatInputModule, MatSelectModule, MatButtonModule];

/** Shared save/error handling for the small finance dialogs. */
abstract class DialogBase {
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);

  protected fail(form: Parameters<typeof applyServerErrors>[0], e: unknown, messages?: Record<number, string>): void {
    const apiError = toApiError(e, messages);
    applyServerErrors(form, apiError);
    this.error.set(apiError.message);
    this.busy.set(false);
  }
}

// ---- Settings ---------------------------------------------------------------------------------------

@Component({
  selector: 'app-finance-settings-dialog',
  imports: [...DIALOG_IMPORTS, MatCheckboxModule],
  template: `
    <h2 mat-dialog-title>Finans ayarları</h2>
    <form [formGroup]="form" (ngSubmit)="save()" novalidate>
      <mat-dialog-content class="form-grid">
        @if (error()) {
          <p class="form-error" role="alert">{{ error() }}</p>
        }
        <mat-form-field appearance="outline">
          <mat-label>Fatura ön eki</mat-label>
          <input matInput formControlName="invoicePrefix" required maxlength="10" />
          <mat-hint>{{ (form.controls.invoicePrefix.value || 'FTR').toUpperCase() }}-{{ year }}-000001 · kesilmiş numaralar değişmez</mat-hint>
          <mat-error>{{ err('invoicePrefix') }}</mat-error>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>İade faturası ön eki</mat-label>
          <input matInput formControlName="returnPrefix" required maxlength="10" />
          <mat-error>{{ err('returnPrefix') }}</mat-error>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Tahsilat makbuzu ön eki</mat-label>
          <input matInput formControlName="receiptPrefix" required maxlength="10" />
          <mat-error>{{ err('receiptPrefix') }}</mat-error>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Varsayılan vade (gün)</mat-label>
          <input matInput type="number" min="0" max="365" formControlName="paymentTermDays" required />
          <mat-error>{{ err('paymentTermDays') }}</mat-error>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Önerilen TCMB kuru</mat-label>
          <mat-select formControlName="rateKind">
            <mat-option value="ForexSelling">Döviz satış</mat-option>
            <mat-option value="ForexBuying">Döviz alış</mat-option>
          </mat-select>
          <mat-hint>Belge tarihinden önceki iş gününün bülteni kullanılır; belgede değiştirilebilir.</mat-hint>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Fatura alt notu</mat-label>
          <textarea matInput formControlName="invoiceNotes" rows="4" maxlength="2000" placeholder="Banka: … IBAN: TR.."></textarea>
          <mat-hint>Ödeme hatırlatma e-postalarında da gösterilir.</mat-hint>
        </mat-form-field>
        <mat-checkbox formControlName="clientRemindersEnabled">Müşterilere ödeme hatırlatma e-postası gönder (vadeden 3 gün önce, vade günü, 7 ve 30 gün gecikmede)</mat-checkbox>
        <mat-checkbox formControlName="teamDigestEnabled">Sahip ve yöneticilere günlük gecikme özeti gönder</mat-checkbox>
      </mat-dialog-content>
      <mat-dialog-actions align="end">
        <button mat-button type="button" mat-dialog-close>Vazgeç</button>
        <button mat-flat-button type="submit" [disabled]="busy() || loading()">Kaydet</button>
      </mat-dialog-actions>
    </form>
  `,
})
export class FinanceSettingsDialog extends DialogBase {
  private readonly api = inject(FinanceApi);
  private readonly ref = inject<MatDialogRef<FinanceSettingsDialog, FinanceSettings>>(MatDialogRef);
  protected readonly year = new Date().getFullYear();
  protected readonly loading = signal(true);
  private readonly prefix = [Validators.required, Validators.maxLength(10), Validators.pattern(/^[A-Za-z0-9]+$/)];
  protected readonly form = inject(FormBuilder).nonNullable.group({
    invoicePrefix: ['FTR', this.prefix],
    returnPrefix: ['IAD', this.prefix],
    receiptPrefix: ['TAH', this.prefix],
    paymentTermDays: [15, [Validators.required, Validators.min(0), Validators.max(365)]],
    rateKind: ['ForexSelling' as RateKind],
    invoiceNotes: ['', Validators.maxLength(2000)],
    clientRemindersEnabled: [false],
    teamDigestEnabled: [true],
  });

  constructor() {
    super();
    this.api.settings().subscribe({
      next: (s) => {
        this.form.patchValue({ ...s, invoiceNotes: s.invoiceNotes ?? '' });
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
    this.api.updateSettings({ ...v, paymentTermDays: Number(v.paymentTermDays), invoiceNotes: v.invoiceNotes || null }).subscribe({
      next: (s) => this.ref.close(s),
      error: (e: unknown) => this.fail(this.form, e),
    });
  }
}

// ---- e-Fatura / e-Arşiv settings --------------------------------------------------------------------

@Component({
  selector: 'app-einvoice-settings-dialog',
  imports: [...DIALOG_IMPORTS, MatCheckboxModule],
  template: `
    <h2 mat-dialog-title>e-Fatura / e-Arşiv ayarları</h2>
    <form [formGroup]="form" (ngSubmit)="save()" novalidate>
      <mat-dialog-content class="form-grid" style="min-width: min(560px, 85vw)">
        @if (error()) {
          <p class="form-error" role="alert">{{ error() }}</p>
        }
        @if (missing().length > 0) {
          <p class="muted">Göndermek için eksik: {{ missing().join(', ') }}</p>
        }
        <p class="muted" style="margin-top: 0">
          Entegratör seçilene kadar yalnızca <strong>simülatör</strong> var: belgeler hazırlanır, kontrol edilir ve numara alır ama GİB'e gitmez.
        </p>
        <mat-checkbox formControlName="isEnabled">e-Belge gönderimi açık</mat-checkbox>
        <mat-checkbox formControlName="autoSendOnIssue">Fatura kesilince otomatik gönder</mat-checkbox>
        <h3>Entegratör hesabı</h3>
        <mat-form-field appearance="outline">
          <mat-label>Entegratör</mat-label>
          <mat-select formControlName="provider">
            <mat-option value="Simulator">Simülatör (test)</mat-option>
          </mat-select>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Kullanıcı adı</mat-label>
          <input matInput formControlName="username" maxlength="200" autocomplete="off" />
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Şifre / API anahtarı</mat-label>
          <input matInput type="password" formControlName="secret" maxlength="500" autocomplete="new-password" />
          <mat-hint>{{ hasSecret() ? 'Kayıtlı (gösterilmez). Değiştirmek için yenisini yazın.' : 'Şifreli saklanır, bir daha gösterilmez.' }}</mat-hint>
        </mat-form-field>
        @if (hasSecret()) {
          <mat-checkbox formControlName="clearSecret">Kayıtlı şifreyi sil</mat-checkbox>
        }
        <mat-form-field appearance="outline">
          <mat-label>Gönderici etiketi (GB)</mat-label>
          <input matInput formControlName="senderAlias" maxlength="200" placeholder="urn:mail:defaultgb@…" />
        </mat-form-field>
        <h3>Satıcı (ajans) bilgileri</h3>
        <mat-form-field appearance="outline">
          <mat-label>Unvan</mat-label>
          <input matInput formControlName="sellerLegalName" required maxlength="200" />
          <mat-error>{{ err('sellerLegalName') }}</mat-error>
        </mat-form-field>
        <div style="display: grid; grid-template-columns: 1fr 1fr; gap: 0 12px">
          <mat-form-field appearance="outline">
            <mat-label>VKN / TCKN</mat-label>
            <input matInput formControlName="sellerTaxNumber" required maxlength="11" inputmode="numeric" />
            <mat-error>{{ err('sellerTaxNumber') }}</mat-error>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Vergi dairesi</mat-label>
            <input matInput formControlName="sellerTaxOffice" required maxlength="100" />
            <mat-error>{{ err('sellerTaxOffice') }}</mat-error>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>İlçe</mat-label>
            <input matInput formControlName="sellerDistrict" maxlength="100" />
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>İl</mat-label>
            <input matInput formControlName="sellerCity" required maxlength="100" />
            <mat-error>{{ err('sellerCity') }}</mat-error>
          </mat-form-field>
        </div>
        <mat-form-field appearance="outline">
          <mat-label>Adres</mat-label>
          <textarea matInput formControlName="sellerAddress" required rows="2" maxlength="500"></textarea>
          <mat-error>{{ err('sellerAddress') }}</mat-error>
        </mat-form-field>
        <div style="display: grid; grid-template-columns: 1fr 1fr; gap: 0 12px">
          <mat-form-field appearance="outline">
            <mat-label>E-posta</mat-label>
            <input matInput type="email" formControlName="sellerEmail" maxlength="256" />
            <mat-error>{{ err('sellerEmail') }}</mat-error>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Telefon</mat-label>
            <input matInput formControlName="sellerPhone" maxlength="30" />
          </mat-form-field>
        </div>
        <h3>Seri ve senaryo</h3>
        <div style="display: grid; grid-template-columns: 1fr 1fr; gap: 0 12px">
          <mat-form-field appearance="outline">
            <mat-label>e-Fatura serisi</mat-label>
            <input matInput formControlName="eInvoicePrefix" required maxlength="3" />
            <mat-hint>{{ (form.controls.eInvoicePrefix.value || 'EFT').toUpperCase() }}{{ year }}000000001</mat-hint>
            <mat-error>{{ err('eInvoicePrefix') }}</mat-error>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>e-Arşiv serisi</mat-label>
            <input matInput formControlName="eArchivePrefix" required maxlength="3" />
            <mat-error>{{ err('eArchivePrefix') }}</mat-error>
          </mat-form-field>
        </div>
        <mat-form-field appearance="outline">
          <mat-label>e-Fatura senaryosu</mat-label>
          <mat-select formControlName="defaultProfile">
            <mat-option value="Basic">Temel fatura</mat-option>
            <mat-option value="Commercial">Ticari fatura (alıcı kabul/ret eder)</mat-option>
          </mat-select>
        </mat-form-field>
      </mat-dialog-content>
      <mat-dialog-actions align="end">
        <button mat-button type="button" mat-dialog-close>Vazgeç</button>
        <button mat-flat-button type="submit" [disabled]="busy() || loading()">Kaydet</button>
      </mat-dialog-actions>
    </form>
  `,
})
export class EInvoiceSettingsDialog extends DialogBase {
  private readonly api = inject(FinanceApi);
  private readonly ref = inject<MatDialogRef<EInvoiceSettingsDialog, EInvoiceSettings>>(MatDialogRef);
  protected readonly year = new Date().getFullYear();
  protected readonly loading = signal(true);
  protected readonly hasSecret = signal(false);
  protected readonly missing = signal<string[]>([]);
  private readonly series = [Validators.required, Validators.pattern(/^[A-Za-z0-9]{3}$/)];
  protected readonly form = inject(FormBuilder).nonNullable.group({
    provider: ['Simulator' as const],
    isEnabled: [false],
    autoSendOnIssue: [false],
    username: [''],
    secret: [''],
    clearSecret: [false],
    senderAlias: [''],
    sellerLegalName: ['', [Validators.required, Validators.maxLength(200)]],
    sellerTaxNumber: ['', [Validators.required, Validators.pattern(/^([0-9]{10}|[0-9]{11})$/)]],
    sellerTaxOffice: ['', Validators.required],
    sellerAddress: ['', Validators.required],
    sellerDistrict: [''],
    sellerCity: ['', Validators.required],
    sellerEmail: ['', Validators.email],
    sellerPhone: [''],
    eInvoicePrefix: ['EFT', this.series],
    eArchivePrefix: ['EAR', this.series],
    defaultProfile: ['Basic' as EInvoiceProfile],
  });

  constructor() {
    super();
    this.api.eInvoiceSettings().subscribe({
      next: (s) => this.apply(s),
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
    const input: EInvoiceSettingsInput = {
      ...v,
      username: v.username || null,
      secret: v.secret || null,
      senderAlias: v.senderAlias || null,
      sellerDistrict: v.sellerDistrict || null,
      sellerEmail: v.sellerEmail || null,
      sellerPhone: v.sellerPhone || null,
    };
    this.busy.set(true);
    this.api.updateEInvoiceSettings(input).subscribe({
      next: (s) => this.ref.close(s),
      error: (e: unknown) => this.fail(this.form, e),
    });
  }

  private apply(s: EInvoiceSettings): void {
    this.hasSecret.set(s.hasSecret);
    this.missing.set(s.missing.map(missingLabel));
    this.form.patchValue({
      provider: s.provider,
      isEnabled: s.isEnabled,
      autoSendOnIssue: s.autoSendOnIssue,
      username: s.username ?? '',
      senderAlias: s.senderAlias ?? '',
      sellerLegalName: s.sellerLegalName ?? '',
      sellerTaxNumber: s.sellerTaxNumber ?? '',
      sellerTaxOffice: s.sellerTaxOffice ?? '',
      sellerAddress: s.sellerAddress ?? '',
      sellerDistrict: s.sellerDistrict ?? '',
      sellerCity: s.sellerCity ?? '',
      sellerEmail: s.sellerEmail ?? '',
      sellerPhone: s.sellerPhone ?? '',
      eInvoicePrefix: s.eInvoicePrefix,
      eArchivePrefix: s.eArchivePrefix,
      defaultProfile: s.defaultProfile,
    });
    this.loading.set(false);
  }
}

// ---- Account ----------------------------------------------------------------------------------------

@Component({
  selector: 'app-account-dialog',
  imports: [...DIALOG_IMPORTS, MatCheckboxModule],
  template: `
    <h2 mat-dialog-title>{{ data ? 'Hesabı düzenle' : 'Yeni kasa / banka hesabı' }}</h2>
    <form [formGroup]="form" (ngSubmit)="save()" novalidate>
      <mat-dialog-content class="form-grid">
        @if (error()) {
          <p class="form-error" role="alert">{{ error() }}</p>
        }
        <mat-form-field appearance="outline">
          <mat-label>Ad</mat-label>
          <input matInput formControlName="name" required maxlength="100" placeholder="Merkez kasa, İş Bankası TL…" />
          <mat-error>{{ err('name') }}</mat-error>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Tür</mat-label>
          <mat-select formControlName="type">
            @for (t of types; track t.value) {
              <mat-option [value]="t.value">{{ t.label }}</mat-option>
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
          @if (data) {
            <mat-hint>Hesabın para birimi sonradan değiştirilemez.</mat-hint>
          }
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>IBAN</mat-label>
          <input matInput formControlName="iban" maxlength="40" />
          <mat-error>{{ err('iban') }}</mat-error>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Açılış bakiyesi</mat-label>
          <input matInput type="number" step="0.01" formControlName="openingBalance" />
        </mat-form-field>
        @if (data) {
          <mat-checkbox formControlName="isActive">Aktif</mat-checkbox>
        }
      </mat-dialog-content>
      <mat-dialog-actions align="end">
        <button mat-button type="button" mat-dialog-close>Vazgeç</button>
        <button mat-flat-button type="submit" [disabled]="busy()">Kaydet</button>
      </mat-dialog-actions>
    </form>
  `,
})
export class AccountDialog extends DialogBase {
  private readonly api = inject(FinanceApi);
  private readonly ref = inject<MatDialogRef<AccountDialog, Account>>(MatDialogRef);
  protected readonly data = inject<Account | null>(MAT_DIALOG_DATA, { optional: true });
  protected readonly types = entries(accountTypeLabels);
  protected readonly currencies = CURRENCIES;
  protected readonly form = inject(FormBuilder).nonNullable.group({
    name: [this.data?.name ?? '', [Validators.required, Validators.maxLength(100)]],
    type: [this.data?.type ?? ('Bank' as AccountType)],
    currency: [{ value: this.data?.currency ?? 'TRY', disabled: !!this.data }],
    iban: [this.data?.iban ?? '', Validators.pattern(/^[A-Za-z]{2}[0-9]{2}[A-Za-z0-9 ]{10,36}$/)],
    openingBalance: [this.data?.openingBalance ?? 0],
    isActive: [this.data?.isActive ?? true],
  });

  protected err(name: string): string | null {
    return controlError(this.form.get(name));
  }

  protected save(): void {
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    const v = this.form.getRawValue();
    const input = { ...v, iban: v.iban || null, openingBalance: Number(v.openingBalance) || 0 };
    this.busy.set(true);
    (this.data ? this.api.updateAccount(this.data.id, input) : this.api.createAccount(input)).subscribe({
      next: (a) => this.ref.close(a),
      error: (e: unknown) => this.fail(this.form, e),
    });
  }
}

// ---- Supplier ---------------------------------------------------------------------------------------

@Component({
  selector: 'app-supplier-dialog',
  imports: [...DIALOG_IMPORTS, MatCheckboxModule],
  template: `
    <h2 mat-dialog-title>{{ data ? 'Tedarikçiyi düzenle' : 'Yeni tedarikçi' }}</h2>
    <form [formGroup]="form" (ngSubmit)="save()" novalidate>
      <mat-dialog-content class="form-grid">
        @if (error()) {
          <p class="form-error" role="alert">{{ error() }}</p>
        }
        <mat-form-field appearance="outline">
          <mat-label>Unvan</mat-label>
          <input matInput formControlName="name" required maxlength="200" />
          <mat-error>{{ err('name') }}</mat-error>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>VKN / TCKN</mat-label>
          <input matInput formControlName="taxNumber" maxlength="11" inputmode="numeric" />
          <mat-error>{{ err('taxNumber') }}</mat-error>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Vergi dairesi</mat-label>
          <input matInput formControlName="taxOffice" maxlength="100" />
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>E-posta</mat-label>
          <input matInput type="email" formControlName="email" maxlength="256" />
          <mat-error>{{ err('email') }}</mat-error>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Telefon</mat-label>
          <input matInput formControlName="phone" maxlength="30" />
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Adres</mat-label>
          <textarea matInput formControlName="address" rows="2" maxlength="500"></textarea>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Not</mat-label>
          <textarea matInput formControlName="notes" rows="2" maxlength="1000"></textarea>
        </mat-form-field>
        @if (data) {
          <mat-checkbox formControlName="isActive">Aktif</mat-checkbox>
        }
      </mat-dialog-content>
      <mat-dialog-actions align="end">
        <button mat-button type="button" mat-dialog-close>Vazgeç</button>
        <button mat-flat-button type="submit" [disabled]="busy()">Kaydet</button>
      </mat-dialog-actions>
    </form>
  `,
})
export class SupplierDialog extends DialogBase {
  private readonly api = inject(FinanceApi);
  private readonly ref = inject<MatDialogRef<SupplierDialog, Supplier>>(MatDialogRef);
  protected readonly data = inject<Supplier | null>(MAT_DIALOG_DATA, { optional: true });
  protected readonly form = inject(FormBuilder).nonNullable.group({
    name: [this.data?.name ?? '', [Validators.required, Validators.maxLength(200)]],
    taxNumber: [this.data?.taxNumber ?? '', Validators.pattern(/^([0-9]{10}|[0-9]{11})$/)],
    taxOffice: [this.data?.taxOffice ?? ''],
    email: [this.data?.email ?? '', Validators.email],
    phone: [this.data?.phone ?? ''],
    address: [this.data?.address ?? ''],
    notes: [this.data?.notes ?? ''],
    isActive: [this.data?.isActive ?? true],
  });

  protected err(name: string): string | null {
    return controlError(this.form.get(name));
  }

  protected save(): void {
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    const v = this.form.getRawValue();
    const input = {
      ...v,
      taxNumber: v.taxNumber || null,
      taxOffice: v.taxOffice || null,
      email: v.email || null,
      phone: v.phone || null,
      address: v.address || null,
      notes: v.notes || null,
    };
    this.busy.set(true);
    (this.data ? this.api.updateSupplier(this.data.id, input) : this.api.createSupplier(input)).subscribe({
      next: (s) => this.ref.close(s),
      error: (e: unknown) => this.fail(this.form, e),
    });
  }
}

// ---- Expense ----------------------------------------------------------------------------------------

@Component({
  selector: 'app-expense-dialog',
  imports: [...DIALOG_IMPORTS, MatCheckboxModule],
  template: `
    <h2 mat-dialog-title>{{ data ? 'Gideri düzenle' : 'Yeni gider' }}</h2>
    <form [formGroup]="form" (ngSubmit)="save()" novalidate>
      <mat-dialog-content class="form-grid">
        @if (error()) {
          <p class="form-error" role="alert">{{ error() }}</p>
        }
        <mat-form-field appearance="outline">
          <mat-label>Açıklama</mat-label>
          <input matInput formControlName="description" required maxlength="300" />
          <mat-error>{{ err('description') }}</mat-error>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Kategori</mat-label>
          <mat-select formControlName="categoryId" required>
            @for (c of categories(); track c.id) {
              <mat-option [value]="c.id">{{ c.name }}</mat-option>
            }
          </mat-select>
          <mat-error>{{ err('categoryId') }}</mat-error>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Tedarikçi</mat-label>
          <mat-select formControlName="supplierId">
            <mat-option [value]="null">—</mat-option>
            @for (s of suppliers(); track s.id) {
              <mat-option [value]="s.id">{{ s.name }}</mat-option>
            }
          </mat-select>
          @if (paid()) {
            <mat-hint>Ödemesi olan giderin tedarikçisi değiştirilemez.</mat-hint>
          }
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Belge no (fatura / fiş)</mat-label>
          <input matInput formControlName="documentNumber" maxlength="50" />
        </mat-form-field>
        <div style="display: grid; grid-template-columns: 1fr 1fr; gap: 0 12px">
          <mat-form-field appearance="outline">
            <mat-label>Tarih</mat-label>
            <input matInput type="date" formControlName="expenseDate" required />
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Vade</mat-label>
            <input matInput type="date" formControlName="dueDate" />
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
              <mat-label>Kur (TL)</mat-label>
              <input matInput type="number" step="0.0001" min="0" formControlName="exchangeRate" />
              <mat-hint>Boş: TCMB kuru</mat-hint>
            </mat-form-field>
          }
          <mat-form-field appearance="outline">
            <mat-label>Tutar (KDV hariç)</mat-label>
            <input matInput type="number" step="0.01" min="0.01" formControlName="netAmount" required />
            <mat-error>{{ err('netAmount') }}</mat-error>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>KDV</mat-label>
            <mat-select formControlName="vatRate">
              @for (r of vatRates; track r) {
                <mat-option [value]="r">%{{ r }}</mat-option>
              }
            </mat-select>
          </mat-form-field>
        </div>
        <p class="muted" style="margin: 0 0 8px">Toplam: <strong>{{ total() }}</strong></p>
        @if (!data) {
          <mat-checkbox [checked]="payNow()" (change)="payNow.set($event.checked)">Şimdi ödendi</mat-checkbox>
          @if (payNow()) {
            <mat-form-field appearance="outline">
              <mat-label>Ödenen hesap</mat-label>
              <mat-select formControlName="payFromAccountId">
                @for (a of payableAccounts(); track a.id) {
                  <mat-option [value]="a.id">{{ a.name }} ({{ a.currency }})</mat-option>
                }
              </mat-select>
              <mat-hint>Hesap gider ile aynı para biriminde olmalı.</mat-hint>
            </mat-form-field>
          }
        }
      </mat-dialog-content>
      <mat-dialog-actions align="end">
        <button mat-button type="button" mat-dialog-close>Vazgeç</button>
        <button mat-flat-button type="submit" [disabled]="busy()">Kaydet</button>
      </mat-dialog-actions>
    </form>
  `,
})
export class ExpenseDialog extends DialogBase {
  private readonly api = inject(FinanceApi);
  private readonly ref = inject<MatDialogRef<ExpenseDialog, Expense>>(MatDialogRef);
  protected readonly data = inject<Expense | null>(MAT_DIALOG_DATA, { optional: true });
  protected readonly currencies = CURRENCIES;
  protected readonly vatRates = VAT_RATES;
  protected readonly categories = signal<ExpenseCategory[]>([]);
  protected readonly suppliers = signal<Supplier[]>([]);
  protected readonly accounts = signal<Account[]>([]);
  protected readonly payNow = signal(false);
  protected readonly paid = signal((this.data?.paidAmount ?? 0) > 0);
  protected readonly form = inject(FormBuilder).group({
    description: [this.data?.description ?? '', [Validators.required, Validators.maxLength(300)]],
    categoryId: [this.data?.categoryId ?? (null as string | null), Validators.required],
    supplierId: [{ value: this.data?.supplierId ?? (null as string | null), disabled: (this.data?.paidAmount ?? 0) > 0 }],
    documentNumber: [this.data?.documentNumber ?? ''],
    expenseDate: [this.data?.expenseDate ?? todayIso(), Validators.required],
    dueDate: [this.data?.dueDate ?? (null as string | null)],
    currency: [this.data?.currency ?? 'TRY'],
    exchangeRate: [this.data && this.data.currency !== 'TRY' ? this.data.exchangeRate : (null as number | null)],
    netAmount: [this.data?.netAmount ?? (null as number | null), [Validators.required, Validators.min(0.01)]],
    vatRate: [this.data?.vatRate ?? 20],
    payFromAccountId: [null as string | null],
  });
  private readonly values = signal(this.form.getRawValue());
  protected readonly total = computed(() => {
    const v = this.values();
    const net = roundMoney(Number(v.netAmount) || 0);
    return formatAmount(net + roundMoney((net * Number(v.vatRate)) / 100), v.currency || 'TRY');
  });
  protected readonly payableAccounts = computed(() => this.accounts().filter((a) => a.currency === (this.values().currency || 'TRY')));

  constructor() {
    super();
    this.form.valueChanges.subscribe(() => this.values.set(this.form.getRawValue()));
    forkJoin({ categories: this.api.categories(), suppliers: this.api.suppliers(), accounts: this.api.accounts() }).subscribe({
      next: ({ categories, suppliers, accounts }) => {
        this.categories.set(categories.filter((c) => c.isActive || c.id === this.data?.categoryId));
        this.suppliers.set(suppliers.filter((s) => s.isActive || s.id === this.data?.supplierId));
        this.accounts.set(accounts);
      },
      error: (e: unknown) => this.error.set(toApiError(e).message),
    });
  }

  protected err(name: string): string | null {
    return controlError(this.form.get(name));
  }

  protected save(): void {
    if (this.form.invalid || (this.payNow() && !this.form.controls.payFromAccountId.value)) {
      this.form.markAllAsTouched();
      if (this.payNow() && !this.form.controls.payFromAccountId.value) this.error.set('Ödenen hesabı seçin.');
      return;
    }
    const v = this.form.getRawValue();
    const input = {
      categoryId: v.categoryId!,
      supplierId: v.supplierId,
      description: v.description ?? '',
      documentNumber: v.documentNumber || null,
      expenseDate: v.expenseDate!,
      dueDate: v.dueDate || null,
      currency: v.currency,
      exchangeRate: v.currency !== 'TRY' && v.exchangeRate ? Number(v.exchangeRate) : null,
      netAmount: Number(v.netAmount),
      vatRate: Number(v.vatRate),
      payFromAccountId: this.payNow() ? v.payFromAccountId : null,
      paidOn: null,
    };
    this.busy.set(true);
    (this.data ? this.api.updateExpense(this.data.id, input) : this.api.createExpense(input)).subscribe({
      next: (e) => this.ref.close(e),
      error: (e: unknown) => this.fail(this.form, e, { 422: 'Gider kaydedilemedi (kur veya hesap uygun değil).' }),
    });
  }
}

// ---- Payment ----------------------------------------------------------------------------------------

export interface PaymentDialogData {
  kind: PaymentKind;
  clientId?: string;
  supplierId?: string | null;
  /** Preselect this document for allocation (and its open amount as the amount). */
  documentId?: string;
}

interface OpenDoc {
  id: string;
  label: string;
  dueDate: string;
  currency: string;
  openAmount: number;
}

@Component({
  selector: 'app-payment-dialog',
  imports: [...DIALOG_IMPORTS, FormsModule],
  styles: `
    table.alloc {
      width: 100%;
      border-collapse: collapse;
    }
    table.alloc td,
    table.alloc th {
      padding: 4px 6px;
      border-bottom: 1px solid var(--ah-border, rgba(127, 127, 127, 0.2));
      text-align: left;
    }
    table.alloc .r {
      text-align: right;
      white-space: nowrap;
    }
    table.alloc input {
      width: 110px;
      text-align: right;
    }
  `,
  template: `
    <h2 mat-dialog-title>{{ title }}</h2>
    <form [formGroup]="form" (ngSubmit)="save()" novalidate>
      <mat-dialog-content class="form-grid" style="min-width: min(560px, 85vw)">
        @if (error()) {
          <p class="form-error" role="alert">{{ error() }}</p>
        }
        @if (data.kind === 'ClientCollection' || data.kind === 'ClientRefund') {
          <mat-form-field appearance="outline">
            <mat-label>Müşteri</mat-label>
            <mat-select formControlName="clientId" required>
              @for (c of clients(); track c.id) {
                <mat-option [value]="c.id">{{ c.name }}</mat-option>
              }
            </mat-select>
          </mat-form-field>
        }
        @if (data.kind === 'SupplierPayment') {
          <mat-form-field appearance="outline">
            <mat-label>Tedarikçi</mat-label>
            <mat-select formControlName="supplierId">
              <mat-option [value]="null">— (tedarikçisiz giderler)</mat-option>
              @for (s of suppliers(); track s.id) {
                <mat-option [value]="s.id">{{ s.name }}</mat-option>
              }
            </mat-select>
          </mat-form-field>
        }
        <mat-form-field appearance="outline">
          <mat-label>{{ data.kind === 'ClientCollection' ? 'Yatırılan hesap' : 'Çıkan hesap' }}</mat-label>
          <mat-select formControlName="accountId" required>
            @for (a of accounts(); track a.id) {
              <mat-option [value]="a.id">{{ a.name }} ({{ a.currency }}) · {{ fmt(a.balance, a.currency) }}</mat-option>
            }
          </mat-select>
          @if (accounts().length === 0) {
            <mat-hint>Önce "Kasa ve banka" sayfasından bir hesap ekleyin.</mat-hint>
          }
        </mat-form-field>
        @if (data.kind === 'Transfer') {
          <mat-form-field appearance="outline">
            <mat-label>Hedef hesap</mat-label>
            <mat-select formControlName="targetAccountId" required>
              @for (a of targets(); track a.id) {
                <mat-option [value]="a.id">{{ a.name }} ({{ a.currency }})</mat-option>
              }
            </mat-select>
          </mat-form-field>
        }
        <div style="display: grid; grid-template-columns: 1fr 1fr; gap: 0 12px">
          <mat-form-field appearance="outline">
            <mat-label>Tarih</mat-label>
            <input matInput type="date" formControlName="date" required />
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Tutar ({{ currency() }})</mat-label>
            <input matInput type="number" step="0.01" min="0.01" formControlName="amount" required />
            <mat-error>{{ err('amount') }}</mat-error>
          </mat-form-field>
          @if (currency() !== 'TRY') {
            <mat-form-field appearance="outline">
              <mat-label>Kur (TL)</mat-label>
              <input matInput type="number" step="0.0001" min="0" formControlName="exchangeRate" />
              <mat-hint>Boş: TCMB kuru</mat-hint>
            </mat-form-field>
          }
        </div>
        <mat-form-field appearance="outline">
          <mat-label>Açıklama</mat-label>
          <input matInput formControlName="description" maxlength="300" />
        </mat-form-field>

        @if (allocatable()) {
          <div>
            <div style="display: flex; justify-content: space-between; align-items: center; gap: 8px">
              <strong>{{ data.kind === 'ClientCollection' ? 'Kapatılacak faturalar' : 'Kapatılacak giderler' }}</strong>
              <button mat-button type="button" (click)="auto()" [disabled]="docs().length === 0">Otomatik dağıt (eski vade önce)</button>
            </div>
            @if (docs().length === 0) {
              <p class="muted">Bu hesabın para biriminde açık belge yok; tutar avans / cari alacak olarak kalır.</p>
            } @else {
              <table class="alloc">
                <thead>
                  <tr><th>Belge</th><th>Vade</th><th class="r">Açık</th><th class="r">Kapatılan</th></tr>
                </thead>
                <tbody>
                  @for (d of docs(); track d.id) {
                    <tr>
                      <td>{{ d.label }}</td>
                      <td>{{ d.dueDate }}</td>
                      <td class="r">{{ fmt(d.openAmount, d.currency) }}</td>
                      <td class="r">
                        <input type="number" step="0.01" min="0" [max]="d.openAmount" [ngModel]="alloc()[d.id] ?? null" [ngModelOptions]="{ standalone: true }"
                          (ngModelChange)="setAlloc(d.id, $event)" [attr.aria-label]="d.label + ' kapatılan tutar'" />
                      </td>
                    </tr>
                  }
                </tbody>
              </table>
              <p class="muted">Dağıtılan {{ fmt(allocated(), currency()) }} · kalan {{ fmt(remaining(), currency()) }}{{ remaining() > 0 ? ' (avans)' : '' }}</p>
            }
          </div>
        }
      </mat-dialog-content>
      <mat-dialog-actions align="end">
        <button mat-button type="button" mat-dialog-close>Vazgeç</button>
        <button mat-flat-button type="submit" [disabled]="busy() || remaining() < 0">Kaydet</button>
      </mat-dialog-actions>
    </form>
  `,
})
export class PaymentDialog extends DialogBase {
  private readonly api = inject(FinanceApi);
  private readonly clientsApi = inject(ClientsApi);
  private readonly ref = inject<MatDialogRef<PaymentDialog, Payment>>(MatDialogRef);
  protected readonly data = inject<PaymentDialogData>(MAT_DIALOG_DATA);
  protected readonly title = {
    ClientCollection: 'Tahsilat ekle',
    ClientRefund: 'Müşteriye iade ödemesi',
    SupplierPayment: 'Ödeme ekle',
    Transfer: 'Virman (hesaplar arası)',
  }[this.data.kind];
  protected readonly clients = signal<{ id: string; name: string }[]>([]);
  protected readonly suppliers = signal<Supplier[]>([]);
  protected readonly accounts = signal<Account[]>([]);
  protected readonly docs = signal<OpenDoc[]>([]);
  protected readonly alloc = signal<Record<string, number | null>>({});
  protected readonly allocatable = computed(() => this.data.kind === 'ClientCollection' || this.data.kind === 'SupplierPayment');

  protected readonly form = inject(FormBuilder).group({
    clientId: [this.data.clientId ?? (null as string | null)],
    supplierId: [this.data.supplierId ?? (null as string | null)],
    accountId: [null as string | null, Validators.required],
    targetAccountId: [null as string | null],
    date: [todayIso(), Validators.required],
    amount: [null as number | null, [Validators.required, Validators.min(0.01)]],
    exchangeRate: [null as number | null],
    description: [''],
  });
  private readonly values = signal(this.form.getRawValue());

  protected readonly currency = computed(() => this.accounts().find((a) => a.id === this.values().accountId)?.currency ?? 'TRY');
  protected readonly targets = computed(() => this.accounts().filter((a) => a.id !== this.values().accountId && a.currency === this.currency()));
  protected readonly allocated = computed(() => roundMoney(Object.values(this.alloc()).reduce<number>((s, v) => s + (Number(v) || 0), 0)));
  protected readonly remaining = computed(() => roundMoney((Number(this.values().amount) || 0) - this.allocated()));
  private docsKey = '';
  private allDocs: OpenDoc[] = [];

  constructor() {
    super();
    this.form.valueChanges.subscribe(() => {
      this.values.set(this.form.getRawValue());
      this.refreshDocs();
    });
    forkJoin({
      accounts: this.api.accounts(),
      clients: this.clientsApi.list({ ...LOOKUP_PAGE, status: 'Active' }),
      suppliers: this.api.suppliers(),
    }).subscribe({
      next: ({ accounts, clients, suppliers }) => {
        this.accounts.set(accounts);
        this.clients.set(clients.items.map((c) => ({ id: c.id, name: c.name })));
        this.suppliers.set(suppliers);
        if (accounts.length === 1) this.form.controls.accountId.setValue(accounts[0].id);
        this.refreshDocs();
      },
      error: (e: unknown) => this.error.set(toApiError(e).message),
    });
  }

  protected fmt(amount: number, currency: string): string {
    return formatAmount(amount, currency);
  }

  protected err(name: string): string | null {
    return controlError(this.form.get(name));
  }

  protected setAlloc(id: string, value: number | null): void {
    this.alloc.update((a) => ({ ...a, [id]: value === null || (value as unknown) === '' ? null : Number(value) }));
  }

  protected auto(): void {
    const result = autoAllocate(Number(this.values().amount) || 0, this.docs());
    this.alloc.set(Object.fromEntries(result.map((r) => [r.documentId, r.amount])));
  }

  /** Loads the party's open documents once per party; the visible list follows the account currency. */
  private refreshDocs(): void {
    if (!this.allocatable()) return;
    const v = this.values();
    const key = this.data.kind === 'ClientCollection' ? `c:${v.clientId}` : `s:${v.supplierId}`;
    if (key !== this.docsKey) {
      this.docsKey = key;
      this.allDocs = [];
      this.docs.set([]);
      this.alloc.set({});
      if (this.data.kind === 'ClientCollection' && v.clientId) {
        this.api.invoices({ clientId: v.clientId, openOnly: true, pageSize: 100 }).subscribe((r) => {
          this.allDocs = r.items.map((i) => ({ id: i.id, label: i.number ?? '—', dueDate: i.dueDate, currency: i.currency, openAmount: i.openAmount }));
          this.applyCurrency(true);
        });
      } else if (this.data.kind === 'SupplierPayment') {
        this.api.expenses({ supplierId: v.supplierId, openOnly: true, pageSize: 100 }).subscribe((r) => {
          this.allDocs = r.items
            .filter((e) => e.supplierId === v.supplierId)
            .map((e) => ({ id: e.id, label: e.documentNumber ? `${e.documentNumber} · ${e.description}` : e.description, dueDate: e.dueDate ?? e.expenseDate, currency: e.currency, openAmount: e.openAmount }));
          this.applyCurrency(true);
        });
      }
      return;
    }
    this.applyCurrency(false);
  }

  private applyCurrency(fresh: boolean): void {
    const currency = this.currency();
    const visible = this.allDocs.filter((d) => d.currency === currency);
    if (visible.map((d) => d.id).join() !== this.docs().map((d) => d.id).join()) {
      this.docs.set(visible);
      this.alloc.update((a) => Object.fromEntries(Object.entries(a).filter(([id]) => visible.some((d) => d.id === id))));
    }
    const preset = visible.find((d) => d.id === this.data.documentId);
    if (fresh && preset) {
      this.alloc.set({ [preset.id]: preset.openAmount });
      if (!this.form.controls.amount.value) this.form.controls.amount.setValue(preset.openAmount);
    }
  }

  protected save(): void {
    if (this.form.invalid || (this.data.kind === 'Transfer' && !this.form.controls.targetAccountId.value)) {
      this.form.markAllAsTouched();
      return;
    }
    const v = this.form.getRawValue();
    const allocations = Object.entries(this.alloc())
      .filter(([, amount]) => (Number(amount) || 0) > 0)
      .map(([documentId, amount]) => ({ documentId, amount: roundMoney(Number(amount)) }));
    this.busy.set(true);
    this.api
      .createPayment({
        kind: this.data.kind,
        accountId: v.accountId!,
        targetAccountId: this.data.kind === 'Transfer' ? v.targetAccountId : null,
        clientId: this.data.kind === 'ClientCollection' || this.data.kind === 'ClientRefund' ? v.clientId : null,
        supplierId: this.data.kind === 'SupplierPayment' ? v.supplierId : null,
        date: v.date,
        amount: Number(v.amount),
        exchangeRate: this.currency() !== 'TRY' && v.exchangeRate ? Number(v.exchangeRate) : null,
        description: v.description || null,
        allocations,
      })
      .subscribe({
        next: (p) => this.ref.close(p),
        error: (e: unknown) => this.fail(this.form, e, { 422: 'Kaydedilemedi: tutarlar açık bakiyeyi aşıyor ya da kur/hesap uygun değil.', 404: 'Hesap, müşteri veya belge bulunamadı.' }),
      });
  }
}

export const paymentTitle = (kind: PaymentKind) => paymentKindLabels[kind];

// ---- Expense categories -----------------------------------------------------------------------------

@Component({
  selector: 'app-categories-dialog',
  imports: [...DIALOG_IMPORTS, FormsModule, MatCheckboxModule],
  template: `
    <h2 mat-dialog-title>Gider kategorileri</h2>
    <mat-dialog-content>
      @if (error()) {
        <p class="form-error" role="alert">{{ error() }}</p>
      }
      @for (c of categories(); track c.id) {
        <div style="display: flex; gap: 8px; align-items: center; padding: 4px 0">
          <input [value]="c.name" (change)="rename(c, $any($event.target).value, c.isActive)" maxlength="80" style="flex: 1" [attr.aria-label]="c.name + ' adı'" />
          <mat-checkbox [checked]="c.isActive" (change)="rename(c, c.name, $event.checked)">Aktif</mat-checkbox>
          <span class="muted" style="min-width: 60px">{{ c.expenseCount }} gider</span>
          <button mat-button type="button" [disabled]="c.expenseCount > 0" (click)="remove(c)">Sil</button>
        </div>
      }
      <div style="display: flex; gap: 8px; margin-top: 12px">
        <input [(ngModel)]="newName" placeholder="Yeni kategori" maxlength="80" style="flex: 1" aria-label="Yeni kategori adı" />
        <button mat-stroked-button type="button" [disabled]="!newName.trim()" (click)="add()">Ekle</button>
      </div>
    </mat-dialog-content>
    <mat-dialog-actions align="end">
      <button mat-flat-button type="button" mat-dialog-close>Kapat</button>
    </mat-dialog-actions>
  `,
})
export class CategoriesDialog extends DialogBase {
  private readonly api = inject(FinanceApi);
  protected readonly categories = signal<ExpenseCategory[]>([]);
  protected newName = '';

  constructor() {
    super();
    this.reload();
  }

  protected add(): void {
    this.api.createCategory(this.newName.trim()).subscribe({
      next: () => {
        this.newName = '';
        this.reload();
      },
      error: (e: unknown) => this.error.set(toApiError(e, { 409: 'Bu adla bir kategori zaten var.' }).message),
    });
  }

  protected rename(c: ExpenseCategory, name: string, isActive: boolean): void {
    if (!name.trim()) return;
    this.api.updateCategory(c.id, name.trim(), isActive).subscribe({
      next: () => this.reload(),
      error: (e: unknown) => this.error.set(toApiError(e, { 409: 'Bu adla bir kategori zaten var.' }).message),
    });
  }

  protected remove(c: ExpenseCategory): void {
    this.api.deleteCategory(c.id).subscribe({
      next: () => this.reload(),
      error: (e: unknown) => this.error.set(toApiError(e, { 409: 'Kullanılan kategori silinemez; pasif yapın.' }).message),
    });
  }

  private reload(): void {
    this.api.categories().subscribe({
      next: (c) => this.categories.set(c),
      error: (e: unknown) => this.error.set(toApiError(e).message),
    });
  }
}
