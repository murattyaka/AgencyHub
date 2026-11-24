import { Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MAT_DIALOG_DATA, MatDialog, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { Observable, map } from 'rxjs';
import { toApiError } from '../../core/api/api-error';
import {
  Activity,
  ActivityInput,
  ActivityType,
  AssignableUser,
  Contact,
  ContactInput,
  ConvertLeadResult,
  CrmApi,
  CrmOpportunity,
  Lead,
  LeadInput,
  LeadSource,
  OpenLeadStatus,
  OpportunityInput,
  activityTypeLabels,
  leadSourceLabels,
  localInputToUtc,
  openLeadStatusLabels,
  utcToLocalInput,
} from '../../core/api/crm-api';
import { entries } from '../../shared/labels';
import { applyServerErrors, controlError } from '../../shared/form-errors';

const PHONE_PATTERN = /^[0-9+()\-\s]*$/;

export interface NamedRef {
  id: string;
  name: string;
}

function numberOrNull(value: unknown): number | null {
  return value === null || value === undefined || value === '' ? null : Number(value);
}

// ---- Reason prompt ------------------------------------------------------------------------------

export interface ReasonDialogData {
  title: string;
  message: string;
  confirmText: string;
}

@Component({
  selector: 'app-reason-dialog',
  imports: [ReactiveFormsModule, MatDialogModule, MatFormFieldModule, MatInputModule, MatButtonModule],
  template: `
    <h2 mat-dialog-title>{{ data.title }}</h2>
    <form (ngSubmit)="submit()" novalidate>
      <mat-dialog-content>
        <p>{{ data.message }}</p>
        <mat-form-field appearance="outline" style="width: 100%">
          <mat-label>Neden</mat-label>
          <input matInput [formControl]="reason" required maxlength="300" cdkFocusInitial />
          <mat-error>{{ err() }}</mat-error>
        </mat-form-field>
      </mat-dialog-content>
      <mat-dialog-actions align="end">
        <button mat-button type="button" mat-dialog-close>Vazgeç</button>
        <button mat-flat-button type="submit">{{ data.confirmText }}</button>
      </mat-dialog-actions>
    </form>
  `,
})
export class ReasonDialog {
  protected readonly data = inject<ReasonDialogData>(MAT_DIALOG_DATA);
  private readonly ref = inject<MatDialogRef<ReasonDialog, string>>(MatDialogRef);
  protected readonly reason = inject(FormBuilder).nonNullable.control('', [Validators.required, Validators.maxLength(300)]);

  protected err(): string | null {
    return controlError(this.reason);
  }

  protected submit(): void {
    if (this.reason.invalid || !this.reason.value.trim()) {
      this.reason.markAsTouched();
      this.reason.setErrors({ required: true });
      return;
    }
    this.ref.close(this.reason.value.trim());
  }
}

/** Asks for a (required) reason; emits the reason or nothing when cancelled. */
export function askReason(dialog: MatDialog, data: ReasonDialogData): Observable<string | undefined> {
  return dialog.open<ReasonDialog, ReasonDialogData, string>(ReasonDialog, { data, width: '440px' }).afterClosed().pipe(map((r) => r));
}

// ---- Lead -----------------------------------------------------------------------------------------

export interface LeadDialogData {
  lead: Lead | null;
  users: AssignableUser[];
}

@Component({
  selector: 'app-lead-dialog',
  imports: [ReactiveFormsModule, MatDialogModule, MatFormFieldModule, MatInputModule, MatSelectModule, MatButtonModule],
  styles: `
    .grid {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(200px, 1fr));
      gap: 0 12px;
    }
    .full {
      grid-column: 1 / -1;
    }
  `,
  template: `
    <h2 mat-dialog-title>{{ data.lead ? 'Adayı düzenle' : 'Yeni aday' }}</h2>
    <form [formGroup]="form" (ngSubmit)="save()" novalidate>
      <mat-dialog-content>
        @if (error()) {
          <p class="form-error" role="alert">{{ error() }}</p>
        }
        <div class="grid">
          <mat-form-field appearance="outline">
            <mat-label>Kişi adı</mat-label>
            <input matInput formControlName="name" required maxlength="100" cdkFocusInitial />
            <mat-error>{{ err('name') }}</mat-error>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Firma</mat-label>
            <input matInput formControlName="company" maxlength="200" />
            <mat-hint>Dönüştürüldüğünde müşteri adı olur.</mat-hint>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>E-posta</mat-label>
            <input matInput type="email" formControlName="email" maxlength="256" />
            <mat-error>{{ err('email') }}</mat-error>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Telefon</mat-label>
            <input matInput type="tel" formControlName="phone" maxlength="30" />
            <mat-error>{{ err('phone') }}</mat-error>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Kaynak</mat-label>
            <mat-select formControlName="source">
              @for (o of sources; track o.value) {
                <mat-option [value]="o.value">{{ o.label }}</mat-option>
              }
            </mat-select>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Durum</mat-label>
            <mat-select formControlName="status">
              @for (o of statuses; track o.value) {
                <mat-option [value]="o.value">{{ o.label }}</mat-option>
              }
            </mat-select>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Sorumlu</mat-label>
            <mat-select formControlName="ownerUserId">
              <mat-option [value]="null">Atanmamış</mat-option>
              @for (u of data.users; track u.userId) {
                <mat-option [value]="u.userId">{{ u.displayName }}</mat-option>
              }
            </mat-select>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Tahmini değer (₺)</mat-label>
            <input matInput type="number" min="0" step="100" formControlName="estimatedValue" />
            <mat-error>{{ err('estimatedValue') }}</mat-error>
          </mat-form-field>
          <mat-form-field appearance="outline" class="full">
            <mat-label>Notlar</mat-label>
            <textarea matInput formControlName="notes" rows="3" maxlength="2000"></textarea>
          </mat-form-field>
        </div>
      </mat-dialog-content>
      <mat-dialog-actions align="end">
        <button mat-button type="button" mat-dialog-close>Vazgeç</button>
        <button mat-flat-button type="submit" [disabled]="busy()">Kaydet</button>
      </mat-dialog-actions>
    </form>
  `,
})
export class LeadDialog {
  protected readonly data = inject<LeadDialogData>(MAT_DIALOG_DATA);
  private readonly ref = inject<MatDialogRef<LeadDialog, Lead>>(MatDialogRef);
  private readonly api = inject(CrmApi);
  protected readonly sources = entries(leadSourceLabels);
  protected readonly statuses = entries(openLeadStatusLabels);
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);

  protected readonly form = inject(FormBuilder).group({
    name: [this.data.lead?.name ?? '', [Validators.required, Validators.maxLength(100)]],
    company: [this.data.lead?.company ?? '', Validators.maxLength(200)],
    email: [this.data.lead?.email ?? '', [Validators.email, Validators.maxLength(256)]],
    phone: [this.data.lead?.phone ?? '', [Validators.pattern(PHONE_PATTERN), Validators.maxLength(30)]],
    source: [(this.data.lead?.source ?? 'Website') as LeadSource],
    status: [(this.data.lead?.status ?? 'New') as OpenLeadStatus],
    ownerUserId: [this.data.lead?.ownerUserId ?? (null as string | null)],
    estimatedValue: [this.data.lead?.estimatedValue ?? (null as number | null), Validators.min(0)],
    notes: [this.data.lead?.notes ?? '', Validators.maxLength(2000)],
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
    const input: LeadInput = {
      name: v.name ?? '',
      company: v.company || null,
      email: v.email || null,
      phone: v.phone || null,
      source: v.source ?? 'Website',
      status: v.status ?? 'New',
      ownerUserId: v.ownerUserId,
      estimatedValue: numberOrNull(v.estimatedValue),
      notes: v.notes || null,
    };
    const lead = this.data.lead;
    this.busy.set(true);
    (lead ? this.api.updateLead(lead.id, input) : this.api.createLead(input)).subscribe({
      next: (saved) => this.ref.close(saved),
      error: (e: unknown) => {
        const apiError = toApiError(e, { 404: 'Aday bulunamadı.' });
        applyServerErrors(this.form, apiError);
        this.error.set(apiError.message);
        this.busy.set(false);
      },
    });
  }
}

// ---- Convert lead -----------------------------------------------------------------------------------

export interface ConvertDialogData {
  lead: Lead;
  clients: NamedRef[];
}

@Component({
  selector: 'app-convert-dialog',
  imports: [ReactiveFormsModule, MatDialogModule, MatFormFieldModule, MatInputModule, MatSelectModule, MatCheckboxModule, MatButtonModule],
  template: `
    <h2 mat-dialog-title>Müşteriye dönüştür</h2>
    <form [formGroup]="form" (ngSubmit)="save()" novalidate>
      <mat-dialog-content class="form-grid">
        @if (error()) {
          <p class="form-error" role="alert">{{ error() }}</p>
        }
        <p>
          <strong>{{ data.lead.company ?? data.lead.name }}</strong> müşteri olarak kaydedilecek; {{ data.lead.name }} birincil ilgili kişi olur ve adayın
          aktivite geçmişi müşteriye taşınır.
        </p>
        <mat-form-field appearance="outline">
          <mat-label>Müşteri</mat-label>
          <mat-select formControlName="existingClientId">
            <mat-option [value]="null">Yeni müşteri oluştur</mat-option>
            @for (c of data.clients; track c.id) {
              <mat-option [value]="c.id">{{ c.name }}</mat-option>
            }
          </mat-select>
          <mat-hint>Aday zaten müşterinizse mevcut kaydı seçin.</mat-hint>
        </mat-form-field>
        <mat-checkbox formControlName="createOpportunity">Satış fırsatı da aç</mat-checkbox>
        @if (form.controls.createOpportunity.value) {
          <mat-form-field appearance="outline">
            <mat-label>Fırsat başlığı</mat-label>
            <input matInput formControlName="opportunityTitle" maxlength="200" [placeholder]="(data.lead.company ?? data.lead.name) + ' – yeni iş'" />
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Tutar (₺)</mat-label>
            <input matInput type="number" min="0" step="100" formControlName="amount" />
          </mat-form-field>
        }
      </mat-dialog-content>
      <mat-dialog-actions align="end">
        <button mat-button type="button" mat-dialog-close>Vazgeç</button>
        <button mat-flat-button type="submit" [disabled]="busy()">Dönüştür</button>
      </mat-dialog-actions>
    </form>
  `,
})
export class ConvertDialog {
  protected readonly data = inject<ConvertDialogData>(MAT_DIALOG_DATA);
  private readonly ref = inject<MatDialogRef<ConvertDialog, ConvertLeadResult>>(MatDialogRef);
  private readonly api = inject(CrmApi);
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);

  protected readonly form = inject(FormBuilder).group({
    existingClientId: [null as string | null],
    createOpportunity: [true],
    opportunityTitle: ['', Validators.maxLength(200)],
    amount: [this.data.lead.estimatedValue ?? (null as number | null), Validators.min(0)],
  });

  protected save(): void {
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    const v = this.form.getRawValue();
    this.busy.set(true);
    this.api
      .convertLead(this.data.lead.id, {
        existingClientId: v.existingClientId,
        createOpportunity: !!v.createOpportunity,
        opportunityTitle: v.opportunityTitle || null,
        amount: numberOrNull(v.amount),
      })
      .subscribe({
        next: (result) => this.ref.close(result),
        error: (e: unknown) => {
          this.error.set(toApiError(e).message);
          this.busy.set(false);
        },
      });
  }
}

