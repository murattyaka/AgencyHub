import { ActionDefinition, AutomationCatalog, WorkflowTemplate, filterTemplates, templatePreview } from '../../core/api/automation-api';
import { stepSummary } from './flow-canvas';
import { MAIN, MAX_OFFSET, countSteps, dropBlocker, errorPath, hasOffsets, insertStep, listAt, moveStep, offsetStep, parseKey, pathKey, removeStep, replaceStep, resetOffsets } from './flow-ops';

const step = (title: string): ActionDefinition => ({ type: 'task.create', parameters: { title } });
const branch = (then: ActionDefinition[], otherwise: ActionDefinition[] = []): ActionDefinition => ({
  type: 'flow.branch',
  parameters: {},
  conditions: { match: 'All', rules: [] },
  then,
  else: otherwise,
});
const titles = (list: ActionDefinition[] | null) => (list ?? []).map((a) => a.parameters['title'] ?? a.type);

describe('flow canvas operations', () => {
  it('encodes lists as keys and error paths', () => {
    expect(parseKey(MAIN)).toEqual({ branch: null, side: null });
    expect(parseKey(pathKey(2, 'else'))).toEqual({ branch: 2, side: 'else' });
    expect(parseKey('x')).toBeNull();
    expect(errorPath(MAIN)).toBe('actions');
    expect(errorPath('b1:then')).toBe('actions[1].then');
  });

  it('reorders steps within a list', () => {
    const actions = [step('A'), step('B'), step('C')];
    expect(titles(moveStep(actions, MAIN, 0, MAIN, 2))).toEqual(['B', 'C', 'A']);
    expect(titles(actions)).toEqual(['A', 'B', 'C']); // immutable
  });

  it('moves a main step above a branch into that branch path', () => {
    const actions = [step('A'), branch([step('Y1')]), step('C')];
    const next = moveStep(actions, MAIN, 0, 'b1:then', 1)!;

    expect(next.length).toBe(2);
    expect(next[0].type).toBe('flow.branch');
    expect(titles(next[0].then!)).toEqual(['Y1', 'A']);
  });

  it('moves steps out of a path and between the two paths of one branch', () => {
    const actions = [branch([step('Y1'), step('Y2')], [step('N1')])];

    expect(titles(moveStep(actions, 'b0:then', 0, MAIN, 1))).toEqual(['flow.branch', 'Y1']);
    const swapped = moveStep(actions, 'b0:then', 1, 'b0:else', 0)!;
    expect(titles(swapped[0].then!)).toEqual(['Y1']);
    expect(titles(swapped[0].else!)).toEqual(['Y2', 'N1']);
  });

  it('refuses branches inside branches and full lists', () => {
    const actions = [branch([]), branch([])];
    expect(moveStep(actions, MAIN, 1, 'b0:then', 0)).toBeNull();
    expect(dropBlocker(actions, branch([]), 'b0:else', false)).toContain('dal');

    const full = Array.from({ length: 10 }, (_, i) => step(`S${i}`));
    expect(insertStep(full, MAIN, 0, step('X'))).toBeNull();
    expect(moveStep(full, MAIN, 0, MAIN, 9)).not.toBeNull(); // reordering a full list is fine
  });

  it('inserts, replaces and removes steps and keeps the 30-step total', () => {
    const actions = [branch([step('Y1')])];
    const inserted = insertStep(actions, 'b0:else', 0, step('N1'))!;
    expect(titles(listAt(inserted, 'b0:else'))).toEqual(['N1']);
    expect(titles(listAt(replaceStep(inserted, 'b0:then', 0, step('Y!')), 'b0:then'))).toEqual(['Y!']);
    expect(titles(listAt(removeStep(inserted, 'b0:then', 0), 'b0:then'))).toEqual([]);
    expect(countSteps(inserted)).toBe(3);

    const big = Array.from({ length: 9 }, () => branch([step('a'), step('b')])); // 27 steps
    expect(insertStep(big, MAIN, 9, branch([step('c'), step('d')]))).not.toBeNull(); // 27 + 3 = 30: allowed
    expect(insertStep(big, MAIN, 9, branch([step('c'), step('d'), step('e')]))).toBeNull(); // 31
  });

  it('moves nodes freely (visual only) and stores nothing for a node back at its place', () => {
    const actions = [step('A'), branch([step('Y1')])];
    const moved = offsetStep(actions, MAIN, 0, 40.4, -25)!;
    expect(moved[0].offsetX).toBe(40);
    expect(moved[0].offsetY).toBe(-25);
    expect(moved.map((a) => a.type)).toEqual(['task.create', 'flow.branch']); // order is unchanged
    expect(hasOffsets(moved)).toBe(true);

    const inPath = offsetStep(moved, 'b1:then', 0, 5, 6);
    expect(listAt(inPath, 'b1:then')![0].offsetX).toBe(5);
    expect(offsetStep(inPath, 'b1:then', 0, 99999, -99999)[1].then![0]).toMatchObject({ offsetX: MAX_OFFSET, offsetY: -MAX_OFFSET });

    const back = offsetStep(moved, MAIN, 0, 0, 0);
    expect('offsetX' in back[0]).toBe(false);
    expect(hasOffsets(back)).toBe(false);
    expect(hasOffsets(resetOffsets(inPath))).toBe(false);
    expect(offsetStep(actions, MAIN, 7, 1, 1)).toBe(actions); // unknown index: untouched
  });

  it('keeps the node position when a step moves between lists', () => {
    const placed = offsetStep([step('A'), branch([step('Y1')])], MAIN, 0, 10, 20);
    const next = moveStep(placed, MAIN, 0, 'b1:else', 0)!;
    expect(listAt(next, 'b0:else')![0]).toMatchObject({ offsetX: 10, offsetY: 20 });
  });
});

