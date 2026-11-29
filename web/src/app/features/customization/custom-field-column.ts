import { Component, effect, inject, input, model, signal, untracked } from '@angular/core';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatSelectModule } from '@angular/material/select';
import { CustomEntityType, CustomFieldDefinition, CustomFieldsApi } from '../../core/api/customization-api';

/** Display text of a stored custom value ("true"/"false" become Evet/Hayır, dates dd.MM.yyyy). */
export function formatFieldValue(def: CustomFieldDefinition | null, value: string | undefined): string {
  if (value === undefined || value === '') {
    return '—';
  }
  if (def?.type === 'Checkbox') {
    return value === 'true' ? 'Evet' : 'Hayır';
  }
  if (def?.type === 'Date' && /^\d{4}-\d{2}-\d{2}$/.test(value)) {
    return `${value.slice(8, 10)}.${value.slice(5, 7)}.${value.slice(0, 4)}`;
  }
  return value;
}

/**
 * Lets the user show one custom field as an extra table column. Loads that field's values for the
 * visible record ids (`ids`) whenever they change and reports them through `values`.
 */
@Component({
  selector: 'app-custom-field-column',
  imports: [MatFormFieldModule, MatSelectModule],
  template: `
    @if (defs().length > 0) {
      <mat-form-field appearance="outline" subscriptSizing="dynamic">
        <mat-label>Sütun</mat-label>
        <mat-select [value]="columnKey()" (valueChange)="columnKey.set($event)">
          <mat-option [value]="null">Yok</mat-option>
          @for (def of defs(); track def.key) {
            <mat-option [value]="def.key">{{ def.label }}</mat-option>
          }
        </mat-select>
      </mat-form-field>
    }
  `,
})
export class CustomFieldColumn {
  private readonly api = inject(CustomFieldsApi);

  readonly entityType = input.required<CustomEntityType>();
  readonly defs = input.required<readonly CustomFieldDefinition[]>();
  /** Ids of the records currently shown (at most 100). */
  readonly ids = input.required<readonly string[]>();
  readonly columnKey = model<string | null>(null);
  readonly values = model<Record<string, string>>({});

  private readonly requestId = signal(0);

  constructor() {
    effect(() => {
      const key = this.columnKey();
      const ids = this.ids().slice(0, 100);
      untracked(() => this.load(key, ids));
    });
  }

  private load(key: string | null, ids: string[]): void {
    const current = this.requestId() + 1;
    this.requestId.set(current);
    if (!key || ids.length === 0) {
      this.values.set({});
      return;
    }
    this.api.column(this.entityType(), key, ids).subscribe({
      next: (map) => {
        if (this.requestId() === current) {
          this.values.set(map);
        }
      },
      error: () => {
        if (this.requestId() === current) {
          this.values.set({});
        }
      },
    });
  }
}
