import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { PagedResult } from './api-models';
import { formatInZone } from '../region';

export type TriggerKind = 'Event' | 'Schedule' | 'Manual' | 'Webhook';
export type ScheduleFrequency = 'Daily' | 'Weekly' | 'Monthly';
export type DayOfWeek = 'Sunday' | 'Monday' | 'Tuesday' | 'Wednesday' | 'Thursday' | 'Friday' | 'Saturday';
export type ConditionMatch = 'All' | 'Any';
export type ConditionOperator = 'Equals' | 'NotEquals' | 'Contains' | 'NotContains' | 'GreaterThan' | 'LessThan' | 'IsEmpty' | 'IsNotEmpty';
export type FieldType = 'Text' | 'Number' | 'Choice';
export type ParameterType = 'Text' | 'LongText' | 'Choice' | 'Member' | 'Number';
export type RunStatus = 'Running' | 'Succeeded' | 'Failed' | 'ConditionsNotMet' | 'RateLimited' | 'Waiting' | 'AwaitingApproval' | 'Stopped';
export type StepStatus = 'Succeeded' | 'Failed' | 'Skipped' | 'Waiting';
export type ApprovalStatus = 'Pending' | 'Approved' | 'Rejected' | 'Expired';

export interface ScheduleDefinition {
  frequency: ScheduleFrequency;
  hour: number;
  minute: number;
  dayOfWeek: DayOfWeek | null;
  dayOfMonth: number | null;
}

export interface TriggerDefinition {
  kind: TriggerKind;
  eventType: string | null;
  schedule: ScheduleDefinition | null;
  /** Webhook trigger: the fields the external system sends. */
  webhookFields?: WebhookFieldDefinition[] | null;
  /** "Form gönderildi" event: which form starts the workflow. */
  formId?: string | null;
}

export const FORM_EVENT = 'form.submitted';

export interface FormTrigger {
  id: string;
  name: string;
  fields: TriggerField[];
}

export interface WebhookFieldDefinition {
  key: string;
  label: string;
  type: 'Text' | 'Number';
}

export interface ConditionRule {
  field: string;
  operator: ConditionOperator;
  value: string | null;
}

export interface ConditionGroup {
  match: ConditionMatch;
  rules: ConditionRule[];
}

export interface ActionDefinition {
  type: string;
  parameters: Record<string, string | null>;
  /** Branch (flow.branch) only. */
  conditions?: ConditionGroup | null;
  then?: ActionDefinition[] | null;
  else?: ActionDefinition[] | null;
  /** Canvas only: how far the node was moved from its automatic place (px). Never affects how the flow runs. */
  offsetX?: number | null;
  offsetY?: number | null;
}

export interface WorkflowDefinition {
  trigger: TriggerDefinition;
  conditions: ConditionGroup | null;
  actions: ActionDefinition[];
}

export interface FieldOption {
  value: string;
  label: string;
}

export interface TriggerField {
  key: string;
  label: string;
  type: FieldType;
  options: FieldOption[] | null;
  hidden: boolean;
  sample: string | null;
}

export interface EventTriggerInfo {
  type: string;
  label: string;
  description: string;
  fields: TriggerField[];
}

export interface OperatorInfo {
  operator: ConditionOperator;
  label: string;
  needsValue: boolean;
  fieldTypes: FieldType[];
}

export interface ActionParameter {
  key: string;
  label: string;
  type: ParameterType;
  required: boolean;
  maxLength: number;
  template: boolean;
  options: FieldOption[] | null;
  default: string | null;
  min: number | null;
  max: number | null;
  requiredWhen: string | null;
}

export interface ActionInfo {
  type: string;
  label: string;
  description: string;
  parameters: ActionParameter[];
  requiresField: string | null;
  /** Flow control (wait, approval, branch). */
  control: boolean;
}

export interface WorkflowTemplate {
  key: string;
  name: string;
  description: string;
  definition: WorkflowDefinition;
  /** Gallery group, e.g. "Site izleme". */
  category: string;
}

