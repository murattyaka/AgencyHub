import { Component, computed, input, output } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import {
  ActionDefinition,
  ActionInfo,
  AutomationCatalog,
  BRANCH_ACTION,
  TriggerDefinition,
  TriggerField,
  actionsFor,
  errorsAt,
  newAction,
} from '../../core/api/automation-api';
import { Assignee } from '../../core/api/work-api';
import { StepForm } from './step-form';

const MAX_STEPS = 10;

/**
 * Ordered steps of a workflow or of one branch path. A "Koşullu dal" step shows its question and two nested
 * lists ("Evet" / "Hayır") rendered by this same component (one level deep: no branch inside a branch).
 */
@Component({
  selector: 'app-step-list',
  imports: [MatButtonModule, MatFormFieldModule, MatInputModule, MatSelectModule, StepForm, StepList],
  styles: `
    .action {
      border: 1px solid var(--ah-outline);
      border-radius: 12px;
      padding: 14px 16px 4px;
      margin-bottom: 12px;
      background: var(--ah-bg);
    }
    .action.control {
      border-style: dashed;
    }
    .action-head {
      display: flex;
      align-items: center;
      gap: 8px;
      margin-bottom: 8px;
    }
    .action-head strong {
      flex: 1 1 auto;
    }
    .help {
      color: var(--ah-muted);
      font: var(--mat-sys-body-small);
      margin: 0 0 12px;
    }
    .wide {
      width: 100%;
    }
    .row {
      display: flex;
      flex-wrap: wrap;
      gap: 0 12px;
    }
    .row mat-form-field {
      flex: 1 1 200px;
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
    .paths {
      display: grid;
      grid-template-columns: 1fr 1fr;
      gap: 12px;
      margin-bottom: 12px;
    }
    .path {
      border-left: 3px solid var(--ah-good);
      padding: 4px 0 0 12px;
      min-width: 0;
    }
    .path.no {
      border-left-color: var(--ah-warn);
    }
    .path h4 {
      margin: 0 0 8px;
      font: var(--mat-sys-title-small);
    }
    @media (max-width: 900px) {
      .paths {
        grid-template-columns: 1fr;
      }
    }
  `,
  template: `
    @for (action of actions(); track $index; let i = $index; let last = $last; let first = $first) {
      <div class="action" [class.control]="actionInfo(action.type)?.control">
        <div class="action-head">
          <strong>{{ numberPrefix() }}{{ i + 1 }}. {{ actionInfo(action.type)?.label ?? action.type }}</strong>
          <button mat-button type="button" (click)="move(i, -1)" [disabled]="first" aria-label="Yukarı taşı">↑</button>
          <button mat-button type="button" (click)="move(i, 1)" [disabled]="last" aria-label="Aşağı taşı">↓</button>
          <button mat-button type="button" (click)="remove(i)">Kaldır</button>
        </div>
        <app-step-form
          [action]="action"
          [catalog]="catalog()"
          [fields]="fields()"
          [members]="members()"
          [errors]="errors()"
          [path]="path(i)"
          (actionChange)="replace(i, $event)"
        />
        @if (action.type === branchType) {
          <div class="paths" style="margin-top: 12px">
            <div class="path">
              <h4>Evet ise</h4>
              <app-step-list
                [actions]="action.then ?? []"
                [catalog]="catalog()"
                [trigger]="trigger()"
                [fields]="fields()"
                [members]="members()"
                [errors]="errors()"
                [prefix]="path(i) + '.then'"
                [numberPrefix]="numberPrefix() + (i + 1) + '. Evet › '"
                [insideBranch]="true"
                (actionsChange)="setPath(i, 'then', $event)"
              />
            </div>
            <div class="path no">
              <h4>Değilse (Hayır)</h4>
              <app-step-list
                [actions]="action.else ?? []"
                [catalog]="catalog()"
                [trigger]="trigger()"
                [fields]="fields()"
                [members]="members()"
                [errors]="errors()"
                [prefix]="path(i) + '.else'"
                [numberPrefix]="numberPrefix() + (i + 1) + '. Hayır › '"
                [insideBranch]="true"
                (actionsChange)="setPath(i, 'else', $event)"
              />
            </div>
          </div>
        }
      </div>
    }
    @if (err(prefix()); as e) {
      <div class="field-error" style="margin-top: 0">{{ e }}</div>
    }
    <div class="row">
      <mat-form-field appearance="outline">
        <mat-label>{{ insideBranch() ? 'Bu yola adım ekle' : 'Adım ekle' }}</mat-label>
        <mat-select [value]="null" (selectionChange)="add($event.value); $event.source.value = null" [disabled]="actions().length >= maxSteps">
          @for (a of businessActions(); track a.type) {
            <mat-option [value]="a.type">{{ a.label }}</mat-option>
          }
          @if (controlActions().length > 0) {
            <mat-optgroup label="Akış kontrolü">
              @for (a of controlActions(); track a.type) {
                <mat-option [value]="a.type">{{ a.label }}</mat-option>
              }
            </mat-optgroup>
          }
        </mat-select>
      </mat-form-field>
    </div>
  `,
})
export class StepList {
  readonly actions = input.required<ActionDefinition[]>();
  readonly catalog = input.required<AutomationCatalog>();
  readonly trigger = input.required<TriggerDefinition>();
  readonly fields = input.required<TriggerField[]>();
  readonly members = input<Assignee[]>([]);
  readonly errors = input<Record<string, string[]>>({});
  /** Server error path of this list, e.g. "actions" or "actions[2].then". */
  readonly prefix = input('actions');
  readonly numberPrefix = input('');
  readonly insideBranch = input(false);
  readonly actionsChange = output<ActionDefinition[]>();

  protected readonly branchType = BRANCH_ACTION;
  protected readonly maxSteps = MAX_STEPS;
  private readonly available = computed(() => actionsFor(this.trigger(), this.catalog(), this.insideBranch()));
  protected readonly businessActions = computed(() => this.available().filter((a) => !a.control));
  protected readonly controlActions = computed(() => this.available().filter((a) => a.control));

  protected actionInfo(type: string): ActionInfo | undefined {
    return this.catalog().actions.find((a) => a.type === type);
  }

  protected path(index: number): string {
    return `${this.prefix()}[${index}]`;
  }

  protected err(path: string): string | null {
    const messages = errorsAt(this.errors(), path);
    return messages.length ? messages.join(' ') : null;
  }

  protected add(type: string | null): void {
    const info = type ? this.actionInfo(type) : undefined;
    if (info) {
      this.actionsChange.emit([...this.actions(), newAction(info)]);
    }
  }

  protected move(index: number, delta: number): void {
    const actions = [...this.actions()];
    const target = index + delta;
    if (target >= 0 && target < actions.length) {
      [actions[index], actions[target]] = [actions[target], actions[index]];
      this.actionsChange.emit(actions);
    }
  }

  protected remove(index: number): void {
    this.actionsChange.emit(this.actions().filter((_, i) => i !== index));
  }

  protected replace(index: number, action: ActionDefinition): void {
    this.update(index, () => action);
  }

  protected setPath(index: number, path: 'then' | 'else', steps: ActionDefinition[]): void {
    this.update(index, (a) => ({ ...a, [path]: steps }));
  }

  private update(index: number, change: (a: ActionDefinition) => ActionDefinition): void {
    this.actionsChange.emit(this.actions().map((a, i) => (i === index ? change(a) : a)));
  }
}
