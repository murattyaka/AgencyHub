import { Component, computed, input, output } from '@angular/core';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import {
  ActionDefinition,
  ActionParameter,
  AutomationCatalog,
  BRANCH_ACTION,
  ConditionGroup,
  TriggerField,
  errorsAt,
  insertPlaceholder,
  isParameterVisible,
} from '../../core/api/automation-api';
import { Assignee } from '../../core/api/work-api';
import { ConditionEditor } from './condition-editor';

/**
 * Settings of ONE step: its description, its parameters (with "Alan ekle" placeholder chips) and, for a Yes/No
 * branch, the question. Used by the list editor and by the canvas side panel (ADR-047). Branch paths are not
 * edited here.
 */
@Component({
  selector: 'app-step-form',
  imports: [MatFormFieldModule, MatInputModule, MatSelectModule, ConditionEditor],
  styles: `
    .help {
      color: var(--ah-muted);
      font: var(--mat-sys-body-small);
      margin: 0 0 12px;
    }
    .wide {
      width: 100%;
    }
    .chips {
      display: flex;
      flex-wrap: wrap;
      gap: 6px;
      margin: -8px 0 14px;
      align-items: center;
      font: var(--mat-sys-body-small);
      color: var(--ah-muted);
    }
    .chip {
      border: 1px solid var(--ah-outline);
      border-radius: 999px;
      padding: 2px 10px;
      background: transparent;
      color: var(--ah-on-surface);
      font: var(--mat-sys-label-small);
      cursor: pointer;
    }
    .chip:hover {
      background: var(--ah-card-hover);
    }
    .field-error {
      color: var(--ah-bad);
      font: var(--mat-sys-body-small);
      margin: -14px 0 12px;
    }
  `,
  template: `
    @if (info(); as info) {
      <p class="help">{{ info.description }}</p>
      @if (info.type === branchType) {
        <p class="help"><strong>Soru:</strong> aşağıdaki koşullar sağlanıyor mu?</p>
        <app-condition-editor
          [group]="action().conditions"
          [fields]="fields()"
          [catalog]="catalog()"
          [prefix]="path() + '.conditions'"
          [errors]="errors()"
          [keepEmpty]="true"
          (groupChange)="setConditions($event)"
        />
      }
      @for (p of info.parameters; track p.key) {
        @if (visible(p)) {
          @switch (p.type) {
            @case ('LongText') {
              <mat-form-field appearance="outline" class="wide">
                <mat-label>{{ p.label }}{{ p.required ? '' : ' (isteğe bağlı)' }}</mat-label>
                <textarea #el matInput rows="3" [value]="action().parameters[p.key] ?? ''" (input)="setParam(p.key, $any($event.target).value)" [attr.maxlength]="p.maxLength"></textarea>
              </mat-form-field>
              @if (p.template) {
                <div class="chips">
                  Alan ekle:
                  @for (f of fields(); track f.key) {
                    <button type="button" class="chip" (click)="insertField(p.key, f.key, el)">{{ f.label }}</button>
                  }
                </div>
              }
            }
            @case ('Choice') {
              <mat-form-field appearance="outline" class="wide">
                <mat-label>{{ p.label }}</mat-label>
                <mat-select [value]="action().parameters[p.key]" (selectionChange)="setParam(p.key, $event.value)">
                  @for (o of p.options ?? []; track o.value) {
                    <mat-option [value]="o.value">{{ o.label }}</mat-option>
                  }
                </mat-select>
              </mat-form-field>
            }
            @case ('Member') {
              <mat-form-field appearance="outline" class="wide">
                <mat-label>{{ p.label }}{{ p.required || p.requiredWhen ? '' : ' (isteğe bağlı)' }}</mat-label>
                <mat-select [value]="action().parameters[p.key]" (selectionChange)="setParam(p.key, $event.value)">
                  @if (!p.requiredWhen) {
                    <mat-option [value]="null">— Seçilmedi —</mat-option>
                  }
                  @for (m of members(); track m.userId) {
                    <mat-option [value]="m.userId">{{ m.displayName }}</mat-option>
                  }
                </mat-select>
              </mat-form-field>
            }
            @case ('Number') {
              <mat-form-field appearance="outline" class="wide">
                <mat-label>{{ p.label }}{{ p.required ? '' : ' (isteğe bağlı)' }}</mat-label>
                <input matInput type="number" [min]="p.min ?? 0" [max]="p.max ?? 365" [value]="action().parameters[p.key] ?? ''" (input)="setParam(p.key, $any($event.target).value)" />
                @if (!p.required) {
                  <mat-hint>Boş bırakılırsa son tarih verilmez.</mat-hint>
                }
              </mat-form-field>
            }
            @default {
              <mat-form-field appearance="outline" class="wide">
                <mat-label>{{ p.label }}{{ p.required ? '' : ' (isteğe bağlı)' }}</mat-label>
                <input #el matInput [value]="action().parameters[p.key] ?? ''" (input)="setParam(p.key, $any($event.target).value)" [attr.maxlength]="p.maxLength" />
              </mat-form-field>
              @if (p.template) {
                <div class="chips">
                  Alan ekle:
                  @for (f of fields(); track f.key) {
                    <button type="button" class="chip" (click)="insertField(p.key, f.key, el)">{{ f.label }}</button>
                  }
                </div>
              }
            }
          }
          @if (err(path() + '.' + p.key); as e) {
            <div class="field-error">{{ e }}</div>
          }
        }
      }
    }
    @for (part of ['type', 'then']; track part) {
      @if (err(path() + '.' + part); as e) {
        <div class="field-error">{{ e }}</div>
      }
    }
  `,
})
export class StepForm {
  readonly action = input.required<ActionDefinition>();
  readonly catalog = input.required<AutomationCatalog>();
  readonly fields = input.required<TriggerField[]>();
  readonly members = input<Assignee[]>([]);
  readonly errors = input<Record<string, string[]>>({});
  /** Server error path of the step, e.g. "actions[2]" or "actions[1].then[0]". */
  readonly path = input.required<string>();
  readonly actionChange = output<ActionDefinition>();

  protected readonly branchType = BRANCH_ACTION;
  protected readonly info = computed(() => this.catalog().actions.find((a) => a.type === this.action().type));

  protected visible(parameter: ActionParameter): boolean {
    return isParameterVisible(parameter, this.action());
  }

  protected err(path: string): string | null {
    const messages = errorsAt(this.errors(), path);
    return messages.length ? messages.join(' ') : null;
  }

  protected setParam(key: string, value: string | null): void {
    const a = this.action();
    this.actionChange.emit({ ...a, parameters: { ...a.parameters, [key]: value === '' ? null : value } });
  }

  protected setConditions(conditions: ConditionGroup | null): void {
    this.actionChange.emit({ ...this.action(), conditions: conditions ?? { match: 'All', rules: [] } });
  }

  protected insertField(key: string, fieldKey: string, element: HTMLInputElement | HTMLTextAreaElement): void {
    this.setParam(key, insertPlaceholder(this.action().parameters[key] ?? '', fieldKey, element.selectionStart));
    element.focus();
  }
}
