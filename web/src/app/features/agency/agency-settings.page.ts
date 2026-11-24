import { DatePipe } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { Agency } from '../../core/api/api-models';
import { toApiError } from '../../core/api/api-error';
import { applyServerErrors, controlError } from '../../shared/form-errors';
import { Notifier } from '../../shared/notifier.service';

@Component({
  selector: 'app-agency-settings-page',
  imports: [DatePipe, ReactiveFormsModule, MatFormFieldModule, MatInputModule, MatButtonModule],
  styles: `
    form {
      max-width: 480px;
      display: flex;
      flex-direction: column;
      gap: 8px;
    }
    dl {
      display: grid;
      grid-template-columns: max-content 1fr;
      gap: 8px 16px;
      margin: 0;
    }
    dt {
      color: var(--ah-muted);
    }
    dd {
      margin: 0;
      word-break: break-all;
    }
  `,
  template: `
    <section class="page">
      <header class="page-header"><h1>Ajans ayarları</h1></header>

      @if (agency(); as current) {
        <dl>
          <dt>Ajans kimliği</dt>
          <dd>{{ current.id }}</dd>
          <dt>Durum</dt>
          <dd>{{ current.status === 'Active' ? 'Aktif' : current.status }}</dd>
          <dt>Oluşturma</dt>
          <dd>{{ current.createdAtUtc | date: 'medium' }}</dd>
        </dl>

        <form [formGroup]="form" (ngSubmit)="save()" novalidate>
          <mat-form-field appearance="outline">
            <mat-label>Ajans adı</mat-label>
            <input matInput formControlName="name" required />
            <mat-error>{{ err('name') }}</mat-error>
          </mat-form-field>
          <div>
            <button mat-flat-button type="submit" [disabled]="busy() || form.pristine">Kaydet</button>
          </div>
        </form>
      } @else {
        <p class="muted">Yükleniyor…</p>
      }
    </section>
  `,
})
export class AgencySettingsPage {
  private readonly http = inject(HttpClient);
  private readonly notifier = inject(Notifier);

  protected readonly agency = signal<Agency | null>(null);
  protected readonly busy = signal(false);
  protected readonly form = inject(FormBuilder).nonNullable.group({
    name: ['', [Validators.required, Validators.minLength(2), Validators.maxLength(100)]],
  });

  constructor() {
    this.http.get<Agency>('/api/v1/agency').subscribe({
      next: (agency) => this.setAgency(agency),
      error: (e: unknown) => this.notifier.error(toApiError(e)),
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

    this.busy.set(true);
    this.http.put<Agency>('/api/v1/agency', this.form.getRawValue()).subscribe({
      next: (agency) => {
        this.setAgency(agency);
        this.notifier.success('Ajans adı güncellendi.');
        this.busy.set(false);
      },
      error: (e: unknown) => {
        const apiError = toApiError(e);
        applyServerErrors(this.form, apiError);
        this.notifier.error(apiError);
        this.busy.set(false);
      },
    });
  }

  private setAgency(agency: Agency): void {
    this.agency.set(agency);
    this.form.reset({ name: agency.name });
  }
}
