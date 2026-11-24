import { Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MAT_DIALOG_DATA, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { Observable } from 'rxjs';
import { Project, Website, WebsiteStatus } from '../../core/api/api-models';
import { toApiError } from '../../core/api/api-error';
import { WebsitesApi } from '../../core/api/resource-api';
import { applyServerErrors, controlError } from '../../shared/form-errors';
import { entries, websiteStatusLabels } from '../../shared/labels';

export interface WebsiteDialogData {
  website: Website | null;
  projects: Project[];
  defaultProjectId: string | null;
}

/** Quick client-side check only; the server applies the full URL policy (no IPs, internal hosts, ports...). */
const HTTP_URL = /^https?:\/\/[^\s/?#]+\.[^\s/?#]+(\/[^\s?#]*)?$/i;

@Component({
  selector: 'app-website-dialog',
  imports: [ReactiveFormsModule, MatDialogModule, MatFormFieldModule, MatInputModule, MatSelectModule, MatButtonModule],
  template: `
    <h2 mat-dialog-title>{{ data.website ? 'Web sitesini düzenle' : 'Yeni web sitesi' }}</h2>
    <form [formGroup]="form" (ngSubmit)="save()" novalidate>
      <mat-dialog-content class="form-grid">
        @if (error()) {
          <p class="form-error" role="alert">{{ error() }}</p>
        }
        @if (!data.website) {
          <mat-form-field appearance="outline">
            <mat-label>Proje</mat-label>
            <mat-select formControlName="projectId" required>
              @for (project of data.projects; track project.id) {
                <mat-option [value]="project.id">{{ project.name }}</mat-option>
              }
            </mat-select>
            @if (data.projects.length === 0) {
              <mat-hint>Önce bir proje ekleyin.</mat-hint>
            }
            <mat-error>{{ err('projectId') }}</mat-error>
          </mat-form-field>
        }
        <mat-form-field appearance="outline">
          <mat-label>Adres (URL)</mat-label>
          <input matInput formControlName="url" type="url" placeholder="https://www.ornek.com" required />
          <mat-hint>Alan adıyla girin; IP adresleri, özel portlar ve iç ağ adresleri kabul edilmez.</mat-hint>
          <mat-error>{{ err('url') }}</mat-error>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Görünen ad (isteğe bağlı)</mat-label>
          <input matInput formControlName="name" />
          <mat-error>{{ err('name') }}</mat-error>
        </mat-form-field>
        @if (data.website) {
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
export class WebsiteDialog {
  private readonly api = inject(WebsitesApi);
  private readonly dialogRef = inject<MatDialogRef<WebsiteDialog, Website>>(MatDialogRef);
  protected readonly data = inject<WebsiteDialogData>(MAT_DIALOG_DATA);
  protected readonly statuses = entries(websiteStatusLabels);
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);

  protected readonly form = inject(FormBuilder).nonNullable.group({
    projectId: [this.data.website?.projectId ?? this.data.defaultProjectId ?? '', [Validators.required]],
    url: [this.data.website?.url ?? '', [Validators.required, Validators.maxLength(500), Validators.pattern(HTTP_URL)]],
    name: [this.data.website?.name ?? '', [Validators.maxLength(200)]],
    status: [this.data.website?.status ?? ('Active' as WebsiteStatus)],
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
    const request: Observable<Website> = this.data.website
      ? this.api.update(this.data.website.id, { url: value.url.trim(), name: value.name || null, status: value.status })
      : this.api.create({ projectId: value.projectId, url: value.url.trim(), name: value.name || null });

    this.busy.set(true);
    request.subscribe({
      next: (saved) => this.dialogRef.close(saved),
      error: (e: unknown) => {
        const apiError = toApiError(e, {
          400: 'Adres kabul edilmedi. Alan adıyla, http(s) ve standart port kullanarak girin.',
          404: 'Web sitesi bulunamadı; silinmiş olabilir.',
          409: 'Bu adres ajansınızda zaten kayıtlı.',
          422: 'Seçilen proje bulunamadı.',
        });
        applyServerErrors(this.form, apiError);
        this.error.set(apiError.message);
        this.busy.set(false);
      },
    });
  }
}