/** Short flow of a template for the gallery: "Site erişilemiyor → Teams… → Görev oluştur". */
export function templatePreview(template: WorkflowTemplate, catalog: AutomationCatalog): { trigger: string; steps: string[] } {
  const label = (type: string) => catalog.actions.find((a) => a.type === type)?.label ?? type;
  const steps = template.definition.actions.map((a) =>
    a.type === BRANCH_ACTION
      ? `${label(a.type)} (Evet: ${(a.then ?? []).map((s) => label(s.type)).join(', ') || '—'}${(a.else ?? []).length ? `; Hayır: ${(a.else ?? []).map((s) => label(s.type)).join(', ')}` : ''})`
      : label(a.type),
  );
  const conditions = template.definition.conditions?.rules.length ?? 0;
  const trigger = describeTrigger(template.definition.trigger, catalog) + (conditions ? ` · ${conditions} koşul` : '');
  return { trigger, steps };
}

/** Gallery filter: category ("" = all) and Turkish case-insensitive search in name and description. */
export function filterTemplates(templates: WorkflowTemplate[], category: string, search: string): WorkflowTemplate[] {
  const q = search.trim().toLocaleLowerCase('tr-TR');
  return templates.filter(
    (t) => (!category || t.category === category) && (!q || `${t.name} ${t.description}`.toLocaleLowerCase('tr-TR').includes(q)),
  );
}

export interface AutomationCatalog {
  events: EventTriggerInfo[];
  commonFields: TriggerField[];
  operators: OperatorInfo[];
  actions: ActionInfo[];
  templates: WorkflowTemplate[];
  /** The agency's custom fields per event type (e.g. "Müşteri › Sektör" on quote.accepted). */
  eventFields?: Record<string, TriggerField[]>;
  /** The agency's forms for the "Form gönderildi" trigger. */
  forms?: FormTrigger[];
}

export interface WorkflowListItem {
  id: string;
  name: string;
  description: string | null;
  isEnabled: boolean;
  publishedVersion: number;
  hasUnpublishedChanges: boolean;
  triggerKind: TriggerKind;
  triggerSummary: string;
  actionCount: number;
  nextRunAtUtc: string | null;
  lastRunAtUtc: string | null;
  lastRunStatus: RunStatus | null;
  runsLast7Days: number;
  failuresLast7Days: number;
  updatedAtUtc: string | null;
}

export interface VersionInfo {
  version: number;
  publishedAtUtc: string;
  publishedByName: string | null;
}

export interface WorkflowDetail {
  id: string;
  name: string;
  description: string | null;
  isEnabled: boolean;
  publishedVersion: number;
  hasUnpublishedChanges: boolean;
  draft: WorkflowDefinition;
  published: WorkflowDefinition | null;
  triggerSummary: string;
  versions: VersionInfo[];
  nextRunAtUtc: string | null;
  lastRunAtUtc: string | null;
  lastRunStatus: RunStatus | null;
  createdAtUtc: string;
  updatedAtUtc: string | null;
}

export interface WorkflowInput {
  name: string;
  description: string | null;
  definition: WorkflowDefinition;
}

export interface PreviewValue {
  label: string;
  value: string;
}

export interface DefinitionError {
  path: string;
  message: string;
}

export interface ConditionResult {
  field: string;
  fieldLabel: string;
  operator: ConditionOperator;
  expected: string | null;
  actual: string | null;
  passed: boolean;
}

export interface ActionPreview {
  index: number;
  type: string;
  label: string;
  values: PreviewValue[];
  warning: string | null;
  path: string | null;
  depth: number;
}

export interface TestResult {
  valid: boolean;
  errors: DefinitionError[];
  conditionsMatched: boolean;
  conditions: ConditionResult[];
  actions: ActionPreview[];
  data: Record<string, string | null>;
}

export interface StepResult {
  index: number;
  type: string;
  label: string;
  status: StepStatus;
  message: string | null;
  path: string | null;
  depth: number;
}

export interface WorkflowRun {
  id: string;
  version: number;
  trigger: string;
  status: RunStatus;
  startedAtUtc: string;
  finishedAtUtc: string | null;
  message: string | null;
  steps: StepResult[];
  data: PreviewValue[];
  resumeAtUtc: string | null;
}

export interface WebhookInfo {
  path: string;
  tokenHeader: string;
  triggerToken: string | null;
  signingSecret: string | null;
}

export interface ApprovalItem {
  id: string;
  workflowId: string;
  workflowName: string;
  title: string;
  message: string | null;
  status: ApprovalStatus;
  approverName: string;
  canDecide: boolean;
  requestedAtUtc: string;
  expiresAtUtc: string;
  decidedByName: string | null;
  decidedAtUtc: string | null;
  comment: string | null;
}

