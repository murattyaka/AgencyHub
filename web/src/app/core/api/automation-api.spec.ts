import {
  AutomationCatalog,
  WorkflowDefinition,
  actionsFor,
  changeTriggerKind,
  describeTrigger,
  errorsAt,
  flattenActions,
  insertPlaceholder,
  isParameterVisible,
  newAction,
  operatorsFor,
  visibleFields,
  webhookExample,
} from './automation-api';

const catalog: AutomationCatalog = {
  events: [
    {
      type: 'lead.created',
      label: 'Yeni aday eklendi',
      description: '',
      fields: [
        { key: 'leadId', label: 'Aday kimliği', type: 'Text', options: null, hidden: true, sample: null },
        { key: 'leadName', label: 'Aday adı', type: 'Text', options: null, hidden: false, sample: 'Ayşe' },
        { key: 'estimatedValue', label: 'Tahmini değer', type: 'Number', options: null, hidden: false, sample: '1' },
      ],
    },
    {
      type: 'quote.accepted',
      label: 'Teklif kabul edildi',
      description: '',
      fields: [{ key: 'clientId', label: 'Müşteri kimliği', type: 'Text', options: null, hidden: true, sample: null }],
    },
  ],
  commonFields: [{ key: 'runDate', label: 'Çalışma tarihi', type: 'Text', options: null, hidden: false, sample: null }],
  operators: [
    { operator: 'Contains', label: 'içerir', needsValue: true, fieldTypes: ['Text'] },
    { operator: 'GreaterThan', label: 'büyüktür', needsValue: true, fieldTypes: ['Number'] },
    { operator: 'IsEmpty', label: 'boştur', needsValue: false, fieldTypes: ['Text', 'Number'] },
  ],
  actions: [
    {
      type: 'email.members',
      label: 'Ekibe e-posta',
      description: '',
      requiresField: null,
      control: false,
      parameters: [
        { key: 'recipients', label: 'Alıcılar', type: 'Choice', required: true, maxLength: 20, template: false, options: [], default: 'Admins', min: null, max: null, requiredWhen: null },
        { key: 'userId', label: 'Üye', type: 'Member', required: false, maxLength: 36, template: false, options: null, default: null, min: null, max: null, requiredWhen: 'recipients=Member' },
      ],
    },
    { type: 'crm.followup', label: 'CRM takip görevi', description: '', requiresField: 'clientId', control: false, parameters: [] },
    { type: 'flow.branch', label: 'Koşullu dal', description: '', requiresField: null, control: true, parameters: [] },
  ],
  templates: [],
};

