import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MAT_DIALOG_DATA, MatDialog, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { filter, switchMap } from 'rxjs';
import { confirm } from '../../shared/confirm-dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { Website } from '../../core/api/api-models';
import { toApiError } from '../../core/api/api-error';
import {
  Assignee,
  TaskEvent,
  TaskInput,
  TaskItem,
  TaskPriority,
  TaskStatus,
  TaskType,
  TasksApi,
  describeEvent,
  taskPriorityLabels,
  taskStatusLabels,
  taskTypeLabels,
} from '../../core/api/work-api';
import { entries } from '../../shared/labels';
import { applyServerErrors, controlError } from '../../shared/form-errors';
import { Notifier } from '../../shared/notifier.service';
import { CustomFieldsPanel } from '../customization/custom-fields-panel';

export interface TaskDialogData {
  taskId: string | null;
  websites: Website[];
  assignees: Assignee[];
  canEdit: boolean;
  canDelete: boolean;
}

/** Result: 'saved' or 'deleted' when something changed (the board reloads), undefined otherwise. */
export type TaskDialogResult = 'saved' | 'deleted' | undefined;

@Component({
  selector: 'app-task-dialog',
  imports: [DatePipe, ReactiveFormsModule, MatDialogModule, MatFormFieldModule, MatInputModule, MatSelectModule, MatButtonModule, CustomFieldsPanel],
  styles: `
    .grid {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(200px, 1fr));
      gap: 0 12px;
    }
    .full {
      grid-column: 1 / -1;
    }
    h3 {
      font-size: 0.95rem;
      margin: 16px 0 8px;
    }
    .history {
      list-style: none;
      padding: 0;
      margin: 0;
      display: flex;
      flex-direction: column;
      gap: 8px;
      max-height: 260px;
      overflow: auto;
    }
    .history li {
      font-size: 0.875rem;
      border-left: 3px solid var(--ah-border, rgba(127, 127, 127, 0.3));
      padding-left: 10px;
    }
    .history li.comment {
      border-left-color: var(--ah-primary, #2457e6);
    }
    .history .meta {
      color: var(--ah-muted);
      font-size: 0.78rem;
    }
    .inline {
      display: flex;
      gap: 8px;
      align-items: flex-start;
      flex-wrap: wrap;
    }
    .inline mat-form-field {
      flex: 1 1 200px;
    }
    .inline .hours {
      flex: 0 0 110px;
    }
    .inline button {
      margin-top: 10px;
    }
    .stats {
      color: var(--ah-muted);
      font-size: 0.85rem;
      margin: 4px 0 0;
    }
  `,
  template: `
    <h2 mat-dialog-title>{{ data.taskId ? 'Görev' : 'Yeni görev' }}</h2>
    <mat-dialog-content>
      <form [formGroup]="form" novalidate class="grid" id="task-form" (ngSubmit)="save()">
        <mat-form-field appearance="outline" class="full">
          <mat-label>Başlık</mat-label>
          <input matInput formControlName="title" required maxlength="200" />
          <mat-error>{{ err('title') }}</mat-error>
        </mat-form-field>
        <mat-form-field appearance="outline" class="full">
          <mat-label>Açıklama</mat-label>
          <textarea matInput formControlName="description" rows="4" maxlength="4000"></textarea>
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
          <mat-label>Öncelik</mat-label>
          <mat-select formControlName="priority">
            @for (o of priorities; track o.value) {
              <mat-option [value]="o.value">{{ o.label }}</mat-option>
            }
          </mat-select>
        </mat-form-field>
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
          <mat-select formControlName="assigneeUserId">
            <mat-option [value]="null">Atanmamış</mat-option>
            @for (a of data.assignees; track a.userId) {
              <mat-option [value]="a.userId">{{ a.displayName }}</mat-option>
            }
          </mat-select>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Son tarih</mat-label>
          <input matInput type="date" formControlName="dueDate" />
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Web sitesi</mat-label>
          <mat-select formControlName="websiteId">
            <mat-option [value]="null">—</mat-option>
            @for (w of data.websites; track w.id) {
              <mat-option [value]="w.id">{{ w.name }}</mat-option>
            }
          </mat-select>
          <mat-hint>Proje, siteden otomatik bulunur.</mat-hint>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Tahmini süre (saat)</mat-label>
          <input matInput type="number" min="0" step="0.5" formControlName="estimatedHours" />
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Maliyet (₺)</mat-label>
          <input matInput type="number" min="0" step="1" formControlName="cost" />
        </mat-form-field>
      </form>

      @if (task(); as t) {
        <p class="stats">
          Harcanan: {{ t.spentHours }} sa{{ t.estimatedHours ? ' / tahmini ' + t.estimatedHours + ' sa' : '' }}
          @if (t.projectName) {
            · Proje: {{ t.projectName }}
          }
          · Oluşturma: {{ t.createdAtUtc | date: 'dd.MM.yyyy HH:mm' }}
        </p>

        @if (data.canEdit) {
          <h3>Çalışma kaydı ve yorum</h3>
          <div class="inline">
            <mat-form-field appearance="outline" class="hours" subscriptSizing="dynamic">
              <mat-label>Saat</mat-label>
              <input matInput type="number" min="0.25" max="24" step="0.25" #hours />
            </mat-form-field>
            <mat-form-field appearance="outline" subscriptSizing="dynamic">
              <mat-label>Not (opsiyonel)</mat-label>
              <input matInput #note maxlength="2000" />
            </mat-form-field>
            <button mat-stroked-button type="button" (click)="logTime(hours.value, note.value); hours.value = ''; note.value = ''">Süre ekle</button>
          </div>
          <div class="inline">
            <mat-form-field appearance="outline" subscriptSizing="dynamic">
              <mat-label>Yorum yaz</mat-label>
              <textarea matInput #comment rows="2" maxlength="2000"></textarea>
            </mat-form-field>
            <button mat-stroked-button type="button" (click)="addComment(comment.value); comment.value = ''">Gönder</button>
          </div>
        }

        @if (data.taskId) {
          <div style="margin: 12px 0">
            <app-custom-fields entityType="Task" [entityId]="data.taskId" [canEdit]="data.canEdit" />
          </div>
        }

        <h3>Geçmiş</h3>
        <ul class="history">
          @for (e of history(); track e.id) {
            <li [class.comment]="e.kind === 'Comment'">
              <div>{{ describe(e) }}</div>
              <div class="meta">{{ e.actorName ?? 'Sistem' }} · {{ e.atUtc | date: 'dd.MM.yyyy HH:mm' }}</div>
            </li>
          }
        </ul>
      }
    </mat-dialog-content>
    <mat-dialog-actions align="end">
      @if (data.canDelete && data.taskId) {
        <button mat-button type="button" (click)="remove()">Sil</button>
      }
      <span style="flex: 1"></span>
      <button mat-button type="button" (click)="close()">Kapat</button>
      @if (data.canEdit) {
        <button mat-flat-button type="submit" form="task-form" [disabled]="busy()">Kaydet</button>
      }
    </mat-dialog-actions>
  `,
})
export class TaskDialog {
  protected readonly data = inject<TaskDialogData>(MAT_DIALOG_DATA);
  private readonly ref = inject<MatDialogRef<TaskDialog, TaskDialogResult>>(MatDialogRef);
  private readonly api = inject(TasksApi);
  private readonly notifier = inject(Notifier);
  private readonly dialog = inject(MatDialog);