@Injectable({ providedIn: 'root' })
export class AutomationApi {
  private readonly http = inject(HttpClient);
  private readonly base = '/api/v1/automation';

  catalog(): Observable<AutomationCatalog> {
    return this.http.get<AutomationCatalog>(`${this.base}/catalog`);
  }

  list(): Observable<WorkflowListItem[]> {
    return this.http.get<WorkflowListItem[]>(`${this.base}/workflows`);
  }

  get(id: string): Observable<WorkflowDetail> {
    return this.http.get<WorkflowDetail>(`${this.base}/workflows/${id}`);
  }

  create(input: WorkflowInput): Observable<WorkflowDetail> {
    return this.http.post<WorkflowDetail>(`${this.base}/workflows`, input);
  }

  update(id: string, input: WorkflowInput): Observable<WorkflowDetail> {
    return this.http.put<WorkflowDetail>(`${this.base}/workflows/${id}`, input);
  }

  publish(id: string): Observable<WorkflowDetail> {
    return this.http.post<WorkflowDetail>(`${this.base}/workflows/${id}/publish`, {});
  }

  setEnabled(id: string, enabled: boolean): Observable<WorkflowDetail> {
    return this.http.post<WorkflowDetail>(`${this.base}/workflows/${id}/${enabled ? 'enable' : 'disable'}`, {});
  }

  test(id: string, data: Record<string, string>): Observable<TestResult> {
    return this.http.post<TestResult>(`${this.base}/workflows/${id}/test`, { data });
  }

  run(id: string, data: Record<string, string> = {}): Observable<{ eventId: string }> {
    return this.http.post<{ eventId: string }>(`${this.base}/workflows/${id}/run`, { data });
  }

  delete(id: string): Observable<void> {
    return this.http.delete<void>(`${this.base}/workflows/${id}`);
  }

  runs(id: string, page = 1, pageSize = 20): Observable<PagedResult<WorkflowRun>> {
    return this.http.get<PagedResult<WorkflowRun>>(`${this.base}/workflows/${id}/runs`, { params: { page, pageSize } });
  }

  webhook(id: string): Observable<WebhookInfo> {
    return this.http.get<WebhookInfo>(`${this.base}/workflows/${id}/webhook`);
  }

  rotateWebhook(id: string): Observable<WebhookInfo> {
    return this.http.post<WebhookInfo>(`${this.base}/workflows/${id}/webhook/rotate`, {});
  }
}

/** "Onaylarım": approval requests of paused workflow runs (every member). */
@Injectable({ providedIn: 'root' })
export class ApprovalsApi {
  private readonly http = inject(HttpClient);
  private readonly base = '/api/v1/approvals';

  list(status: 'pending' | 'all' = 'pending'): Observable<ApprovalItem[]> {
    return this.http.get<ApprovalItem[]>(this.base, { params: { status } });
  }

  pendingCount(): Observable<{ count: number }> {
    return this.http.get<{ count: number }>(`${this.base}/pending-count`);
  }

  decide(id: string, approve: boolean, comment: string | null): Observable<ApprovalItem> {
    return this.http.post<ApprovalItem>(`${this.base}/${id}/${approve ? 'approve' : 'reject'}`, { comment });
  }
}

// ---- Labels ---------------------------------------------------------------------------------------

export const runStatusLabels: Record<RunStatus, string> = {
  Running: 'Çalışıyor',
  Succeeded: 'Başarılı',
  Failed: 'Hata',
  ConditionsNotMet: 'Koşul sağlanmadı',
  RateLimited: 'Sınır aşıldı',
  Waiting: 'Bekliyor',
  AwaitingApproval: 'Onay bekliyor',
  Stopped: 'Durduruldu',
};

export const stepStatusLabels: Record<StepStatus, string> = {
  Succeeded: 'Yapıldı',
  Failed: 'Hata',
  Skipped: 'Atlandı',
  Waiting: 'Bekliyor',
};

export const approvalStatusLabels: Record<ApprovalStatus, string> = {
  Pending: 'Karar bekliyor',
  Approved: 'Onaylandı',
  Rejected: 'Reddedildi',
  Expired: 'Süresi doldu',
};

export const triggerKindLabels: Record<TriggerKind, string> = {
  Event: 'Bir olay olduğunda',
  Schedule: 'Belirli zamanlarda',
  Manual: 'Elle başlattığımda',
  Webhook: 'Başka bir sistem çağırdığında (webhook)',
};

