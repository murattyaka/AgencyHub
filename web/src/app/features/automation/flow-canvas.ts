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
import { ListKey, MAIN, countSteps, dropBlocker, errorPath, hasOffsets, insertStep, listAt, moveStep, offsetStep, pathKey, removeStep, replaceStep, resetOffsets } from './flow-ops';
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
    .canvas {
      min-width: 0;
    }
    .toolbar {
      display: flex;
      align-items: center;
      flex-wrap: wrap;
      gap: 4px;
      margin-bottom: 4px;
    }
    .zoom-btn {
      white-space: nowrap;
      padding: 0 8px;
      border: 1px solid var(--ah-outline);
      background: var(--ah-bg);
      color: inherit;
      border-radius: 8px;
      min-width: 32px;
      height: 28px;
      cursor: pointer;
      font: var(--mat-sys-label-large);
    }
    .zoom-btn.pct {
      min-width: 56px;
    }
    .zoom-btn:disabled {
      opacity: 0.4;
      cursor: default;
    }
    .zoom-btn.on {
      background: var(--ah-primary);
      color: var(--mat-sys-on-primary, #fff);
    }
    .grip {
      cursor: move;
      touch-action: none;
      padding: 0 4px;
      color: var(--ah-primary);
      font-size: 16px;
      line-height: 1;
    }
    .tether {
      position: absolute;
      left: 50%;
      top: 0;
      overflow: visible;
      pointer-events: none;
    }
    .tether line {
      stroke: var(--ah-primary);
      stroke-width: 1.5;
      stroke-dasharray: 4 3;
      opacity: 0.7;
    }
    .node.moved {
      box-shadow: 0 4px 12px rgb(0 0 0 / 25%);
      position: relative;
      z-index: 1;
    }
    .toolbar .hint {
      color: var(--ah-muted);
      font: var(--mat-sys-body-small);
      margin-left: 8px;
    }
    .map-title {
      margin: 16px 0 6px;
    }
    .minimap {
      border: 1px solid var(--ah-outline);
      border-radius: 8px;
      padding: 6px;
      max-height: 220px;
      overflow: auto;
    }
    .mini-list {
      display: flex;
      flex-direction: column;
      gap: 3px;
      min-width: 0;
    }
    .mini-paths {
      display: grid;
      grid-template-columns: 1fr 1fr;
      gap: 4px;
      border-left: 2px solid var(--ah-outline);
      padding-left: 4px;
      margin-left: 6px;
    }
    .mini {
      border: 1px solid var(--ah-outline);
      border-left: 3px solid var(--ah-primary);
      border-radius: 4px;
      background: var(--ah-bg);
      color: inherit;
      font: var(--mat-sys-label-small);
      text-align: left;
      padding: 1px 4px;
      cursor: pointer;
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
    }
    .mini.control {
      border-left-color: var(--ah-warn);
    }
    .mini.selected {
      outline: 2px solid var(--ah-primary);
    }
    .mini.invalid {
      border-color: var(--ah-bad);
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
      position: relative;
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
      <div class="canvas">
      <div class="toolbar" role="group" aria-label="Yakınlaştırma">
        <button type="button" class="zoom-btn" (click)="zoomBy(-0.1)" [disabled]="zoom() <= minZoom" aria-label="Uzaklaştır" title="Uzaklaştır">−</button>
        <button type="button" class="zoom-btn pct" (click)="resetZoom()" title="%100'e dön">%{{ zoomPercent() }}</button>
        <button type="button" class="zoom-btn" (click)="zoomBy(0.1)" [disabled]="zoom() >= maxZoom" aria-label="Yakınlaştır" title="Yakınlaştır">+</button>
        <button type="button" class="zoom-btn" [class.on]="free()" (click)="free.set(!free())" [attr.aria-pressed]="free()" title="Düğümleri tuvalde dilediğiniz yere kaydırın (yalnızca görünümü değiştirir, çalışma sırasını değil)">✥ Serbest taşı</button>
        @if (anyOffsets()) {
          <button type="button" class="zoom-btn" (click)="resetLayout()" title="Tüm düğümleri otomatik yerine döndür">Düzeni sıfırla</button>
        }
        <span class="hint">{{ free() ? 'Düğümdeki ✥ tutamacını sürükleyin. Çalışma sırası değişmez.' : 'Ctrl + fare tekerleği de yakınlaştırır' }}</span>
      </div>
      <div class="flow" aria-label="Akış tuvali" [style.zoom]="zoom()" (wheel)="onWheel($event)">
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
        @if (actions().length > 0) {
          <h3 class="map-title">Harita</h3>
          <nav class="minimap" aria-label="Akış haritası">
            <ng-container *ngTemplateOutlet="miniTpl; context: { key: main, steps: actions() }" />
          </nav>
        }
      </aside>

      <ng-template #miniTpl let-key="key" let-steps="steps">
        <div class="mini-list">
          @for (step of steps; track $index; let i = $index) {
            <button
              type="button"
              class="mini"
              [class.control]="info(step.type)?.control"
              [class.selected]="isSelected(key, i)"
              [class.invalid]="hasErrors(key, i)"
              (click)="jumpTo(key, i)"
              [title]="info(step.type)?.label ?? step.type"
              [attr.aria-label]="(info(step.type)?.label ?? step.type) + ' adımına git'"
            >
              {{ info(step.type)?.label ?? step.type }}
            </button>
            @if (step.type === branchType) {
              <div class="mini-paths">
                <ng-container *ngTemplateOutlet="miniTpl; context: { key: pathKey(keyIndex(key, i), 'then'), steps: step.then ?? [] }" />
                <ng-container *ngTemplateOutlet="miniTpl; context: { key: pathKey(keyIndex(key, i), 'else'), steps: step.else ?? [] }" />
              </div>
            }
          }
        </div>
      </ng-template>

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
          <!-- A branch contains drag items of its own paths: it starts moving only from its own ◆ handle (cdkDragHandle), so dragging an inner step never drags the branch. -->
          <div class="item" cdkDrag [cdkDragData]="stepData(step)">
            <button
              type="button"
              class="node"
              [class.control]="info(step.type)?.control"
              [class.selected]="isSelected(key, i)"
              [class.invalid]="hasErrors(key, i)"
              (click)="select(key, i)"
              [attr.data-node]="key + '#' + i"
              [style.transform]="transformOf(key, i, step)"
              [class.moved]="!!step.offsetX || !!step.offsetY"
              [attr.aria-label]="(info(step.type)?.label ?? step.type) + ' adımını düzenle'"
            >
              @if (step.type === branchType) {
                <span class="handle" cdkDragHandle title="Dalı sürükleyin ya da yan paneldeki ↑/↓ ile taşıyın" aria-hidden="true">◆</span>
              } @else {
                <span class="handle" cdkDragHandle title="Sürükleyin" aria-hidden="true">⋮⋮</span>
              }
              <span class="title">{{ info(step.type)?.label ?? step.type }}</span>
              @if (free()) {
                <span class="grip" role="presentation" title="Düğümü taşı" (pointerdown)="startMove($event, key, i, step)" (click)="$event.stopPropagation()">✥</span>
              } @else if (hasErrors(key, i)) {
                <span class="badge" title="Bu adımda düzeltilmesi gereken yer var">! hata</span>
              } @else {
                <span></span>
              }
              <span class="summary">{{ summary(step) }}</span>
            </button>
            @if (tether(key, i, step); as t) {
              <svg class="tether" width="1" height="1" aria-hidden="true"><line x1="0" y1="22" [attr.x2]="t.x" [attr.y2]="t.y + 22" /></svg>
            }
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

  protected readonly minZoom = 0.5;
  protected readonly maxZoom = 1.5;
  protected readonly zoom = signal(readZoom());
  protected readonly zoomPercent = computed(() => Math.round(this.zoom() * 100));

  /** Free-move mode: nodes can be shifted away from their automatic place (visual only, saved with the flow). */
  protected readonly free = signal(false);
  protected readonly anyOffsets = computed(() => hasOffsets(this.actions()));
  /** Position of the node being moved right now (committed on release, so the flow is not rebuilt on every pixel). */
  private readonly live = signal<{ key: ListKey; index: number; x: number; y: number } | null>(null);

  protected transformOf(key: ListKey, index: number, step: ActionDefinition): string | null {
    const live = this.live();
    const [x, y] = live && live.key === key && live.index === index ? [live.x, live.y] : [step.offsetX ?? 0, step.offsetY ?? 0];
    return x === 0 && y === 0 ? null : `translate(${x}px, ${y}px)`;
  }

  /** Where a moved node sits relative to its automatic place (null = not moved); a dashed line ties it back to the flow. */
  protected tether(key: ListKey, index: number, step: ActionDefinition): { x: number; y: number } | null {
    const live = this.live();
    const [x, y] = live && live.key === key && live.index === index ? [live.x, live.y] : [step.offsetX ?? 0, step.offsetY ?? 0];
    return x === 0 && y === 0 ? null : { x, y };
  }

  protected startMove(event: PointerEvent, key: ListKey, index: number, step: ActionDefinition): void {
    event.preventDefault();
    event.stopPropagation();
    const startX = event.clientX;
    const startY = event.clientY;
    const baseX = step.offsetX ?? 0;
    const baseY = step.offsetY ?? 0;
    const target = event.currentTarget as HTMLElement;
    target.setPointerCapture(event.pointerId);

    // Pointer distance is in screen pixels; the canvas is zoomed, so divide to move the node with the pointer.
    const at = (e: PointerEvent) => ({
      x: Math.round(baseX + (e.clientX - startX) / this.zoom()),
      y: Math.round(baseY + (e.clientY - startY) / this.zoom()),
    });
    const move = (e: PointerEvent) => this.live.set({ key, index, ...at(e) });
    const end = (e: PointerEvent) => {
      target.removeEventListener('pointermove', move);
      target.removeEventListener('pointerup', end);
      target.removeEventListener('pointercancel', end);
      const { x, y } = at(e);
      this.live.set(null);
      this.actionsChange.emit(offsetStep(this.actions(), key, index, x, y));
    };
    target.addEventListener('pointermove', move);
    target.addEventListener('pointerup', end);
    target.addEventListener('pointercancel', end);
  }

  protected resetLayout(): void {
    this.actionsChange.emit(resetOffsets(this.actions()));
  }

  protected zoomBy(delta: number): void {
    this.setZoom(this.zoom() + delta);
  }

  protected resetZoom(): void {
    this.setZoom(1);
  }

  protected onWheel(event: WheelEvent): void {
    if (event.ctrlKey) {
      event.preventDefault();
      this.zoomBy(event.deltaY < 0 ? 0.1 : -0.1);
    }
  }

  private setZoom(value: number): void {
    const clamped = Math.min(this.maxZoom, Math.max(this.minZoom, Math.round(value * 10) / 10));
    this.zoom.set(clamped);
    try {
      localStorage.setItem(ZOOM_KEY, String(clamped));
    } catch {
      // Storage may be unavailable (private window); the zoom simply is not remembered.
    }
  }

  /** Minimap click: select the step and bring its node into view. */
  protected jumpTo(key: ListKey, index: number): void {
    this.select(key, index);
    if (typeof document === 'undefined') {
      return;
    }
    document.querySelector(`app-flow-canvas [data-node="${key}#${index}"]`)?.scrollIntoView({ block: 'center', behavior: 'smooth' });
  }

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

const ZOOM_KEY = 'ah.flow-zoom';

function readZoom(): number {
  try {
    const value = Number(localStorage.getItem(ZOOM_KEY));
    return value >= 0.5 && value <= 1.5 ? value : 1;
  } catch {
    return 1;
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
