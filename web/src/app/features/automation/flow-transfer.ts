import { WorkflowDefinition, WorkflowDetail, WorkflowInput } from '../../core/api/automation-api';

/** Marks files written by "Dışa aktar"; lets the importer refuse unrelated JSON files early. */
export const FLOW_FILE_FORMAT = 'agencyhub-flow';
export const FLOW_FILE_VERSION = 1;
/** Import files bigger than this are refused before parsing. */
export const MAX_FLOW_FILE_BYTES = 256 * 1024;

export interface FlowFile {
  format: typeof FLOW_FILE_FORMAT;
  version: number;
  name: string;
  description: string | null;
  definition: WorkflowDefinition;
}

/** The draft of a workflow as a portable file (no ids, run history or webhook secrets). */
export function toFlowFile(flow: Pick<WorkflowDetail, 'name' | 'description' | 'draft'>): FlowFile {
  return { format: FLOW_FILE_FORMAT, version: FLOW_FILE_VERSION, name: flow.name, description: flow.description, definition: flow.draft };
}

/** Safe download name, e.g. "Yeni müşteri karşılama" -> "yeni-musteri-karsilama.flow.json". */
export function flowFileName(name: string): string {
  const slug = name
    .toLocaleLowerCase('tr')
    .replace(/ç/g, 'c')
    .replace(/ğ/g, 'g')
    .replace(/ı/g, 'i')
    .replace(/ö/g, 'o')
    .replace(/ş/g, 's')
    .replace(/ü/g, 'u')
    .replace(/[^a-z0-9]+/g, '-')
    .replace(/^-+|-+$/g, '')
    .slice(0, 60);
  return `${slug || 'akis'}.flow.json`;
}

export type FlowImportResult = { ok: true; input: WorkflowInput } | { ok: false; error: string };

/**
 * Reads an exported flow file. Only the shape is checked here; the server validates the definition
 * itself (unknown actions, forms or fields of another agency are refused there). The imported flow is
 * always created as an unpublished draft.
 */
export function parseFlowFile(text: string): FlowImportResult {
  if (text.length > MAX_FLOW_FILE_BYTES) {
    return { ok: false, error: 'Dosya çok büyük.' };
  }
  let raw: unknown;
  try {
    raw = JSON.parse(text);
  } catch {
    return { ok: false, error: 'Dosya geçerli bir JSON değil.' };
  }
  if (!isRecord(raw) || raw['format'] !== FLOW_FILE_FORMAT) {
    return { ok: false, error: 'Bu dosya bir Akış Stüdyosu dışa aktarımı değil.' };
  }
  if (raw['version'] !== FLOW_FILE_VERSION) {
    return { ok: false, error: 'Dosya sürümü desteklenmiyor.' };
  }
  const name = typeof raw['name'] === 'string' ? raw['name'].trim() : '';
  if (!name) {
    return { ok: false, error: 'Akış adı eksik.' };
  }
  const definition = raw['definition'];
  if (!isRecord(definition) || !isRecord(definition['trigger']) || !Array.isArray(definition['actions'])) {
    return { ok: false, error: 'Akış tanımı eksik veya bozuk.' };
  }
  const description = typeof raw['description'] === 'string' && raw['description'].trim() ? raw['description'].trim() : null;
  return { ok: true, input: { name: `${name} (içe aktarıldı)`.slice(0, 100), description, definition: definition as unknown as WorkflowDefinition } };
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}