export const frequencyLabels: Record<ScheduleFrequency, string> = {
  Daily: 'Her gün',
  Weekly: 'Her hafta',
  Monthly: 'Her ay',
};

export const dayLabels: Record<DayOfWeek, string> = {
  Monday: 'Pazartesi',
  Tuesday: 'Salı',
  Wednesday: 'Çarşamba',
  Thursday: 'Perşembe',
  Friday: 'Cuma',
  Saturday: 'Cumartesi',
  Sunday: 'Pazar',
};

// ---- Pure helpers ---------------------------------------------------------------------------------

/** "24.11.2026 09:00" in the browser's time zone. */
export function formatDateTime(value: string | null | undefined): string {
  return formatInZone(value);
}

/** A new workflow: event trigger still to be chosen, no conditions, no actions yet. */
export function emptyDefinition(): WorkflowDefinition {
  return { trigger: { kind: 'Event', eventType: null, schedule: null }, conditions: null, actions: [] };
}

export function defaultSchedule(): ScheduleDefinition {
  return { frequency: 'Weekly', hour: 9, minute: 0, dayOfWeek: 'Monday', dayOfMonth: null };
}

export const BRANCH_ACTION = 'flow.branch';

/** Fields of the chosen trigger plus the common ones; hidden technical ids are left out. */
export function visibleFields(trigger: TriggerDefinition, catalog: AutomationCatalog): TriggerField[] {
  const event = trigger.kind === 'Event' ? catalog.events.find((e) => e.type === trigger.eventType) : undefined;
  const reserved = new Set(catalog.commonFields.map((f) => f.key));
  const custom: TriggerField[] =
    trigger.kind === 'Webhook'
      ? (trigger.webhookFields ?? [])
          .filter((f) => f.key && !reserved.has(f.key))
          .map((f) => ({ key: f.key, label: f.label || f.key, type: f.type, options: null, hidden: false, sample: f.type === 'Number' ? '100' : 'örnek' }))
      : [];
  const extra: TriggerField[] =
    trigger.kind !== 'Event' || !trigger.eventType
      ? []
      : trigger.eventType === FORM_EVENT
        ? (catalog.forms?.find((f) => f.id === trigger.formId)?.fields ?? [])
        : (catalog.eventFields?.[trigger.eventType] ?? []);
  return [...(event?.fields ?? []), ...extra, ...custom, ...catalog.commonFields].filter((f) => !f.hidden);
}

/**
 * Steps usable with the trigger (e.g. CRM follow-up needs an event that carries a client). Inside a branch path
 * a new branch cannot be added.
 */
export function actionsFor(trigger: TriggerDefinition, catalog: AutomationCatalog, insideBranch = false): ActionInfo[] {
  const event = trigger.kind === 'Event' ? catalog.events.find((e) => e.type === trigger.eventType) : undefined;
  const keys = new Set((event?.fields ?? []).map((f) => f.key));
  return catalog.actions.filter((a) => (!a.requiresField || keys.has(a.requiresField)) && !(insideBranch && a.type === BRANCH_ACTION));
}

/** Every step, branch paths included (for counting and checks). */
export function flattenActions(actions: ActionDefinition[] | null | undefined): ActionDefinition[] {
  return (actions ?? []).flatMap((a) => [a, ...flattenActions(a.then), ...flattenActions(a.else)]);
}

/** A ready-to-paste example for the external system (curl). */
export function webhookExample(info: WebhookInfo, origin: string, fields: WebhookFieldDefinition[]): string {
  const body: Record<string, string | number> = {};
  for (const f of fields.filter((x) => x.key)) {
    body[f.key] = f.type === 'Number' ? 100 : 'örnek';
  }
  return [
    `curl -X POST "${origin}${info.path}" \\`,
    `  -H "Content-Type: application/json" \\`,
    `  -H "${info.tokenHeader}: ${info.triggerToken ?? '<anahtar>'}" \\`,
    `  -d '${JSON.stringify(body)}'`,
  ].join('\n');
}

export function operatorsFor(field: TriggerField | undefined, catalog: AutomationCatalog): OperatorInfo[] {
  return field ? catalog.operators.filter((o) => o.fieldTypes.includes(field.type)) : [];
}