  protected readonly statuses = entries(taskStatusLabels);
  protected readonly priorities = entries(taskPriorityLabels);
  protected readonly types = entries(taskTypeLabels);
  protected readonly task = signal<TaskItem | null>(null);
  protected readonly history = signal<TaskEvent[]>([]);
  protected readonly busy = signal(false);
  private changed = false;
  private readonly names = computed(() => new Map(this.data.assignees.map((a) => [a.userId, a.displayName])));

  protected readonly form = inject(FormBuilder).group({
    title: ['', [Validators.required, Validators.maxLength(200)]],
    description: [null as string | null, Validators.maxLength(4000)],
    status: ['Todo' as TaskStatus],
    priority: ['Medium' as TaskPriority],
    type: ['Task' as TaskType],
    assigneeUserId: [null as string | null],
    dueDate: [null as string | null],
    websiteId: [null as string | null],
    estimatedHours: [null as number | null, Validators.min(0)],
    cost: [null as number | null, Validators.min(0)],
  });

  constructor() {
    if (!this.data.canEdit) {
      this.form.disable();
    }
    if (this.data.taskId) {
      this.load(this.data.taskId);
    }
  }

  protected err(name: string): string | null {
    return controlError(this.form.get(name));
  }

  protected describe(event: TaskEvent): string {
    return describeEvent(event, this.names());
  }

