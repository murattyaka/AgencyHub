import { ActionDefinition, BRANCH_ACTION } from '../../core/api/automation-api';

/** Steps per list (main list and each branch path), as on the server. */
export const MAX_STEPS_PER_LIST = 10;
/** All steps of a workflow, branch paths included. */
export const MAX_TOTAL_STEPS = 30;

/**
 * A list of steps on the canvas: the main list, or one path of the branch at a main-list index.
 * Encoded as "main" or "b<index>:then|else" (used as CDK drop list ids).
 */
export type ListKey = string;

export const MAIN: ListKey = 'main';

export function pathKey(branchIndex: number, side: 'then' | 'else'): ListKey {
  return `b${branchIndex}:${side}`;
}

interface ParsedKey {
  branch: number | null;
  side: 'then' | 'else' | null;
}

export function parseKey(key: ListKey): ParsedKey | null {
  if (key === MAIN) {
    return { branch: null, side: null };
  }
  const match = /^b(\d+):(then|else)$/.exec(key);
  return match ? { branch: Number(match[1]), side: match[2] as 'then' | 'else' } : null;
}

export function listAt(actions: ActionDefinition[], key: ListKey): ActionDefinition[] | null {
  const parsed = parseKey(key);
  if (!parsed) {
    return null;
  }
  if (parsed.branch === null) {
    return actions;
  }
  const branch = actions[parsed.branch];
  return branch?.type === BRANCH_ACTION ? (branch[parsed.side!] ?? []) : null;
}

/** Server error path of a list ("actions", "actions[2].then"). */
export function errorPath(key: ListKey): string {
  const parsed = parseKey(key);
  return !parsed || parsed.branch === null ? 'actions' : `actions[${parsed.branch}].${parsed.side}`;
}

export function countSteps(actions: ActionDefinition[]): number {
  return actions.reduce((n, a) => n + 1 + countSteps(a.then ?? []) + countSteps(a.else ?? []), 0);
}

/** Why a step cannot go into a list (null = it can). Branches never go into a branch path. */
export function dropBlocker(actions: ActionDefinition[], step: ActionDefinition, target: ListKey, sameList: boolean): string | null {
  const parsed = parseKey(target);
  const list = listAt(actions, target);
  if (!parsed || !list) {
    return 'Bu alana adım bırakılamaz.';
  }
  if (parsed.branch !== null && step.type === BRANCH_ACTION) {
    return 'Bir dalın içine yeni bir koşullu dal eklenemez.';
  }
  if (!sameList && list.length >= MAX_STEPS_PER_LIST) {
    return `Bu bölüme en fazla ${MAX_STEPS_PER_LIST} adım eklenebilir.`;
  }
  return null;
}

/** Returns new actions with the list at <key> replaced (immutable). */
export function withList(actions: ActionDefinition[], key: ListKey, list: ActionDefinition[]): ActionDefinition[] {
  const parsed = parseKey(key);
  if (!parsed) {
    return actions;
  }
  if (parsed.branch === null) {
    return list;
  }
  return actions.map((a, i) => (i === parsed.branch ? { ...a, [parsed.side!]: list } : a));
}

/**
 * Moves a step between (or within) lists. Lists are found by identity before the step is removed, so moving a
 * main-list step above a branch still drops it into that branch's path. Returns null when the move is not allowed.
 */
export function moveStep(actions: ActionDefinition[], from: ListKey, fromIndex: number, to: ListKey, toIndex: number): ActionDefinition[] | null {
  const source = listAt(actions, from);
  const step = source?.[fromIndex];
  if (!source || !step || dropBlocker(actions, step, to, from === to)) {
    return null;
  }

  if (from === to) {
    const list = [...source];
    list.splice(fromIndex, 1);
    list.splice(clamp(toIndex, list.length), 0, step);
    return withList(actions, from, list);
  }

  const target = parseKey(to)!;
  const targetBranch = target.branch === null ? null : actions[target.branch];

  // 1) remove from the source list
  let next = withList(actions, from, source.filter((_, i) => i !== fromIndex));
  // 2) find the target list again (its branch may have moved up by one)
  let key = to;
  if (targetBranch) {
    const position = next.findIndex((a, i) => a === targetBranch || (from !== MAIN && i === target.branch));
    if (position < 0) {
      return null;
    }
    key = pathKey(position, target.side!);
  }
  const list = [...(listAt(next, key) ?? [])];
  list.splice(clamp(toIndex, list.length), 0, step);
  next = withList(next, key, list);
  return next;
}

/** Inserts a new step into a list (palette drop or "+" button). */
export function insertStep(actions: ActionDefinition[], to: ListKey, index: number, step: ActionDefinition): ActionDefinition[] | null {
  if (dropBlocker(actions, step, to, false) || countSteps(actions) + countSteps([step]) > MAX_TOTAL_STEPS) {
    return null;
  }
  const list = [...(listAt(actions, to) ?? [])];
  list.splice(clamp(index, list.length), 0, step);
  return withList(actions, to, list);
}

export function removeStep(actions: ActionDefinition[], from: ListKey, index: number): ActionDefinition[] {
  const list = listAt(actions, from);
  return list ? withList(actions, from, list.filter((_, i) => i !== index)) : actions;
}

export function replaceStep(actions: ActionDefinition[], at: ListKey, index: number, step: ActionDefinition): ActionDefinition[] {
  const list = listAt(actions, at);
  return list ? withList(actions, at, list.map((a, i) => (i === index ? step : a))) : actions;
}

/** Largest distance a node may be moved from its automatic place, as on the server. */
export const MAX_OFFSET = 2000;

/** Moves one node (visual only); a node back at (0, 0) stores nothing. */
export function offsetStep(actions: ActionDefinition[], at: ListKey, index: number, x: number, y: number): ActionDefinition[] {
  const list = listAt(actions, at);
  const step = list?.[index];
  if (!step) {
    return actions;
  }
  const dx = Math.max(-MAX_OFFSET, Math.min(MAX_OFFSET, Math.round(x)));
  const dy = Math.max(-MAX_OFFSET, Math.min(MAX_OFFSET, Math.round(y)));
  const { offsetX: _x, offsetY: _y, ...rest } = step;
  return replaceStep(actions, at, index, dx === 0 && dy === 0 ? rest : { ...rest, offsetX: dx, offsetY: dy });
}

/** Removes every manual node position (back to the automatic layout). */
export function resetOffsets(actions: ActionDefinition[]): ActionDefinition[] {
  return actions.map((a) => {
    const { offsetX: _x, offsetY: _y, ...rest } = a;
    return { ...rest, ...(a.then ? { then: resetOffsets(a.then) } : {}), ...(a.else ? { else: resetOffsets(a.else) } : {}) };
  });
}

export function hasOffsets(actions: ActionDefinition[]): boolean {
  return actions.some((a) => !!a.offsetX || !!a.offsetY || hasOffsets(a.then ?? []) || hasOffsets(a.else ?? []));
}

function clamp(index: number, length: number): number {
  return Math.max(0, Math.min(index, length));
}
