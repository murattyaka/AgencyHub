import { Component, computed, inject, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatButtonToggleModule } from '@angular/material/button-toggle';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatDialog } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { filter, switchMap } from 'rxjs';
import { toApiError } from '../../core/api/api-error';
import {
  CUSTOM_FIELD_TYPES,
  CustomEntityType,
  CustomFieldDefinition,
  CustomFieldType,
  CustomFieldsApi,
  entityTypeLabels,
  fieldTypeLabels,
  keyFromLabel,
} from '../../core/api/customization-api';
import { confirm } from '../../shared/confirm-dialog';
import { Notifier } from '../../shared/notifier.service';

interface Draft {
  id: string | null;
  label: string;
  type: CustomFieldType;
  options: string;
  isRequired: boolean;
}

/** Özel alanlar (Owner/Admin): fields the agency adds to clients, projects and tasks without code (ADR-046). */
@Component({
  selector: 'app-custom-fields-page',
  imports: [MatButtonModule, MatButtonToggleModule, MatCheckboxModule, MatFormFieldModule, MatInputModule, MatSelectModule],
  styles: `
    .list {
      display: grid;
      gap: 8px;
      margin: 12px 0;
    }
    .row {
      display: grid;
      grid-template-columns: 1fr auto;
      gap: 4px 12px;
      align-items: center;
      border: 1px solid var(--ah-outline);
      border-radius: 10px;
      padding: 8px 12px;
    }
    .meta {
      color: var(--ah-muted);
      font: var(--mat-sys-body-small);
    }
    .form {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(220px, 1fr));
      gap: 0 12px;
      align-items: start;
    }
    .wide {
      grid-column: 1 / -1;
    }
    .error {
      color: var(--ah-bad);
      font: var(--mat-sys-body-small);
    }
  `,
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <h1>Özel Alanlar</h1>
          <div class="subtitle">Müşteri, proje ve görev kayıtlarına kendi alanlarınızı ekleyin (ör. "Sektör", "Sözleşme bitişi", "Sprint"). Alanlar kayıt sayfalarında görünür; Akış Stüdyosu'nda koşul ve metin olarak kullanılabilir.</div>
        </div>
      </header>

      <mat-button-toggle-group [value]="entityType()" (change)="select($event.value)" aria-label="Kayıt türü">
        @for (t of entityTypes; track t) {
          <mat-button-toggle [value]="t">{{ entityLabels[t] }}</mat-button-toggle>
        }
      </mat-button-toggle-group>

      <div class="panel" style="margin-top: 16px">
        <h2>{{ entityLabels[entityType()] }} için alanlar</h2>
        @if (fields().length === 0) {
          <p class="muted">Henüz alan yok.</p>
        }
        <div class="list">
          @for (f of fields(); track f.id) {
            <div class="row">
              <div>
                <strong>{{ f.label }}</strong>
                @if (f.isRequired) {
                  <span class="meta"> · zorunlu</span>
                }
                <div class="meta">
                  {{ typeLabels[f.type] }}
                  @if (f.options.length) {
                    · {{ f.options.join(', ') }}
                  }
                  · Akış alanı: <code>{{ workflowKey(f) }}</code>
                </div>
              </div>
              <div>
                <button mat-button type="button" (click)="edit(f)">Düzenle</button>
                <button mat-button type="button" (click)="remove(f)">Sil</button>
              </div>
            </div>
          }
        </div>

        <h3>{{ draft().id ? 'Alanı düzenle' : 'Yeni alan' }}</h3>
        <div class="form">
          <mat-form-field appearance="outline">
            <mat-label>Alan adı</mat-label>
            <input matInput maxlength="60" [value]="draft().label" (input)="patch({ label: $any($event.target).value })" />
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Tür</mat-label>
            <mat-select [value]="draft().type" (selectionChange)="patch({ type: $event.value })" [disabled]="!!draft().id">
              @for (t of types; track t) {
                <mat-option [value]="t">{{ typeLabels[t] }}</mat-option>
              }
            </mat-select>
            @if (draft().id) {
              <mat-hint>Tür sonradan değiştirilemez.</mat-hint>
            }
          </mat-form-field>
          <mat-checkbox [checked]="draft().isRequired" (change)="patch({ isRequired: $event.checked })" style="margin-top: 12px">Zorunlu</mat-checkbox>
          @if (draft().type === 'Choice') {
            <mat-form-field appearance="outline" class="wide">
              <mat-label>Seçenekler (her satıra bir tane)</mat-label>
              <textarea matInput rows="4" [value]="draft().options" (input)="patch({ options: $any($event.target).value })"></textarea>
            </mat-form-field>
          }
        </div>
        @for (m of errorList(); track $index) {
          <div class="error">{{ m }}</div>
        }
        @if (!draft().id && draft().label.trim()) {
          <p class="meta">Anahtar: <code>{{ previewKey() }}</code> (değişmez; ad sonradan değiştirilebilir)</p>
        }
        <button mat-flat-button type="button" (click)="save()" [disabled]="busy() || !draft().label.trim()">{{ draft().id ? 'Kaydet' : 'Alan ekle' }}</button>
        @if (draft().id) {
          <button mat-button type="button" (click)="reset()">Vazgeç</button>
        }
      </div>
    </section>
  `,
})
export class CustomFieldsPage {
  private readonly api = inject(CustomFieldsApi);
  private readonly notifier = inject(Notifier);
  private readonly dialog = inject(MatDialog);

  protected readonly entityTypes: CustomEntityType[] = ['Client', 'Project', 'Task'];
  protected readonly entityLabels = entityTypeLabels;
  protected readonly types = CUSTOM_FIELD_TYPES;
  protected readonly typeLabels = fieldTypeLabels;

  protected readonly entityType = signal<CustomEntityType>('Client');
  protected readonly all = signal<CustomFieldDefinition[]>([]);
  protected readonly draft = signal<Draft>(emptyDraft());
  protected readonly busy = signal(false);
  protected readonly errors = signal<Record<string, string[]>>({});

  protected readonly fields = computed(() => this.all().filter((f) => f.entityType === this.entityType()));
  protected readonly errorList = computed(() => Object.values(this.errors()).flat());
  protected readonly previewKey = computed(() => keyFromLabel(this.draft().label));

  constructor() {
    this.load();
  }

  protected select(type: CustomEntityType): void {
    this.entityType.set(type);
    this.reset();
  }

  protected patch(change: Partial<Draft>): void {
    this.draft.update((d) => ({ ...d, ...change }));
  }

  protected edit(field: CustomFieldDefinition): void {
    this.errors.set({});
    this.draft.set({ id: field.id, label: field.label, type: field.type, options: field.options.join('\n'), isRequired: field.isRequired });
  }

  protected reset(): void {
    this.errors.set({});
    this.draft.set(emptyDraft());
  }

  protected workflowKey(field: CustomFieldDefinition): string {
    return field.entityType === 'Project' ? '—' : `{{cf${field.entityType}${field.key[0].toUpperCase()}${field.key.slice(1)}}}`;
  }

  protected save(): void {
    const d = this.draft();
    const existing = d.id ? this.all().find((f) => f.id === d.id) : undefined;
    const input = {
      entityType: this.entityType(),
      label: d.label.trim(),
      type: d.type,
      options: d.type === 'Choice' ? d.options.split('\n').map((o) => o.trim()).filter(Boolean) : null,
      isRequired: d.isRequired,
      sortOrder: existing?.sortOrder ?? null,
    };
    this.busy.set(true);
    (d.id ? this.api.update(d.id, input) : this.api.create(input)).subscribe({
      next: () => {
        this.busy.set(false);
        this.notifier.success(d.id ? 'Alan güncellendi.' : 'Alan eklendi.');
        this.reset();
        this.load();
      },
      error: (e: unknown) => {
        const apiError = toApiError(e, { 400: 'Alanda düzeltilmesi gereken yerler var.' });
        this.errors.set(apiError.fieldErrors);
        this.notifier.error(apiError);
        this.busy.set(false);
      },
    });
  }

  protected remove(field: CustomFieldDefinition): void {
    confirm(this.dialog, {
      title: 'Alanı sil',
      message: `"${field.label}" alanı silinecek. Kayıtlardaki değerleri bir sonraki kaydedişte kaldırılır; bu alanı kullanan akışlar yeniden yayınlanırken hata verir.`,
      confirmText: 'Sil',
    })
      .pipe(
        filter(Boolean),
        switchMap(() => this.api.delete(field.id)),
      )
      .subscribe({
        next: () => {
          this.notifier.success('Alan silindi.');
          this.load();
        },
        error: (e: unknown) => this.notifier.error(toApiError(e)),
      });
  }

  private load(): void {
    this.api.list().subscribe({
      next: (fields) => this.all.set(fields),
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }
}

function emptyDraft(): Draft {
  return { id: null, label: '', type: 'Text', options: '', isRequired: false };
}
