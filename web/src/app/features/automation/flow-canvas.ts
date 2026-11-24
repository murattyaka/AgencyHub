import { CdkDrag, CdkDragDrop, CdkDragHandle, CdkDropList } from '@angular/cdk/drag-drop';
import { NgTemplateOutlet } from '@angular/common';
import { Component, DestroyRef, computed, inject, input, output, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import {
  ActionDefinition,
  ActionInfo,
  AutomationCatalog,
  BRANCH_ACTION,
  TriggerDefinition,
  TriggerField,
  actionsFor,
  describeTrigger,
  newAction,
} from '../../core/api/automation-api';
import { Assignee } from '../../core/api/work-api';
import { ListKey, MAIN, countSteps, dropBlocker, errorPath, insertStep, listAt, moveStep, pathKey, removeStep, replaceStep } from './flow-ops';
import { StepForm } from './step-form';

/** What is being dragged: an existing step, or a new step from the palette. */
type DragData = { kind: 'step'; step: ActionDefinition } | { kind: 'palette'; info: ActionInfo };

interface Selection {
  key: ListKey;
  index: number;
}

const UNIT_LABELS: Record<string, string> = { Minutes: 'dakika', Hours: 'saat', Days: 'gün' };

/**
 * Görsel akış tuvali (ADR-047): the same definition as the list editor, drawn as a flow. Steps are dragged to
 * reorder or to move them into/out of Yes/No paths; new steps are dragged from the palette or added with "+".
 * Clicking a step opens its settings in the side panel. All rules (no branch in a branch, 10 steps per list,
 * 30 in total) are checked before a drop is accepted; the server validates again on save.
 */
@Component({
  selector: 'app-flow-canvas',
  imports: [NgTemplateOutlet, CdkDropList, CdkDrag, CdkDragHandle, MatButtonModule, StepForm],
  styles: `
    .layout {
      display: grid;
      grid-template-columns: minmax(0, 1fr) 340px;
      gap: 16px;
      align-items: start;
    }
    @media (max-width: 1100px) {
      .layout {
        grid-template-columns: 1fr;
      }
    }
    .flow {
      display: flex;
      flex-direction: column;
      align-items: center;
      padding: 8px 0 16px;
      overflow-x: auto;
    }
    .node {
      width: min(100%, 360px);
      border: 1px solid var(--ah-outline);
      border-left: 4px solid var(--ah-primary);
      border-radius: 12px;
      background: var(--ah-bg);
      padding: 8px 10px;
      display: grid;
      grid-template-columns: auto 1fr auto;
      gap: 2px 8px;
      align-items: center;
      cursor: pointer;
      text-align: left;
      color: inherit;
      font: inherit;
      box-sizing: border-box;
    }
    .node:hover {
      background: var(--ah-card-hover);
    }
    .node.control {
      border-left-color: var(--ah-warn);
      border-style: dashed solid dashed solid;
    }
    .node.start,
    .node.end {
      cursor: default;
      border-left-color: var(--ah-good);
      grid-template-columns: 1fr;
      text-align: center;
    }
    .node.end {
      width: auto;
      padding: 4px 18px;
      border-radius: 999px;
      border-left-width: 1px;
    }
    .node.selected {
      outline: 2px solid var(--ah-primary);
      outline-offset: 2px;
    }
    .node.invalid {
      border-color: var(--ah-bad);
    }
    .node .title {
      font: var(--mat-sys-label-large);
    }
    .node .summary {
      grid-column: 2 / 4;
      color: var(--ah-muted);
      font: var(--mat-sys-body-small);
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
    }
    .handle {
      cursor: grab;
      color: var(--ah-muted);
      user-select: none;
      padding: 0 2px;
      font-size: 16px;
      line-height: 1;
    }
    .badge {
      color: var(--ah-bad);
      font: var(--mat-sys-label-small);
    }
    .line {
      width: 2px;
      height: 18px;
      background: var(--ah-outline);
    }
    .list {
      display: flex;
      flex-direction: column;
      align-items: center;
      min-height: 36px;
      width: 100%;
    }
    .list.path {
      border: 1px dashed var(--ah-outline);
      border-radius: 12px;
      padding: 8px;
      box-sizing: border-box;
      min-height: 72px;
    }
    .item {
      display: flex;
      flex-direction: column;
      align-items: center;
      width: 100%;
    }
    .branch {
      display: flex;
      flex-direction: column;
      align-items: center;
      width: 100%;
    }
    .paths {
      display: grid;
      grid-template-columns: 1fr 1fr;
      gap: 12px;
      width: 100%;
      min-width: 520px;
    }
    .path-title {
      text-align: center;
      font: var(--mat-sys-label-large);
      margin: 4px 0;
    }
    .path-title.yes {
      color: var(--ah-good);
    }
    .path-title.no {
      color: var(--ah-warn);
    }
    .add {
      border: 1px dashed var(--ah-outline);
      background: transparent;
      color: var(--ah-muted);
      border-radius: 999px;
      width: 28px;
      height: 28px;
      cursor: pointer;
      font-size: 18px;
      line-height: 1;
    }
    .add.target {
      border-color: var(--ah-primary);
      color: var(--ah-primary);
    }
    .empty {
      color: var(--ah-muted);
      font: var(--mat-sys-body-small);
      padding: 8px;
    }
    .side {
      position: sticky;
      top: 8px;
      border: 1px solid var(--ah-outline);
      border-radius: 12px;
      padding: 12px 14px;
      background: var(--ah-bg);
      max-height: calc(100vh - 96px);
      overflow: auto;
    }
    .side h3 {
      margin: 0 0 8px;
      font: var(--mat-sys-title-small);
    }
    .palette {
      display: grid;
      gap: 6px;
    }
    .palette-item {
      border: 1px solid var(--ah-outline);
      border-left: 4px solid var(--ah-primary);
      border-radius: 10px;
      padding: 6px 10px;
      cursor: grab;
      background: var(--mat-sys-surface);
      font: var(--mat-sys-body-medium);
      text-align: left;
      color: inherit;
    }
    .palette-item.control {
      border-left-color: var(--ah-warn);
    }
    .group-title {
      color: var(--ah-muted);
      font: var(--mat-sys-label-medium);
      margin: 8px 0 2px;
    }
    .help {
      color: var(--ah-muted);
      font: var(--mat-sys-body-small);
      margin: 0 0 8px;
    }
    .notice {
      color: var(--ah-bad);
      font: var(--mat-sys-body-small);
      margin: 0 0 8px;
    }
    .cdk-drag-preview {
      box-shadow: 0 6px 18px rgb(0 0 0 / 25%);
      border-radius: 12px;
    }
    .cdk-drag-placeholder {
      opacity: 0.35;
    }
    .cdk-drop-list-dragging .item:not(.cdk-drag-placeholder) {
      transition: transform 200ms ease;
    }
  `,
  template: `
    <div class="layout">
      <div class="flow" aria-label="Akış tuvali">
        <div class="node start">
          <div>
            <div class="title">Başlangıç</div>
            <div class="summary" style="grid-column: 1">{{ triggerSummary() }}</div>
          </div>
        </div>
        @if (ruleCount() > 0) {
          <div class="line"></div>
          <div class="node start">
            <div>
              <div class="title">Koşullar</div>
              <div class="summary" style="grid-column: 1">{{ ruleCount() }} koşul uyarsa devam eder</div>
            </div>
          </div>
        }
        <div class="line"></div>

        <ng-container *ngTemplateOutlet="listTpl; context: { key: main, steps: actions(), inPath: false }" />

        <div class="line"></div>
        <div class="node end"><div class="title">Bitiş</div></div>
      </div>

      <aside class="side">
        @if (notice()) {
          <p class="notice" role="alert">{{ notice() }}</p>
        }
        @if (selectedStep(); as s) {
          <h3>{{ info(s.type)?.label ?? s.type }}</h3>
          <div class="bar" style="display: flex; gap: 4px; flex-wrap: wrap; margin-bottom: 8px">
            <button mat-button type="button" (click)="shift(-1)" [disabled]="selected()!.index === 0">↑ Yukarı</button>
            <button mat-button type="button" (click)="shift(1)" [disabled]="selected()!.index >= selectedListLength() - 1">↓ Aşağı</button>
            <button mat-button type="button" (click)="removeSelected()">Kaldır</button>
            <button mat-button type="button" (click)="selected.set(null)">Kapat</button>
          </div>
          <app-step-form
            [action]="s"
            [catalog]="catalog()"
            [fields]="fields()"
            [members]="members()"
            [errors]="errors()"
            [path]="selectedPath()"
            (actionChange)="updateSelected($event)"
          />
          @if (s.type === branchType) {
            <p class="help">"Evet" ve "Hayır" yollarına adımları tuvalde sürükleyerek ya da "+" ile ekleyin.</p>
          }
        } @else {
          <h3>Adımlar</h3>
          <p class="help">
            Bir adımı tuvaldeki bir bölüme sürükleyin ya da önce bir "+" düğmesine basıp buradan seçin.
            Adıma tıklayınca ayarları burada açılır. ({{ total() }}/30 adım)
          </p>
          <div class="palette" cdkDropList id="palette" [cdkDropListConnectedTo]="connected()" [cdkDropListSortingDisabled]="true" [cdkDropListEnterPredicate]="never" (cdkDropListDropped)="refused($event)">
            @for (a of business(); track a.type) {
              <button type="button" class="palette-item" cdkDrag [cdkDragData]="paletteData(a)" (click)="addFromPalette(a)">{{ a.label }}</button>
            }
            @if (control().length > 0) {
              <div class="group-title">Akış kontrolü</div>
              @for (a of control(); track a.type) {
                <button type="button" class="palette-item control" cdkDrag [cdkDragData]="paletteData(a)" (click)="addFromPalette(a)">{{ a.label }}</button>
              }
            }
          </div>
          @if (insertTarget(); as t) {
            <p class="help" style="margin-top: 8px">Seçtiğiniz adım "{{ targetLabel(t.key) }}" bölümüne {{ t.index + 1 }}. sıraya eklenecek.</p>
          }
        }
      </aside>

      <ng-template #listTpl let-key="key" let-steps="steps" let-inPath="inPath">
      <div
        class="list"
        [class.path]="inPath"
        cdkDropList
        [id]="key"
        [cdkDropListData]="key"
        [cdkDropListConnectedTo]="connected()"
        [cdkDropListEnterPredicate]="enterFor(key)"
        (cdkDropListDropped)="dropped($event)"
      >
        @for (step of steps; track $index; let i = $index; let last = $last) {
          <!-- A branch contains drag items of its own paths: nested cdkDrag would start together with them, so branches move with the ↑/↓ buttons. -->
          <div class="item" cdkDrag [cdkDragData]="stepData(step)" [cdkDragDisabled]="step.type === branchType">
            <button
              type="button"
              class="node"
              [class.control]="info(step.type)?.control"
              [class.selected]="isSelected(key, i)"
              [class.invalid]="hasErrors(key, i)"
              (click)="select(key, i)"
              [attr.aria-label]="(info(step.type)?.label ?? step.type) + ' adımını düzenle'"
            >
              @if (step.type === branchType) {
                <span class="handle" title="Dalı yan paneldeki ↑/↓ ile taşıyın" aria-hidden="true">◆</span>
              } @else {
                <span class="handle" cdkDragHandle title="Sürükleyin" aria-hidden="true">⋮⋮</span>
              }
              <span class="title">{{ info(step.type)?.label ?? step.type }}</span>
              @if (hasErrors(key, i)) {
                <span class="badge" title="Bu adımda düzeltilmesi gereken yer var">! hata</span>
              } @else {
                <span></span>
              }
              <span class="summary">{{ summary(step) }}</span>
            </button>
            @if (step.type === branchType) {
              <div class="branch">
                <div class="line"></div>
                <div class="paths">
                  <div>
                    <div class="path-title yes">Evet</div>
                    <ng-container *ngTemplateOutlet="listTpl; context: { key: pathKey(keyIndex(key, i), 'then'), steps: step.then ?? [], inPath: true }" />
                  </div>
                  <div>
                    <div class="path-title no">Hayır</div>
                    <ng-container *ngTemplateOutlet="listTpl; context: { key: pathKey(keyIndex(key, i), 'else'), steps: step.else ?? [], inPath: true }" />
                  </div>
                </div>
              </div>
            }
            <div class="line"></div>
            @if (last) {
              <ng-container *ngTemplateOutlet="addTpl; context: { key: key, index: i + 1 }" />
            }
          </div>
        } @empty {
          <span class="empty">{{ inPath ? 'Adım yok' : 'Henüz adım yok' }}</span>
          <ng-container *ngTemplateOutlet="addTpl; context: { key: key, index: 0 }" />
        }
      </div>
    </ng-template>

    <ng-template #addTpl let-key="key" let-index="index">
      <button
        type="button"
        class="add"
        [class.target]="insertTarget()?.key === key"
        (click)="chooseTarget(key, index)"
        [attr.aria-label]="targetLabel(key) + ' bölümüne adım ekle'"
        title="Adım ekle"
      >
        +
      </button>
    </ng-template>
    </div>
  `,
})
export class FlowCanvas {
  readonly actions = input.required<ActionDefinition[]>();
  readonly trigger = input.required<TriggerDefinition>();
  readonly ruleCount = input(0);
  readonly catalog = input.required<AutomationCatalog>();
  readonly fields = input.required<TriggerField[]>();
  readonly members = input<Assignee[]>([]);
  readonly errors = input<Record<string, string[]>>({});
  readonly actionsChange = output<ActionDefinition[]>();

  protected readonly main = MAIN;
  protected readonly branchType = BRANCH_ACTION;
  protected readonly pathKey = pathKey;
  protected readonly never = () => false;

  protected readonly selected = signal<Selection | null>(null);
  protected readonly insertTarget = signal<Selection | null>(null);
  protected readonly notice = signal<string | null>(null);

  /**
   * Lists a drag may enter, branch paths FIRST: paths sit inside the main list, and CDK takes the first connected
   * list under the pointer, so the inner path must win over the outer main list.
   */
  protected readonly connected = computed(() => [
    ...this.actions().flatMap((a, i) => (a.type === BRANCH_ACTION ? [pathKey(i, 'then'), pathKey(i, 'else')] : [])),
    MAIN,
  ]);

  protected readonly triggerSummary = computed(() => describeTrigger(this.trigger(), this.catalog()));
  protected readonly total = computed(() => countSteps(this.actions()));
  private readonly available = computed(() => actionsFor(this.trigger(), this.catalog()));
  protected readonly business = computed(() => this.available().filter((a) => !a.control));
  protected readonly control = computed(() => this.available().filter((a) => a.control));

  protected readonly selectedStep = computed(() => {
    const s = this.selected();
    return s ? (listAt(this.actions(), s.key)?.[s.index] ?? null) : null;
  });
  protected readonly selectedPath = computed(() => {
    const s = this.selected();
    return s ? `${errorPath(s.key)}[${s.index}]` : 'actions';
  });
  protected readonly selectedListLength = computed(() => {
    const s = this.selected();
    return s ? (listAt(this.actions(), s.key)?.length ?? 0) : 0;
  });

  protected info(type: string): ActionInfo | undefined {
    return this.catalog().actions.find((a) => a.type === type);
  }

  protected stepData(step: ActionDefinition): DragData {
    return { kind: 'step', step };
  }

  protected paletteData(info: ActionInfo): DragData {
    return { kind: 'palette', info };
  }

  /** Main-list index of the branch a path belongs to (lists inside paths are never branches). */
  protected keyIndex(key: ListKey, index: number): number {
    return key === MAIN ? index : -1;
  }

  private readonly predicates = new Map<ListKey, (drag: CdkDrag<DragData>) => boolean>();
  /**
   * Pointer position, read in the capture phase so it is current BEFORE the CDK decides which list is under the
   * pointer (cdkDragMoved arrives after that decision).
   */
  private pointer: { x: number; y: number } | null = null;

  constructor() {
    if (typeof document === 'undefined') {
      return;
    }
    const track = (event: MouseEvent | TouchEvent) => {
      const p = 'touches' in event ? event.touches[0] : event;
      if (p) {
        this.pointer = { x: p.clientX, y: p.clientY };
      }
    };
    const options = { capture: true, passive: true };
    document.addEventListener('mousemove', track, options);
    document.addEventListener('touchmove', track, options);
    inject(DestroyRef).onDestroy(() => {
      document.removeEventListener('mousemove', track, options);
      document.removeEventListener('touchmove', track, options);
    });
  }

  protected summary(step: ActionDefinition): string {
    return stepSummary(step, this.catalog());
  }

  /** Cached per list so the CDK input does not change on every change detection. */
  protected enterFor(key: ListKey): (drag: CdkDrag<DragData>) => boolean {
    const cached = this.predicates.get(key);
    if (cached) {
      return cached;
    }
    const predicate = (drag: CdkDrag<DragData>) => {
      // Over a branch's Yes/No row (paths and the gap between them) only the paths take steps; otherwise the outer
      // main list would grab the step in the gap and shift the layout under the pointer.
      if (key === MAIN && this.pointer && overPathsRow(this.pointer)) {
        return false;
      }
      const data = drag.data;
      const step = data.kind === 'step' ? data.step : newAction(data.info);
      const sameList = data.kind === 'step' && listAt(this.actions(), key)?.includes(data.step) === true;
      return dropBlocker(this.actions(), step, key, sameList) === null;
    };
    this.predicates.set(key, predicate);
    return predicate;
  }

  protected dropped(event: CdkDragDrop<ListKey, ListKey | string, DragData>): void {
    const to = event.container.data;
    const data = event.item.data;
    let next: ActionDefinition[] | null;

    // A path refuses branches, so CDK falls back to the outer main list under the pointer: refuse instead of
    // silently adding the branch somewhere else.
    const isBranch = data.kind === 'palette' ? data.info.type === BRANCH_ACTION : data.step.type === BRANCH_ACTION;
    if (isBranch && to === MAIN && overPath(event.dropPoint)) {
      this.notice.set('Bir dalın içine yeni bir koşullu dal eklenemez.');
      return;
    }
    if (data.kind === 'palette') {
      next = insertStep(this.actions(), to, event.currentIndex, newAction(data.info));
      this.notice.set(next ? null : 'Adım eklenemedi: bölüm dolu ya da akış 30 adım sınırında.');
      if (next) {
        this.emit(next, { key: to, index: Math.min(event.currentIndex, (listAt(next, to)?.length ?? 1) - 1) });
      }
      return;
    }

    const from = event.previousContainer.data as ListKey;
    next = moveStep(this.actions(), from, event.previousIndex, to, event.currentIndex);
    this.notice.set(next ? null : 'Bu adım oraya taşınamaz.');
    if (next) {
      const position = findStep(next, data.step);
      this.emit(next, position);
    }
  }

  /** A palette item came back to the palette: no list accepted it (e.g. a branch dropped on a Yes/No path). */
  protected refused(event: CdkDragDrop<unknown, unknown, DragData>): void {
    if (overPath(event.dropPoint) || overPathsRow(event.dropPoint)) {
      this.notice.set(event.item.data.kind === 'palette' && event.item.data.info.type === BRANCH_ACTION ? 'Bir dalın içine yeni bir koşullu dal eklenemez.' : 'Bu adım oraya bırakılamaz.');
    }
  }

  protected select(key: ListKey, index: number): void {
    this.insertTarget.set(null);
    this.notice.set(null);
    this.selected.set({ key, index });
  }

  protected isSelected(key: ListKey, index: number): boolean {
    const s = this.selected();
    return s?.key === key && s.index === index;
  }

  protected hasErrors(key: ListKey, index: number): boolean {
    const prefix = `definition.${errorPath(key)}[${index}]`;
    return Object.keys(this.errors()).some((k) => k === prefix || k.startsWith(prefix + '.'));
  }

  protected chooseTarget(key: ListKey, index: number): void {
    this.selected.set(null);
    this.notice.set(null);
    this.insertTarget.set({ key, index });
  }

  protected targetLabel(key: ListKey): string {
    if (key === MAIN) {
      return 'Ana akış';
    }
    const [, side] = key.split(':');
    return side === 'then' ? 'Evet yolu' : 'Hayır yolu';
  }

  protected addFromPalette(info: ActionInfo): void {
    const target = this.insertTarget() ?? { key: MAIN, index: this.actions().length };
    const next = insertStep(this.actions(), target.key, target.index, newAction(info));
    if (!next) {
      this.notice.set(info.type === BRANCH_ACTION && target.key !== MAIN ? 'Bir dalın içine yeni bir koşullu dal eklenemez.' : 'Adım eklenemedi: bölüm dolu ya da akış 30 adım sınırında.');
      return;
    }
    this.notice.set(null);
    this.insertTarget.set(null);
    this.emit(next, target);
  }

  protected updateSelected(step: ActionDefinition): void {
    const s = this.selected();
    if (s) {
      this.actionsChange.emit(replaceStep(this.actions(), s.key, s.index, step));
    }
  }

  protected shift(delta: number): void {
    const s = this.selected();
    if (!s) {
      return;
    }
    const next = moveStep(this.actions(), s.key, s.index, s.key, s.index + delta);
    if (next) {
      this.emit(next, { key: s.key, index: s.index + delta });
    }
  }

  protected removeSelected(): void {
    const s = this.selected();
    if (s) {
      this.selected.set(null);
      this.actionsChange.emit(removeStep(this.actions(), s.key, s.index));
    }
  }

  private emit(next: ActionDefinition[], select: Selection | null): void {
    this.actionsChange.emit(next);
    this.selected.set(select);
  }
}

function overPathsRow(point: { x: number; y: number }): boolean {
  const element = typeof document === 'undefined' ? null : document.elementFromPoint(point.x, point.y);
  return !!element?.closest('app-flow-canvas .paths');
}

function overPath(point: { x: number; y: number }): boolean {
  const element = typeof document === 'undefined' ? null : document.elementFromPoint(point.x, point.y);
  return !!element?.closest('app-flow-canvas .list.path');
}

/** Where a step object ended up after a move (selection follows it). */
function findStep(actions: ActionDefinition[], step: ActionDefinition): Selection | null {
  const main = actions.indexOf(step);
  if (main >= 0) {
    return { key: MAIN, index: main };
  }
  for (let b = 0; b < actions.length; b++) {
    for (const side of ['then', 'else'] as const) {
      const index = (actions[b][side] ?? []).indexOf(step);
      if (index >= 0) {
        return { key: pathKey(b, side), index };
      }
    }
  }
  return null;
}

/** Short description of a step for its canvas node. */
export function stepSummary(step: ActionDefinition, catalog: AutomationCatalog): string {
  const p = step.parameters;
  switch (step.type) {
    case 'flow.wait':
      return p['amount'] ? `${p['amount']} ${UNIT_LABELS[p['unit'] ?? ''] ?? ''}`.trim() : 'Süre seçilmedi';
    case 'flow.approval':
      return p['approver'] === 'Member' ? 'Seçili üye onaylar' : 'Yöneticilerden biri onaylar';
    case BRANCH_ACTION: {
      const n = step.conditions?.rules.length ?? 0;
      return n === 0 ? 'Koşul eklenmedi' : `${n} koşul (${step.conditions?.match === 'Any' ? 'herhangi biri' : 'tümü'})`;
    }
    default: {
      const text = p['title'] ?? p['subject'] ?? p['url'] ?? p['message'] ?? '';
      const label = catalog.actions.find((a) => a.type === step.type)?.label ?? '';
      return text ? (text.length > 60 ? `${text.slice(0, 57)}…` : text) : label;
    }
  }
}
