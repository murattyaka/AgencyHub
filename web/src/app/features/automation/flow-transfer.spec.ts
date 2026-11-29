import { describe, expect, it } from 'vitest';
import { WorkflowDefinition } from '../../core/api/automation-api';
import { MAX_FLOW_FILE_BYTES, flowFileName, parseFlowFile, toFlowFile } from './flow-transfer';

const definition = { trigger: { kind: 'Event', eventType: 'SiteDown' }, actions: [] } as unknown as WorkflowDefinition;

describe('flow-transfer', () => {
  it('round-trips an exported draft', () => {
    const file = toFlowFile({ name: 'Karşılama', description: 'Not', draft: definition });
    const result = parseFlowFile(JSON.stringify(file));
    expect(result.ok).toBe(true);
    if (result.ok) {
      expect(result.input.name).toBe('Karşılama (içe aktarıldı)');
      expect(result.input.description).toBe('Not');
      expect(result.input.definition).toEqual(definition);
    }
  });

  it('refuses files that are not flow exports', () => {
    expect(parseFlowFile('not json').ok).toBe(false);
    expect(parseFlowFile('[]').ok).toBe(false);
    expect(parseFlowFile(JSON.stringify({ format: 'other', version: 1 })).ok).toBe(false);
    expect(parseFlowFile(JSON.stringify({ format: 'agencyhub-flow', version: 99, name: 'x', definition })).ok).toBe(false);
  });

  it('refuses a missing name or a broken definition', () => {
    expect(parseFlowFile(JSON.stringify({ format: 'agencyhub-flow', version: 1, name: ' ', definition })).ok).toBe(false);
    expect(parseFlowFile(JSON.stringify({ format: 'agencyhub-flow', version: 1, name: 'x', definition: { trigger: {} } })).ok).toBe(false);
  });

  it('refuses oversized files and keeps names within 100 characters', () => {
    expect(parseFlowFile(' '.repeat(MAX_FLOW_FILE_BYTES + 1)).ok).toBe(false);
    const long = parseFlowFile(JSON.stringify({ format: 'agencyhub-flow', version: 1, name: 'a'.repeat(120), definition }));
    expect(long.ok && long.input.name.length).toBe(100);
  });

  it('builds a safe file name from Turkish text', () => {
    expect(flowFileName('Yeni Müşteri Karşılama!')).toBe('yeni-musteri-karsilama.flow.json');
    expect(flowFileName('???')).toBe('akis.flow.json');
  });
});
