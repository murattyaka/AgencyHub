import { ActionDefinition, ConditionGroup, WorkflowDefinition } from '../../core/api/automation-api';

export type DiffKind = 'added' | 'removed' | 'changed';

export interface DiffLine {
  kind: DiffKind;
  text: string;
}

/** Returns the readable differences between the published version and the saved draft (Turkish lines). */
export function diffDefinitions(
  published: WorkflowDefinition,
  draft: WorkflowDefinition,
  labelOf: (actionType: string) => string = (t) => t,
): DiffLine[] {
  const lines: DiffLine[] = [];
  if (!same(published.trigger, draft.trigger)) {
    lines.push({ kind: 'changed', text: 'Tetikleyici değişti.' });
  }
  if (!same(normalizeGroup(published.conditions), normalizeGroup(draft.conditions))) {
    lines.push({ kind: 'changed', text: 'Koşullar değişti.' });
  }
  diffActions(published.actions, draft.actions, '', labelOf, lines);
  return lines;
}

function diffActions(before: ActionDefinition[], after: ActionDefinition[], prefix: string, labelOf: (t: string) => string, lines: DiffLine[]): void {
  const count = Math.max(before.length, after.length);
  for (let i = 0; i < count; i++) {
    const where = `${prefix}${i + 1}. adım`;
    const a = before[i];
    const b = after[i];
    if (!a && b) {
      lines.push({ kind: 'added', text: `${where}: "${labelOf(b.type)}" eklendi.` });
    } else if (a && !b) {
      lines.push({ kind: 'removed', text: `${where}: "${labelOf(a.type)}" kaldırıldı.` });
    } else if (a && b) {
      if (a.type !== b.type) {
        lines.push({ kind: 'changed', text: `${where}: "${labelOf(a.type)}" yerine "${labelOf(b.type)}" geldi.` });
      } else {
        const keys = changedKeys(a.parameters, b.parameters);
        if (keys.length > 0) {
          lines.push({ kind: 'changed', text: `${where} (${labelOf(b.type)}): ${keys.join(', ')} değişti.` });
        }
        if (!same(normalizeGroup(a.conditions ?? null), normalizeGroup(b.conditions ?? null))) {
          lines.push({ kind: 'changed', text: `${where} (${labelOf(b.type)}): dal koşulu değişti.` });
        }
      }
      diffActions(a.then ?? [], b.then ?? [], `${where} › Evet › `, labelOf, lines);
      diffActions(a.else ?? [], b.else ?? [], `${where} › Hayır › `, labelOf, lines);
    }
  }
}

function changedKeys(a: Record<string, string | null>, b: Record<string, string | null>): string[] {
  const keys = new Set([...Object.keys(a ?? {}), ...Object.keys(b ?? {})]);
  return [...keys].filter((k) => (a?.[k] ?? '') !== (b?.[k] ?? '')).sort();
}

/** An empty group and no group mean the same. */
function normalizeGroup(group: ConditionGroup | null): ConditionGroup | null {
  return group && group.rules.length > 0 ? group : null;
}

function same(a: unknown, b: unknown): boolean {
  return JSON.stringify(a ?? null) === JSON.stringify(b ?? null);
}