// ---- Opportunity ------------------------------------------------------------------------------------

export interface OpportunityDialogData {
  opportunity: CrmOpportunity | null;
  clients: NamedRef[];
  users: AssignableUser[];
  clientId?: string;
}

@Component({
  selector: 'app-opportunity-dialog',
  imports: [ReactiveFormsModule, MatDialogModule, MatFormFieldModule, MatInputModule, MatSelectModule, MatButtonModule],
  styles: `
    .grid {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(200px, 1fr));
      gap: 0 12px;
    }
    .full {
      grid-column: 1 / -1;
    }
  `,
  template: `
    <h2 mat-dialog-title>{{ data.opportunity ? 'Fırsatı düzenle' : 'Yeni fırsat' }}</h2>
    <form [formGroup]="form" (ngSubmit)="save()" novalidate>
      <mat-dialog-content>
        @if (error()) {
          <p class="form-error" role="alert">{{ error() }}</p>
        }
        <div class="grid">
          <mat-form-field appearance="outline" class="full">
            <mat-label>Başlık</mat-label>
            <input matInput formControlName="title" required maxlength="200" cdkFocusInitial />
            <mat-error>{{ err('title') }}</mat-error>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Müşteri</mat-label>
            <mat-select formControlName="clientId" required>
              @for (c of data.clients; track c.id) {
                <mat-option [value]="c.id">{{ c.name }}</mat-option>
              }
            </mat-select>
            <mat-error>{{ err('clientId') }}</mat-error>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Sorumlu</mat-label>
            <mat-select formControlName="ownerUserId">
              <mat-option [value]="null">Atanmamış</mat-option>
              @for (u of data.users; track u.userId) {
                <mat-option [value]="u.userId">{{ u.displayName }}</mat-option>
              }
            </mat-select>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Tutar</mat-label>
            <input matInput type="number" min="0" step="100" formControlName="amount" required />
            <mat-error>{{ err('amount') }}</mat-error>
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
            <mat-label>Olasılık (%)</mat-label>
            <input matInput type="number" min="0" max="100" step="5" formControlName="probability" />
            <mat-hint>Boş: aşamaya göre otomatik.</mat-hint>
            <mat-error>{{ err('probability') }}</mat-error>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Beklenen kapanış</mat-label>
            <input matInput type="date" formControlName="expectedCloseDate" />
          </mat-form-field>
          <mat-form-field appearance="outline" class="full">
            <mat-label>Notlar</mat-label>
            <textarea matInput formControlName="notes" rows="3" maxlength="2000"></textarea>
          </mat-form-field>
        </div>
      </mat-dialog-content>
      <mat-dialog-actions align="end">
        <button mat-button type="button" mat-dialog-close>Vazgeç</button>
        <button mat-flat-button type="submit" [disabled]="busy()">Kaydet</button>
      </mat-dialog-actions>
    </form>
  `,
})
export class OpportunityDialog {
  protected readonly data = inject<OpportunityDialogData>(MAT_DIALOG_DATA);
  private readonly ref = inject<MatDialogRef<OpportunityDialog, CrmOpportunity>>(MatDialogRef);
  private readonly api = inject(CrmApi);
  protected readonly currencies = ['TRY', 'USD', 'EUR', 'GBP'];
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);

  protected readonly form = inject(FormBuilder).group({
    title: [this.data.opportunity?.title ?? '', [Validators.required, Validators.maxLength(200)]],
    clientId: [this.data.opportunity?.clientId ?? this.data.clientId ?? (null as string | null), Validators.required],
    ownerUserId: [this.data.opportunity?.ownerUserId ?? (null as string | null)],
    amount: [this.data.opportunity?.amount ?? (null as number | null), [Validators.required, Validators.min(0)]],
    currency: [this.data.opportunity?.currency ?? 'TRY'],
    probability: [null as number | null, [Validators.min(0), Validators.max(100)]],
    expectedCloseDate: [this.data.opportunity?.expectedCloseDate ?? (null as string | null)],
    notes: [this.data.opportunity?.notes ?? '', Validators.maxLength(2000)],
  });

  constructor() {
    if (this.data.opportunity || this.data.clientId) {
      this.form.controls.clientId.disable(); // the client of an opportunity is fixed
    }
    if (this.data.opportunity) {
      this.form.controls.probability.setValue(this.data.opportunity.probability);
    }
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
    const input: OpportunityInput = {
      clientId: v.clientId ?? '',
      title: v.title ?? '',
      amount: Number(v.amount ?? 0),
      currency: v.currency,
      ownerUserId: v.ownerUserId,
      expectedCloseDate: v.expectedCloseDate || null,
      notes: v.notes || null,
      probability: numberOrNull(v.probability),
    };
    const existing = this.data.opportunity;
    this.busy.set(true);
    (existing ? this.api.updateOpportunity(existing.id, input) : this.api.createOpportunity(input)).subscribe({
      next: (saved) => this.ref.close(saved),
      error: (e: unknown) => {
        const apiError = toApiError(e, { 404: 'Müşteri veya fırsat bulunamadı.' });
        applyServerErrors(this.form, apiError);
        this.error.set(apiError.message);
        this.busy.set(false);
      },
    });
  }
}

