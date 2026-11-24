import { Component, input, output } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { AutomationCatalog, ConditionGroup, ConditionMatch, ConditionRule, TriggerField, errorsAt, operatorsFor } from '../../core/api/automation-api';

/**
 * "Alan · karşılaştırma · değer" rows with an All/Any switch. Used for the workflow's conditions and for the
 * question of a Yes/No branch. Emits a new group (or null when the last rule is removed and nullable).
 */
@Component({
  selector: 'app-condition-editor',
  imports: [MatButtonModule, MatFormFieldModule, MatInputModule, MatSelectModule],
  styles: `
    .row {
      display: flex;
      flex-wrap: wrap;
      gap: 0 12px;
    }
    .narrow {
      flex: 0 1 220px;
    }
    .rule {
      display: grid;
      grid-template-columns: minmax(160px, 1fr) minmax(140px, 0.8fr) minmax(160px, 1fr) auto;
      gap: 0 12px;
      align-items: start;
    }
    .field-error {
      color: var(--ah-bad);
      font: var(--mat-sys-body-small);
      margin: -14px 0 12px;
    }
    @media (max-width: 760px) {
      .rule {
        grid-template-columns: 1fr;
      }
    }
  `,
  template: `
    @if (rules().length > 1) {
      <div class="row">
        <mat-form-field appearance="outline" class="narrow">
          <mat-label>Eşleşme</mat-label>
          <mat-select [value]="group()?.match ?? 'All'" (selectionChange)="setMatch($event.value)">
            <mat-option value="All">Tümü sağlansın</mat-option>
            <mat-option value="Any">Herhangi biri yeterli</mat-option>
          </mat-select>
        </mat-form-field>
      </div>
    }
    @for (rule of rules(); track $index; let i = $index) {
      <div class="rule">
        <mat-form-field appearance="outline">
          <mat-label>Alan</mat-label>
          <mat-select [value]="rule.field" (selectionChange)="setField(i, $event.value)">
            @for (f of fields(); track f.key) {
              <mat-option [value]="f.key">{{ f.label }}</mat-option>
            }
          </mat-select>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Karşılaştırma</mat-label>
          <mat-select [value]="rule.operator" (selectionChange)="setRule(i, { operator: $event.value })">
            @for (o of operators(rule.field); track o.operator) {
              <mat-option [value]="o.operator">{{ o.label }}</mat-option>
            }
          </mat-select>
        </mat-form-field>
        @if (needsValue(rule)) {
          @if (field(rule.field)?.type === 'Choice') {
            <mat-form-field appearance="outline">
              <mat-label>Değer</mat-label>
              <mat-select [value]="rule.value" (selectionChange)="setRule(i, { value: $event.value })">
                @for (o of field(rule.field)?.options ?? []; track o.value) {
                  <mat-option [value]="o.value">{{ o.label }}</mat-option>
                }
              </mat-select>
            </mat-form-field>
          } @else {
            <mat-form-field appearance="outline">
              <mat-label>Değer</mat-label>
              <input
                matInput
                [type]="field(rule.field)?.type === 'Number' ? 'number' : 'text'"
                [value]="rule.value ?? ''"
                (input)="setRule(i, { value: $any($event.target).value })"
                maxlength="200"
              />
            </mat-form-field>
          }
        } @else {
          <span></span>
        }
        <button mat-button type="button" (click)="remove(i)">Kaldır</button>
      </div>
      @for (part of ['field', 'operator', 'value']; track part) {
        @if (err(prefix() + '.rules[' + i + '].' + part); as e) {
          <div class="field-error">{{ e }}</div>
        }
      }
    }
    @if (err(prefix()); as e) {
      <div class="field-error" style="margin-top: 0">{{ e }}</div>
    }
    <button mat-stroked-button type="button" (click)="add()" [disabled]="fields().length === 0 || rules().length >= 10">Koşul ekle</button>
  `,
})
export class ConditionEditor {
  readonly group = input<ConditionGroup | null | undefined>(null);
  readonly fields = input.required<TriggerField[]>();
  readonly catalog = input.required<AutomationCatalog>();
  /** Server error path of the group, e.g. "conditions" or "actions[1].conditions". */
  readonly prefix = input.required<string>();
  readonly errors = input<Record<string, string[]>>({});
  /** Branch questions keep an empty group instead of null. */
  readonly keepEmpty = input(false);
  readonly groupChange = output<ConditionGroup | null>();

  protected rules(): ConditionRule[] {
    return this.group()?.rules ?? [];
  }

  protected field(key: string | undefined): TriggerField | undefined {
    return this.fields().find((f) => f.key === key);
  }

  protected operators(fieldKey: string | undefined) {
    return operatorsFor(this.field(fieldKey), this.catalog());
  }

  protected needsValue(rule: ConditionRule): boolean {
    return this.catalog().operators.find((o) => o.operator === rule.operator)?.needsValue ?? true;
  }

  protected err(path: string): string | null {
    const messages = errorsAt(this.errors(), path);
    return messages.length ? messages.join(' ') : null;
  }

  protected setMatch(match: ConditionMatch): void {
    this.emit(this.rules(), match);
  }

  protected add(): void {
    const field = this.fields()[0];
    const operator = this.operators(field?.key)[0];
    if (field && operator) {
      this.emit([...this.rules(), { field: field.key, operator: operator.operator, value: null }]);
    }
  }

  protected setField(index: number, fieldKey: string): void {
    const operator = this.operators(fieldKey)[0]?.operator ?? 'Equals';
    this.setRule(index, { field: fieldKey, operator, value: null });
  }

  protected setRule(index: number, patch: Partial<ConditionRule>): void {
    this.emit(this.rules().map((r, i) => (i === index ? { ...r, ...patch } : r)));
  }

  protected remove(index: number): void {
    this.emit(this.rules().filter((_, i) => i !== index));
  }

  private emit(rules: ConditionRule[], match: ConditionMatch = this.group()?.match ?? 'All'): void {
    this.groupChange.emit(rules.length || this.keepEmpty() ? { match, rules } : null);
  }
}
