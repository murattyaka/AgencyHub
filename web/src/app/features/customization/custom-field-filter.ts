import { Component, computed, inject, input, model, output, signal } from '@angular/core';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { CustomEntityType, CustomFieldDefinition, CustomFieldsApi } from '../../core/api/customization-api';

export interface FieldOption {
  value: string;
  label: string;
}

/** Value choices for fields that offer a list (choice and checkbox); other types are typed. */
export function fieldValueOptions(def: CustomFieldDefinition): FieldOption[] {
  return def.type === 'Checkbox'
    ? [
        { value: 'true', label: 'Evet' },
        { value: 'false', label: 'Hayır' },
      ]
    : def.options.map((o) => ({ value: o, label: o }));
}

/** True when `key` names one of the definitions (used to validate keys stored in saved views). */
export function isKnownField(defs: readonly CustomFieldDefinition[], key: unknown): key is string {
  return typeof key === 'string' && defs.some((d) => d.key === key);
}

/**
 * "Özel alan" filter of a list: pick one custom field of the entity type and the wanted value.
 * Renders nothing when the agency has no custom fields for the type. `changed` fires after a key or value change.
 */
@Component({
  selector: 'app-custom-field-filter',
  imports: [MatFormFieldModule, MatInputModule, MatSelectModule],
  template: `
    @if (defs().length > 0) {
      <mat-form-field appearance="outline" subscriptSizing="dynamic">
        <mat-label>Özel alan</mat-label>
        <mat-select [value]="fieldKey()" (valueChange)="pickKey($event)">
          <mat-option [value]="null">Filtre yok</mat-option>
          @for (def of defs(); track def.key) {
            <mat-option [value]="def.key">{{ def.label }}</mat-option>
          }
        </mat-select>
      </mat-form-field>
      @if (active(); as def) {
        @if (def.type === 'Choice' || def.type === 'Checkbox') {
          <mat-form-field appearance="outline" subscriptSizing="dynamic">
            <mat-label>Değer</mat-label>
            <mat-select [value]="fieldValue()" (valueChange)="pickValue($event)">
              @for (option of options(); track option.value) {
                <mat-option [value]="option.value">{{ option.label }}</mat-option>
              }
            </mat-select>
          </mat-form-field>
        } @else {
          <mat-form-field appearance="outline" subscriptSizing="dynamic">
            <mat-label>{{ def.type === 'Date' ? 'Değer (YYYY-AA-GG)' : 'Değer' }}</mat-label>
            <input matInput [value]="fieldValue()" (change)="pickValue($any($event.target).value)" maxlength="200" />
          </mat-form-field>
        }
      }
    }
  `,
})
export class CustomFieldFilter {
  private readonly api = inject(CustomFieldsApi);

  readonly entityType = input.required<CustomEntityType>();
  readonly fieldKey = model<string | null>(null);
  readonly fieldValue = model('');
  readonly changed = output<void>();
  /** Emits the loaded definitions so the page can validate saved-view state. */
  readonly loaded = output<CustomFieldDefinition[]>();

  protected readonly defs = signal<CustomFieldDefinition[]>([]);
  protected readonly active = computed(() => this.defs().find((d) => d.key === this.fieldKey()) ?? null);
  protected readonly options = computed(() => {
    const def = this.active();
    return def ? fieldValueOptions(def) : [];
  });

  constructor() {
    queueMicrotask(() =>
      this.api.list(this.entityType()).subscribe({
        next: (defs) => {
          this.defs.set(defs);
          this.loaded.emit(defs);
        },
        error: () => this.defs.set([]),
      }),
    );
  }

  protected pickKey(key: string | null): void {
    const hadValue = this.fieldValue() !== '';
    this.fieldKey.set(key);
    this.fieldValue.set('');
    if (!key || hadValue) {
      this.changed.emit();
    }
  }

  protected pickValue(value: string): void {
    this.fieldValue.set(value.trim());
    this.changed.emit();
  }
}