describe('automation helpers', () => {
  it('lists only visible fields of the trigger plus common fields', () => {
    const fields = visibleFields({ kind: 'Event', eventType: 'lead.created', schedule: null }, catalog);
    expect(fields.map((f) => f.key)).toEqual(['leadName', 'estimatedValue', 'runDate']);
    expect(visibleFields({ kind: 'Manual', eventType: null, schedule: null }, catalog).map((f) => f.key)).toEqual(['runDate']);
  });

  it('offers the CRM action only for triggers that carry a client', () => {
    expect(actionsFor({ kind: 'Event', eventType: 'lead.created', schedule: null }, catalog).map((a) => a.type)).toEqual(['email.members', 'flow.branch']);
    expect(actionsFor({ kind: 'Event', eventType: 'quote.accepted', schedule: null }, catalog).map((a) => a.type)).toEqual(['email.members', 'crm.followup', 'flow.branch']);
    // No branch inside a branch path.
    expect(actionsFor({ kind: 'Event', eventType: 'lead.created', schedule: null }, catalog, true).map((a) => a.type)).toEqual(['email.members']);
  });

  it('matches operators to the field type', () => {
    const number = catalog.events[0].fields[2];
    expect(operatorsFor(number, catalog).map((o) => o.operator)).toEqual(['GreaterThan', 'IsEmpty']);
    expect(operatorsFor(undefined, catalog)).toEqual([]);
  });

  it('creates actions with defaults and shows the member field only for a single member', () => {
    const action = newAction(catalog.actions[0]);
    expect(action.parameters).toEqual({ recipients: 'Admins', userId: null });
    const member = catalog.actions[0].parameters[1];
    expect(isParameterVisible(member, action)).toBe(false);
    expect(isParameterVisible(member, { ...action, parameters: { ...action.parameters, recipients: 'Member' } })).toBe(true);
  });

  it('inserts placeholders at the cursor or at the end', () => {
    expect(insertPlaceholder('Merhaba !', 'leadName', 8)).toBe('Merhaba {{leadName}}!');
    expect(insertPlaceholder(null, 'runDate')).toBe('{{runDate}}');
    expect(insertPlaceholder('abc', 'x', 99)).toBe('abc{{x}}');
  });

  it('describes triggers in Turkish', () => {
    expect(describeTrigger({ kind: 'Schedule', eventType: null, schedule: { frequency: 'Weekly', hour: 9, minute: 5, dayOfWeek: 'Monday', dayOfMonth: null } }, catalog)).toBe(
      'Her pazartesi 09:05',
    );
    expect(describeTrigger({ kind: 'Event', eventType: 'lead.created', schedule: null }, catalog)).toBe('Olay: Yeni aday eklendi');
    expect(describeTrigger({ kind: 'Manual', eventType: null, schedule: null }, null)).toBe('Elle çalıştırma');
  });

  it('drops conditions and actions that no longer fit when the trigger changes', () => {
    const definition: WorkflowDefinition = {
      trigger: { kind: 'Event', eventType: 'quote.accepted', schedule: null },
      conditions: { match: 'All', rules: [{ field: 'leadName', operator: 'Contains', value: 'a' }, { field: 'runDate', operator: 'IsEmpty', value: null }] },
      actions: [newAction(catalog.actions[0]), newAction(catalog.actions[1])],
    };

    const scheduled = changeTriggerKind(definition, 'Schedule', catalog);

    expect(scheduled.trigger.schedule?.frequency).toBe('Weekly');
    expect(scheduled.conditions?.rules.map((r) => r.field)).toEqual(['runDate']);
    expect(scheduled.actions.map((a) => a.type)).toEqual(['email.members']);
  });

  it('finds server errors for an editor path', () => {
    const errors = { 'definition.actions[0].title': ['"Görev başlığı" zorunlu.'] };
    expect(errorsAt(errors, 'actions[0].title')).toEqual(['"Görev başlığı" zorunlu.']);
    expect(errorsAt(errors, 'actions[1].title')).toEqual([]);
  });

  it('offers the declared webhook fields to conditions and placeholders', () => {
    const trigger = {
      kind: 'Webhook' as const,
      eventType: null,
      schedule: null,
      webhookFields: [
        { key: 'orderNo', label: 'Sipariş no', type: 'Text' as const },
        { key: '', label: 'Boş', type: 'Text' as const },
        { key: 'runDate', label: 'Ayrılmış', type: 'Text' as const },
        { key: 'amount', label: '', type: 'Number' as const },
      ],
    };

    const fields = visibleFields(trigger, catalog);

    expect(fields.map((f) => [f.key, f.label, f.type])).toEqual([
      ['orderNo', 'Sipariş no', 'Text'],
      ['amount', 'amount', 'Number'],
      ['runDate', 'Çalışma tarihi', 'Text'],
    ]);
    expect(describeTrigger(trigger, catalog)).toBe('Webhook çağrısı');
    expect(changeTriggerKind({ trigger, conditions: null, actions: [] }, 'Manual', catalog).trigger.webhookFields).toBeUndefined();
  });

  it('creates a branch with an empty question and two empty paths, and flattens nested steps', () => {
    const branch = newAction(catalog.actions[2]);
    expect(branch).toEqual({ type: 'flow.branch', parameters: {}, conditions: { match: 'All', rules: [] }, then: [], else: [] });

    const mail = newAction(catalog.actions[0]);
    const nested = { ...branch, then: [mail, mail], else: [mail] };
    expect(flattenActions([mail, nested]).length).toBe(5);
  });

  it('prunes conditions and steps inside branch paths when the trigger changes', () => {
    const crm = newAction(catalog.actions[1]);
    const mail = newAction(catalog.actions[0]);
    const definition: WorkflowDefinition = {
      trigger: { kind: 'Event', eventType: 'quote.accepted', schedule: null },
      conditions: null,
      actions: [
        {
          ...newAction(catalog.actions[2]),
          conditions: { match: 'Any', rules: [{ field: 'leadName', operator: 'Contains', value: 'a' }, { field: 'runDate', operator: 'IsEmpty', value: null }] },
          then: [crm, mail],
          else: [crm],
        },
      ],
    };

    const manual = changeTriggerKind(definition, 'Manual', catalog);
    const branch = manual.actions[0];

    expect(branch.conditions).toEqual({ match: 'Any', rules: [{ field: 'runDate', operator: 'IsEmpty', value: null }] });
    expect(branch.then?.map((a) => a.type)).toEqual(['email.members']);
    expect(branch.else).toEqual([]);
  });

  it('builds a curl example with the token header and sample values', () => {
    const example = webhookExample(
      { path: '/api/v1/hooks/automation/abc', tokenHeader: 'X-Yaka-Token', triggerToken: 'tok', signingSecret: 's' },
      'https://app.example.com',
      [
        { key: 'orderNo', label: 'Sipariş', type: 'Text' },
        { key: 'amount', label: 'Tutar', type: 'Number' },
      ],
    );

    expect(example).toContain('curl -X POST "https://app.example.com/api/v1/hooks/automation/abc"');
    expect(example).toContain('-H "X-Yaka-Token: tok"');
    expect(example).toContain(`-d '{"orderNo":"örnek","amount":100}'`);
  });
});