// ---- Activity ---------------------------------------------------------------------------------------

export interface ActivityDialogData {
  activity: Activity | null;
  users: AssignableUser[];
  /** Pre-set links (e.g. opened from a lead, an opportunity or a client page). */
  leadId?: string | null;
  opportunityId?: string | null;
  clientId?: string | null;
  /** Clients to choose from when no link is pre-set. */
  clients?: NamedRef[];
  contacts?: Contact[];
  /** Default type for a new entry. */
  type?: ActivityType;
}

@Component({
  selector: 'app-activity-dialog',
  imports: [ReactiveFormsModule, MatDialogModule, MatFormFieldModule, MatInputModule, MatSelectModule, MatCheckboxModule, MatButtonModule],
  styles: `
    .grid {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(200px, 1fr));
      gap: 0 12px;
    }
    .full {
      grid-column: 1 / -1;
    }
  `,
  template: `
    <h2 mat-dialog-title>{{ data.activity ? 'Aktiviteyi düzenle' : 'Yeni aktivite' }}</h2>
    <form [formGroup]="form" (ngSubmit)="save()" novalidate>
      <mat-dialog-content>
        @if (error()) {
          <p class="form-error" role="alert">{{ error() }}</p>
        }
        <div class="grid">
          <mat-form-field appearance="outline">
            <mat-label>Tür</mat-label>
            <mat-select formControlName="type">
              @for (o of types; track o.value) {
                <mat-option [value]="o.value">{{ o.label }}</mat-option>
              }
            </mat-select>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Sorumlu</mat-label>
            <mat-select formControlName="ownerUserId">
              <mat-option [value]="null">Ben</mat-option>
              @for (u of data.users; track u.userId) {
                <mat-option [value]="u.userId">{{ u.displayName }}</mat-option>
              }
            </mat-select>
          </mat-form-field>
          <mat-form-field appearance="outline" class="full">
            <mat-label>Konu</mat-label>
            <input matInput formControlName="subject" required maxlength="200" cdkFocusInitial />
            <mat-error>{{ err('subject') }}</mat-error>
          </mat-form-field>
          @if (showClientPicker) {
            <mat-form-field appearance="outline">
              <mat-label>Müşteri</mat-label>
              <mat-select formControlName="clientId" required>
                @for (c of data.clients ?? []; track c.id) {
                  <mat-option [value]="c.id">{{ c.name }}</mat-option>
                }
              </mat-select>
              <mat-error>{{ err('clientId') }}</mat-error>
            </mat-form-field>
          }
          @if ((data.contacts?.length ?? 0) > 0) {
            <mat-form-field appearance="outline">
              <mat-label>İlgili kişi</mat-label>
              <mat-select formControlName="contactId">
                <mat-option [value]="null">—</mat-option>
                @for (c of data.contacts ?? []; track c.id) {
                  <mat-option [value]="c.id">{{ c.fullName }}</mat-option>
                }
              </mat-select>
            </mat-form-field>
          }
          <mat-form-field appearance="outline">
            <mat-label>Planlanan zaman</mat-label>
            <input matInput type="datetime-local" formControlName="dueAt" />
            <mat-hint>Boş: yalnızca kayıt (geçmiş).</mat-hint>
          </mat-form-field>
          <mat-checkbox formControlName="completed" style="align-self: center">Tamamlandı</mat-checkbox>
          <mat-form-field appearance="outline" class="full">
            <mat-label>Açıklama / görüşme notu</mat-label>
            <textarea matInput formControlName="body" rows="4" maxlength="4000"></textarea>
          </mat-form-field>
        </div>
      </mat-dialog-content>
      <mat-dialog-actions align="end">
        <button mat-button type="button" mat-dialog-close>Vazgeç</button>
        <button mat-flat-button type="submit" [disabled]="busy()">Kaydet</button>
      </mat-dialog-actions>
    </form>
  `,
})
export class ActivityDialog {
  protected readonly data = inject<ActivityDialogData>(MAT_DIALOG_DATA);
  private readonly ref = inject<MatDialogRef<ActivityDialog, Activity>>(MatDialogRef);
  private readonly api = inject(CrmApi);
  protected readonly types = entries(activityTypeLabels);
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);

  private readonly existing = this.data.activity;
  /** A new activity without any pre-set link must be attached to a client. */
  protected readonly showClientPicker = !this.existing && !this.data.leadId && !this.data.opportunityId && !this.data.clientId;

  protected readonly form = inject(FormBuilder).group({
    type: [(this.existing?.type ?? this.data.type ?? 'Call') as ActivityType],
    subject: [this.existing?.subject ?? '', [Validators.required, Validators.maxLength(200)]],
    body: [this.existing?.body ?? '', Validators.maxLength(4000)],
    dueAt: [utcToLocalInput(this.existing?.dueAtUtc)],
    completed: [!!this.existing?.completedAtUtc],
    ownerUserId: [this.existing?.ownerUserId ?? (null as string | null)],
    clientId: [null as string | null, this.showClientPicker ? Validators.required : []],
    contactId: [this.existing?.contactId ?? (null as string | null)],
  });

  constructor() {
    if (this.existing) {
      this.form.controls.type.disable(); // the type of a logged entry does not change
      if (this.existing.completedAtUtc) {
        this.form.controls.completed.disable();
      }
    }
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
    const e = this.existing;
    const input: ActivityInput = {
      type: v.type ?? 'Call',
      subject: v.subject ?? '',
      body: v.body || null,
      dueAtUtc: localInputToUtc(v.dueAt),
      completed: !!v.completed,
      ownerUserId: v.ownerUserId,
      leadId: e?.leadId ?? this.data.leadId ?? null,
      opportunityId: e?.opportunityId ?? this.data.opportunityId ?? null,
      clientId: e?.clientId ?? this.data.clientId ?? v.clientId ?? null,
      contactId: v.contactId,
    };
    this.busy.set(true);
    (e ? this.api.updateActivity(e.id, input) : this.api.createActivity(input)).subscribe({
      next: (saved) => this.ref.close(saved),
      error: (err: unknown) => {
        const apiError = toApiError(err, { 404: 'Bağlı kayıt bulunamadı.' });
        applyServerErrors(this.form, apiError);
        this.error.set(apiError.message);
        this.busy.set(false);
      },
    });
  }
}