  protected save(): void {
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }

    const v = this.form.getRawValue();
    const input: TaskInput = {
      title: v.title ?? '',
      description: v.description || null,
      status: v.status ?? 'Todo',
      priority: v.priority ?? 'Medium',
      type: v.type ?? 'Task',
      assigneeUserId: v.assigneeUserId,
      dueDate: v.dueDate || null,
      projectId: null, // derived from the website on the server
      websiteId: v.websiteId,
      estimatedHours: v.estimatedHours === null || (v.estimatedHours as unknown) === '' ? null : Number(v.estimatedHours),
      cost: v.cost === null || (v.cost as unknown) === '' ? null : Number(v.cost),
    };

    const id = this.data.taskId;
    this.busy.set(true);
    (id ? this.api.update(id, input) : this.api.create(input)).subscribe({
      next: () => this.ref.close('saved'),
      error: (e: unknown) => {
        const apiError = toApiError(e);
        applyServerErrors(this.form, apiError);
        this.notifier.error(apiError);
        this.busy.set(false);
      },
    });
  }

  protected addComment(text: string): void {
    const id = this.data.taskId;
    if (!id || !text.trim()) {
      return;
    }
    this.api.comment(id, text.trim()).subscribe({
      next: () => this.refreshHistory(id),
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  protected logTime(value: string, note: string): void {
    const id = this.data.taskId;
    const hours = Number(value);
    if (!id || !(hours > 0 && hours <= 24)) {
      this.notifier.error('Saat 0 ile 24 arasında olmalı.');
      return;
    }
    this.api.logTime(id, hours, note.trim() || null).subscribe({
      next: () => this.refreshHistory(id),
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  protected remove(): void {
    const id = this.data.taskId;
    if (!id) {
      return;
    }
    confirm(this.dialog, { title: 'Görevi sil', message: 'Görev ve tüm geçmişi kalıcı olarak silinecek. Bu işlem geri alınamaz.', confirmText: 'Sil' })
      .pipe(
        filter(Boolean),
        switchMap(() => this.api.delete(id)),
      )
      .subscribe({
      next: () => this.ref.close('deleted'),
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  protected close(): void {
    this.ref.close(this.changed ? 'saved' : undefined);
  }

  private refreshHistory(id: string): void {
    this.changed = true;
    this.api.get(id).subscribe((detail) => {
      this.task.set(detail.item);
      this.history.set([...detail.history].reverse());
    });
  }

  private load(id: string): void {
    this.api.get(id).subscribe({
      next: (detail) => {
        const t = detail.item;
        this.task.set(t);
        this.history.set([...detail.history].reverse());
        this.form.patchValue({
          title: t.title,
          description: t.description,
          status: t.status,
          priority: t.priority,
          type: t.type,
          assigneeUserId: t.assigneeUserId,
          dueDate: t.dueDate,
          websiteId: t.websiteId,
          estimatedHours: t.estimatedHours,
          cost: t.cost,
        });
      },
      error: (e: unknown) => {
        this.notifier.error(toApiError(e, { 404: 'Görev bulunamadı.' }));
        this.ref.close();
      },
    });
  }
}
