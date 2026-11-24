import { Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MAT_DIALOG_DATA, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { Observable } from 'rxjs';
import { Client, Project, ProjectStatus } from '../../core/api/api-models';
import { toApiError } from '../../core/api/api-error';
import { ProjectsApi } from '../../core/api/resource-api';
import { applyServerErrors, controlError } from '../../shared/form-errors';
import { entries, projectStatusLabels } from '../../shared/labels';
import { CustomFieldsPanel } from '../customization/custom-fields-panel';

export interface ProjectDialogData {
  project: Project | null;
  clients: Client[];
  defaultClientId: string | null;
}

@Component({
  selector: 'app-project-dialog',
  imports: [ReactiveFormsModule, MatDialogModule, MatFormFieldModule, MatInputModule, MatSelectModule, MatButtonModule, CustomFieldsPanel],
  template: `
    <h2 mat-dialog-title>{{ data.project ? 'Projeyi düzenle' : 'Yeni proje' }}</h2>
    <form [formGroup]="form" (ngSubmit)="save()" novalidate>
      <mat-dialog-content class="form-grid">
        @if (error()) {
          <p class="form-error" role="alert">{{ error() }}</p>
        }
        @if (!data.project) {
          <mat-form-field appearance="outline">
            <mat-label>Müşteri</mat-label>
            <mat-select formControlName="clientId" required>
              @for (client of data.clients; track client.id) {
                <mat-option [value]="client.id">{{ client.name }}</mat-option>
              }
            </mat-select>
            @if (data.clients.length === 0) {
              <mat-hint>Önce bir müşteri ekleyin.</mat-hint>
            }
            <mat-error>{{ err('clientId') }}</mat-error>
          </mat-form-field>
        }
        <mat-form-field appearance="outline">
          <mat-label>Proje adı</mat-label>
          <input matInput formControlName="name" required />
          <mat-error>{{ err('name') }}</mat-error>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Açıklama</mat-label>
          <textarea matInput formControlName="description" rows="3"></textarea>
          <mat-error>{{ err('description') }}</mat-error>
        </mat-form-field>
        @if (data.project) {
          <mat-form-field appearance="outline">
            <mat-label>Durum</mat-label>
            <mat-select formControlName="status">
              @for (option of statuses; track option.value) {
                <mat-option [value]="option.value">{{ option.label }}</mat-option>
              }
            </mat-select>
          </mat-form-field>
          <app-custom-fields entityType="Project" [entityId]="data.project.id" [canEdit]="true" />
        }
      </mat-dialog-content>
      <mat-dialog-actions align="end">
        <button mat-button type="button" mat-dialog-close>Vazgeç</button>
        <button mat-flat-button type="submit" [disabled]="busy()">Kaydet</button>
      </mat-dialog-actions>
    </form>
  `,
})
export class ProjectDialog {
  private readonly api = inject(ProjectsApi);
  private readonly dialogRef = inject<MatDialogRef<ProjectDialog, Project>>(MatDialogRef);
  protected readonly data = inject<ProjectDialogData>(MAT_DIALOG_DATA);
  protected readonly statuses = entries(projectStatusLabels);
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);

  protected readonly form = inject(FormBuilder).nonNullable.group({
    clientId: [this.data.project?.clientId ?? this.data.defaultClientId ?? '', [Validators.required]],
    name: [this.data.project?.name ?? '', [Validators.required, Validators.maxLength(200)]],
    description: [this.data.project?.description ?? '', [Validators.maxLength(2000)]],
    status: [this.data.project?.status ?? ('Active' as ProjectStatus)],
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
    const request: Observable<Project> = this.data.project
      ? this.api.update(this.data.project.id, { name: value.name, description: value.description || null, status: value.status })
      : this.api.create({ clientId: value.clientId, name: value.name, description: value.description || null });

    this.busy.set(true);
    request.subscribe({
      next: (saved) => this.dialogRef.close(saved),
      error: (e: unknown) => {
        const apiError = toApiError(e, {
          404: 'Proje bulunamadı; silinmiş olabilir.',
          422: 'Seçilen müşteri bulunamadı.',
        });
        applyServerErrors(this.form, apiError);
        this.error.set(apiError.message);
        this.busy.set(false);
      },
    });
  }
}
