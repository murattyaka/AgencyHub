import { Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MAT_DIALOG_DATA, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { Observable } from 'rxjs';
import { Client, ClientStatus } from '../../core/api/api-models';
import { toApiError } from '../../core/api/api-error';
import { ClientsApi } from '../../core/api/resource-api';
import { applyServerErrors, controlError } from '../../shared/form-errors';
import { clientStatusLabels, entries } from '../../shared/labels';

@Component({
  selector: 'app-client-dialog',
  imports: [ReactiveFormsModule, MatDialogModule, MatFormFieldModule, MatInputModule, MatSelectModule, MatButtonModule],
  template: `
    <h2 mat-dialog-title>{{ client ? 'Müşteriyi düzenle' : 'Yeni müşteri' }}</h2>
    <form [formGroup]="form" (ngSubmit)="save()" novalidate>
      <mat-dialog-content class="form-grid">
        @if (error()) {
          <p class="form-error" role="alert">{{ error() }}</p>
        }
        <mat-form-field appearance="outline">
          <mat-label>Müşteri adı</mat-label>
          <input matInput formControlName="name" required cdkFocusInitial />
          <mat-error>{{ err('name') }}</mat-error>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>İletişim kişisi</mat-label>
          <input matInput formControlName="contactName" />
          <mat-error>{{ err('contactName') }}</mat-error>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>İletişim e-postası</mat-label>
          <input matInput formControlName="contactEmail" type="email" />
          <mat-error>{{ err('contactEmail') }}</mat-error>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Notlar</mat-label>
          <textarea matInput formControlName="notes" rows="3"></textarea>
          <mat-error>{{ err('notes') }}</mat-error>
        </mat-form-field>
        @if (client) {
          <mat-form-field appearance="outline">
            <mat-label>Durum</mat-label>
            <mat-select formControlName="status">
              @for (option of statuses; track option.value) {
                <mat-option [value]="option.value">{{ option.label }}</mat-option>
              }
            </mat-select>
          </mat-form-field>
        }
      </mat-dialog-content>
      <mat-dialog-actions align="end">
        <button mat-button type="button" mat-dialog-close>Vazgeç</button>
        <button mat-flat-button type="submit" [disabled]="busy()">Kaydet</button>
      </mat-dialog-actions>
    </form>
  `,
})
export class ClientDialog {
  private readonly api = inject(ClientsApi);
  private readonly dialogRef = inject<MatDialogRef<ClientDialog, Client>>(MatDialogRef);
  protected readonly client = inject<Client | null>(MAT_DIALOG_DATA);
  protected readonly statuses = entries(clientStatusLabels);
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);

  protected readonly form = inject(FormBuilder).nonNullable.group({
    name: [this.client?.name ?? '', [Validators.required, Validators.maxLength(200)]],
    contactName: [this.client?.contactName ?? '', [Validators.maxLength(100)]],
    contactEmail: [this.client?.contactEmail ?? '', [Validators.email, Validators.maxLength(256)]],
    notes: [this.client?.notes ?? '', [Validators.maxLength(2000)]],
    status: [this.client?.status ?? ('Active' as ClientStatus)],
  });

  protected err(name: string): string | null {
    return controlError(this.form.get(name));
  }

  protected save(): void {
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }

    const value = this.form.getRawValue();
    const body = {
      name: value.name,
      contactName: value.contactName || null,
      contactEmail: value.contactEmail || null,
      notes: value.notes || null,
    };
    const request: Observable<Client> = this.client
      ? this.api.update(this.client.id, { ...body, status: value.status })
      : this.api.create(body);

    this.busy.set(true);
    request.subscribe({
      next: (saved) => this.dialogRef.close(saved),
      error: (e: unknown) => {
        const apiError = toApiError(e, { 404: 'Müşteri bulunamadı; silinmiş olabilir.' });
        applyServerErrors(this.form, apiError);
        this.error.set(apiError.message);
        this.busy.set(false);
      },
    });
  }
}
