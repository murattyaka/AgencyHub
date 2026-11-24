import { Component, effect, inject, input, signal, untracked } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { toApiError } from '../../core/api/api-error';
import { CustomEntityType, CustomFieldDefinition, CustomFieldsApi, displayValue } from '../../core/api/customization-api';
import { Notifier } from '../../shared/notifier.service';

/**
 * Agency-defined fields of one client, project or task (ADR-046). Shows nothing when the agency has no fields for
 * this record type. Editing is saved separately from the record itself.
 */
@Component({
  selector: 'app-custom-fields',
  // Hidden (with any card styling the host gets) while the agency has no fields for this record type.
  host: { '[style.display]': "fields().length ? 'block' : 'none'" },
  imports: [MatButtonModule, MatCheckboxModule, MatFormFieldModule, MatInputModule, MatSelectModule],
  styles: `
    .grid {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(220px, 1fr));
      gap: 0 12px;
    }
    .wide {
      grid-column: 1 / -1;
    }
    dl {
      display: grid;
      grid-template-columns: max-content 1fr;
      gap: 4px 16px;
      margin: 0;
    }
    dt {
      color: var(--ah-muted);
    }
    dd {
      margin: 0;
      white-space: pre-line;
      word-break: break-word;
    }
    .head {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 8px;
      margin-bottom: 8px;
    }
    .head h3 {
      margin: 0;
      font: var(--mat-sys-title-small);
    }
    .error {
      color: var(--ah-bad);
      font: var(--mat-sys-body-small);
      margin: -14px 0 10px;
    }
    .check {
      margin: 4px 0 16px;
    }
  `,
  template: `
    @if (fields().length > 0) {
      <div class="head">
        <h3>{{ title() }}</h3>
        @if (canEdit() && !editing()) {
          <button mat-button type="button" (click)="startEdit()">Düzenle</button>
        }
      </div>
      @if (editing()) {
        <div class="grid">
          @for (f of fields(); track f.key) {
            @switch (f.type) {
              @case ('Choice') {
                <mat-form-field appearance="outline">
                  <mat-label>{{ f.label }}</mat-label>
                  <mat-select [value]="draft()[f.key] ?? null" (selectionChange)="set(f.key, $event.value)" [required]="f.isRequired">
                    @if (!f.isRequired) {
                      <mat-option [value]="null">—</mat-option>
                    }
                    @for (o of f.options; track o) {
                      <mat-option [value]="o">{{ o }}</mat-option>
                    }
                  </mat-select>
                </mat-form-field>
              }
              @case ('Checkbox') {
                <mat-checkbox class="check" [checked]="draft()[f.key] === 'true'" (change)="set(f.key, $event.checked ? 'true' : 'false')">{{ f.label }}</mat-checkbox>
              }
              @case ('LongText') {
                <mat-form-field appearance="outline" class="wide">
                  <mat-label>{{ f.label }}</mat-label>
                  <textarea matInput rows="3" maxlength="4000" [value]="draft()[f.key] ?? ''" (input)="set(f.key, $any($event.target).value)" [required]="f.isRequired"></textarea>
                </mat-form-field>
              }
              @default {
                <mat-form-field appearance="outline">
                  <mat-label>{{ f.label }}</mat-label>
                  <input
                    matInput
                    [type]="f.type === 'Number' ? 'number' : f.type === 'Date' ? 'date' : 'text'"
                    maxlength="200"
                    [value]="draft()[f.key] ?? ''"
                    (input)="set(f.key, $any($event.target).value)"
                    [required]="f.isRequired"
                  />
                </mat-form-field>
              }
            }
            @if (errors()['values.' + f.key]; as e) {
              <div class="error wide">{{ e.join(' ') }}</div>
            }
          }
        </div>
        <div>
          <button mat-flat-button type="button" (click)="save()" [disabled]="busy()">Kaydet</button>
          <button mat-button type="button" (click)="cancel()" [disabled]="busy()">Vazgeç</button>
        </div>
      } @else {
        <dl>
          @for (f of fields(); track f.key) {
            <dt>{{ f.label }}</dt>
            <dd>{{ show(f, values()[f.key]) }}</dd>
          }
        </dl>
      }
    }
  `,
})
export class CustomFieldsPanel {
  private readonly api = inject(CustomFieldsApi);
  private readonly notifier = inject(Notifier);

  readonly entityType = input.required<CustomEntityType>();
  readonly entityId = input.required<string>();
  readonly canEdit = input(false);
  readonly title = input('Özel alanlar');

  protected readonly fields = signal<CustomFieldDefinition[]>([]);
  protected readonly values = signal<Record<string, string | null>>({});
  protected readonly draft = signal<Record<string, string | null>>({});
  protected readonly editing = signal(false);
  protected readonly busy = signal(false);
  protected readonly errors = signal<Record<string, string[]>>({});

  constructor() {
    effect(() => {
      const type = this.entityType();
      const id = this.entityId();
      untracked(() => this.load(type, id));
    });
  }

  protected show(field: CustomFieldDefinition, value: string | null | undefined): string {
    return displayValue(field.type, value);
  }

  protected startEdit(): void {
    this.draft.set({ ...this.values() });
    this.errors.set({});
    this.editing.set(true);
  }

  protected cancel(): void {
    this.editing.set(false);
    this.errors.set({});
  }

  protected set(key: string, value: string | null): void {
    this.draft.update((d) => ({ ...d, [key]: value === '' ? null : value }));
  }

  protected save(): void {
    this.busy.set(true);
    this.api.saveValues(this.entityType(), this.entityId(), this.draft()).subscribe({
      next: (result) => {
        this.fields.set(result.fields);
        this.values.set(result.values);
        this.editing.set(false);
        this.busy.set(false);
        this.notifier.success('Özel alanlar kaydedildi.');
      },
      error: (e: unknown) => {
        const apiError = toApiError(e, { 400: 'Özel alanlarda düzeltilmesi gereken yerler var.' });
        this.errors.set(apiError.fieldErrors);
        this.notifier.error(apiError);
        this.busy.set(false);
      },
    });
  }

  private load(type: CustomEntityType, id: string): void {
    this.api.values(type, id).subscribe({
      next: (result) => {
        this.fields.set(result.fields);
        this.values.set(result.values);
      },
      error: () => this.fields.set([]), // the panel stays hidden; the record page itself reports load errors
    });
  }
}
