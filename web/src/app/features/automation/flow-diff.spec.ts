import { describe, expect, it } from 'vitest';
import { ActionDefinition, WorkflowDefinition } from '../../core/api/automation-api';
import { diffDefinitions } from './flow-diff';

const trigger = { kind: 'Event', eventType: 'SiteDown', schedule: null } as WorkflowDefinition['trigger'];
const action = (type: string, parameters: Record<string, string | null> = {}): ActionDefinition => ({ type, parameters });
const def = (actions: ActionDefinition[], conditions: WorkflowDefinition['conditions'] = null): WorkflowDefinition => ({ trigger, conditions, actions });

describe('diffDefinitions', () => {
  it('finds nothing when versions are equal (empty condition group equals none)', () => {
    expect(diffDefinitions(def([action('task.create', { title: 'a' })]), def([action('task.create', { title: 'a' })], { match: 'All', rules: [] }))).toEqual([]);
  });

  it('reports added, removed and changed steps with labels', () => {
    const lines = diffDefinitions(
      def([action('task.create', { title: 'a', note: 'x' }), action('email.send')]),
      def([action('task.create', { title: 'b', note: 'x' }), action('chat.post'), action('email.send')]),
      (t) => ({ 'task.create': 'Görev oluştur', 'email.send': 'E-posta', 'chat.post': 'Sohbet' })[t] ?? t,
    );
    expect(lines).toEqual([
      { kind: 'changed', text: '1. adım (Görev oluştur): title değişti.' },
      { kind: 'changed', text: '2. adım: "E-posta" yerine "Sohbet" geldi.' },
      { kind: 'added', text: '3. adım: "E-posta" eklendi.' },
    ]);
  });

  it('reports removed steps, trigger and condition changes', () => {
    const lines = diffDefinitions(
      def([action('a'), action('b')]),
      { trigger: { ...trigger, eventType: 'SiteUp' }, conditions: { match: 'All', rules: [{ field: 'f', operator: 'Equals', value: '1' }] }, actions: [action('a')] } as WorkflowDefinition,
    );
    expect(lines.map((l) => l.text)).toEqual(['Tetikleyici değişti.', 'Koşullar değişti.', '2. adım: "b" kaldırıldı.']);
  });

  it('descends into branch steps', () => {
    const branch = (then: ActionDefinition[]): ActionDefinition => ({ type: 'flow.branch', parameters: {}, then, else: [] });
    const lines = diffDefinitions(def([branch([action('a')])]), def([branch([action('a', { x: '1' })])]));
    expect(lines).toEqual([{ kind: 'changed', text: '1. adım › Evet › 1. adım (a): x değişti.' }]);
  });
});