describe('template gallery and canvas summaries', () => {
  const catalog: AutomationCatalog = {
    events: [{ type: 'website.down', label: 'Site erişilemiyor', description: '', fields: [] }],
    commonFields: [],
    operators: [],
    actions: [
      { type: 'task.create', label: 'Görev oluştur', description: '', parameters: [], requiresField: null, control: false },
      { type: 'flow.wait', label: 'Bekle', description: '', parameters: [], requiresField: null, control: true },
      { type: 'flow.branch', label: 'Koşullu dal', description: '', parameters: [], requiresField: null, control: true },
    ],
    templates: [],
  };
  const template = (key: string, category: string, name: string): WorkflowTemplate => ({
    key,
    name,
    category,
    description: 'Açıklama',
    definition: {
      trigger: { kind: 'Event', eventType: 'website.down', schedule: null },
      conditions: { match: 'All', rules: [{ field: 'x', operator: 'IsEmpty', value: null }] },
      actions: [{ type: 'flow.wait', parameters: {} }, branch([step('a')], [])],
    },
  });

  it('previews a template as trigger → steps', () => {
    expect(templatePreview(template('t', 'Site izleme', 'Site'), catalog)).toEqual({
      trigger: 'Olay: Site erişilemiyor · 1 koşul',
      steps: ['Bekle', 'Koşullu dal (Evet: Görev oluştur)'],
    });
  });

  it('filters the gallery by category and Turkish search', () => {
    const all = [template('a', 'Site izleme', 'Site çökünce'), template('b', 'Finans', 'Ödenmeyen fatura')];
    expect(filterTemplates(all, 'Finans', '').map((t) => t.key)).toEqual(['b']);
    expect(filterTemplates(all, '', 'ÇÖKÜNCE').map((t) => t.key)).toEqual(['a']);
    expect(filterTemplates(all, 'Finans', 'site')).toEqual([]);
  });

  it('summarizes steps on canvas nodes', () => {
    expect(stepSummary({ type: 'flow.wait', parameters: { amount: '3', unit: 'Days' } }, catalog)).toBe('3 gün');
    expect(stepSummary({ type: 'flow.approval', parameters: { approver: 'Member' } }, catalog)).toBe('Seçili üye onaylar');
    expect(stepSummary(branch([]), catalog)).toBe('Koşul eklenmedi');
    expect(stepSummary(step('x'.repeat(80)), catalog)).toHaveLength(58);
    expect(stepSummary({ type: 'task.create', parameters: {} }, catalog)).toBe('Görev oluştur');
  });
});