// ---- Contact ----------------------------------------------------------------------------------------

export interface ContactDialogData {
  clientId: string;
  contact: Contact | null;
}

@Component({
  selector: 'app-contact-dialog',
  imports: [ReactiveFormsModule, MatDialogModule, MatFormFieldModule, MatInputModule, MatCheckboxModule, MatButtonModule],
  template: `
    <h2 mat-dialog-title>{{ data.contact ? 'Kişiyi düzenle' : 'Yeni ilgili kişi' }}</h2>
    <form [formGroup]="form" (ngSubmit)="save()" novalidate>
      <mat-dialog-content class="form-grid">
        @if (error()) {
          <p class="form-error" role="alert">{{ error() }}</p>
        }
        <mat-form-field appearance="outline">
          <mat-label>Ad soyad</mat-label>
          <input matInput formControlName="fullName" required maxlength="100" cdkFocusInitial />
          <mat-error>{{ err('fullName') }}</mat-error>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Ünvan / görev</mat-label>
          <input matInput formControlName="title" maxlength="100" />
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>E-posta</mat-label>
          <input matInput type="email" formControlName="email" maxlength="256" />
          <mat-error>{{ err('email') }}</mat-error>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Telefon</mat-label>
          <input matInput type="tel" formControlName="phone" maxlength="30" />
          <mat-error>{{ err('phone') }}</mat-error>
        </mat-form-field>
        <mat-checkbox formControlName="isPrimary">Birincil kişi</mat-checkbox>
        <mat-form-field appearance="outline">
          <mat-label>Notlar</mat-label>
          <textarea matInput formControlName="notes" rows="2" maxlength="1000"></textarea>
        </mat-form-field>
      </mat-dialog-content>
      <mat-dialog-actions align="end">
        <button mat-button type="button" mat-dialog-close>Vazgeç</button>
        <button mat-flat-button type="submit" [disabled]="busy()">Kaydet</button>
      </mat-dialog-actions>
    </form>
  `,
})
export class ContactDialog {
  protected readonly data = inject<ContactDialogData>(MAT_DIALOG_DATA);
  private readonly ref = inject<MatDialogRef<ContactDialog, Contact>>(MatDialogRef);
  private readonly api = inject(CrmApi);
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);

  protected readonly form = inject(FormBuilder).nonNullable.group({
    fullName: [this.data.contact?.fullName ?? '', [Validators.required, Validators.maxLength(100)]],
    title: [this.data.contact?.title ?? '', Validators.maxLength(100)],
    email: [this.data.contact?.email ?? '', [Validators.email, Validators.maxLength(256)]],
    phone: [this.data.contact?.phone ?? '', [Validators.pattern(PHONE_PATTERN), Validators.maxLength(30)]],
    isPrimary: [this.data.contact?.isPrimary ?? false],
    notes: [this.data.contact?.notes ?? '', Validators.maxLength(1000)],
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
    const input: ContactInput = {
      clientId: this.data.clientId,
      fullName: v.fullName,
      title: v.title || null,
      email: v.email || null,
      phone: v.phone || null,
      isPrimary: v.isPrimary,
      notes: v.notes || null,
    };
    const c = this.data.contact;
    this.busy.set(true);
    (c ? this.api.updateContact(c.id, input) : this.api.createContact(input)).subscribe({
      next: (saved) => this.ref.close(saved),
      error: (e: unknown) => {
        const apiError = toApiError(e, { 404: 'Kişi bulunamadı.' });
        applyServerErrors(this.form, apiError);
        this.error.set(apiError.message);
        this.busy.set(false);
      },
    });
  }
}