/** Settings of a new action: catalog defaults, everything else empty. */
export function newAction(info: ActionInfo): ActionDefinition {
  const parameters: Record<string, string | null> = {};
  for (const p of info.parameters) {
    parameters[p.key] = p.default;
  }
  return info.type === BRANCH_ACTION
    ? { type: info.type, parameters, conditions: { match: 'All', rules: [] }, then: [], else: [] }
    : { type: info.type, parameters };
}

/** Whether a parameter is shown: e.g. "Üye" only when the recipients are "Seçili üye". */
export function isParameterVisible(parameter: ActionParameter, action: ActionDefinition): boolean {
  if (!parameter.requiredWhen) {
    return true;
  }
  const [key, expected] = parameter.requiredWhen.split('=');
  return action.parameters[key] === expected;
}

/** Inserts a {{field}} placeholder at the cursor (or at the end). */
export function insertPlaceholder(text: string | null, key: string, position: number | null = null): string {
  const value = text ?? '';
  const token = `{{${key}}}`;
  const at = position === null || position < 0 || position > value.length ? value.length : position;
  return value.slice(0, at) + token + value.slice(at);
}

/** Server validation errors for one editor path, e.g. "definition.actions[0].title". */
export function errorsAt(fieldErrors: Record<string, string[]>, path: string): string[] {
  return fieldErrors[`definition.${path}`] ?? [];
}

/** Human-readable trigger for the editor header (mirrors the server's summary). */
export function describeTrigger(trigger: TriggerDefinition, catalog: AutomationCatalog | null): string {
  if (trigger.kind === 'Manual') {
    return 'Elle çalıştırma';
  }
  if (trigger.kind === 'Webhook') {
    return 'Webhook çağrısı';
  }
  if (trigger.kind === 'Event') {
    const label = catalog?.events.find((e) => e.type === trigger.eventType)?.label;
    return label ? `Olay: ${label}` : 'Olay seçilmedi';
  }
  const s = trigger.schedule;
  if (!s) {
    return 'Zamanlama seçilmedi';
  }
  const time = `${String(s.hour).padStart(2, '0')}:${String(s.minute).padStart(2, '0')}`;
  switch (s.frequency) {
    case 'Daily':
      return `Her gün ${time}`;
    case 'Weekly':
      return s.dayOfWeek ? `Her ${dayLabels[s.dayOfWeek].toLocaleLowerCase('tr-TR')} ${time}` : 'Gün seçilmedi';
    case 'Monthly':
      return `Her ayın ${s.dayOfMonth ?? '?'}. günü ${time}`;
  }
}

/** Removes the settings of a changed trigger kind so the saved definition stays small and clear. */
export function changeTriggerKind(definition: WorkflowDefinition, kind: TriggerKind, catalog: AutomationCatalog): WorkflowDefinition {
  const trigger: TriggerDefinition =
    kind === 'Event'
      ? { kind, eventType: definition.trigger.eventType, schedule: null, formId: definition.trigger.formId ?? null }
      : kind === 'Schedule'
        ? { kind, eventType: null, schedule: definition.trigger.schedule ?? defaultSchedule() }
        : kind === 'Webhook'
          ? { kind, eventType: null, schedule: null, webhookFields: definition.trigger.webhookFields ?? [] }
          : { kind, eventType: null, schedule: null };
  return pruneForTrigger({ ...definition, trigger }, catalog);
}

/** Drops conditions on fields the trigger no longer has and steps it can no longer use (branch paths too). */
export function pruneForTrigger(definition: WorkflowDefinition, catalog: AutomationCatalog): WorkflowDefinition {
  const fields = new Set(visibleFields(definition.trigger, catalog).map((f) => f.key));
  const allowed = new Set(actionsFor(definition.trigger, catalog).map((a) => a.type));
  const pruneRules = (group: ConditionGroup | null | undefined): ConditionGroup | null => {
    const rules = (group?.rules ?? []).filter((r) => fields.has(r.field));
    return rules.length ? { match: group?.match ?? 'All', rules } : null;
  };
  const pruneActions = (actions: ActionDefinition[] | null | undefined): ActionDefinition[] =>
    (actions ?? [])
      .filter((a) => allowed.has(a.type))
      .map((a) =>
        a.type === BRANCH_ACTION
          ? { ...a, conditions: pruneRules(a.conditions) ?? { match: 'All', rules: [] }, then: pruneActions(a.then), else: pruneActions(a.else) }
          : a,
      );
  return { ...definition, conditions: pruneRules(definition.conditions), actions: pruneActions(definition.actions) };
}
