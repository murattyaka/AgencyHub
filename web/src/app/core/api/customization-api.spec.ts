import {
  CUSTOM_FIELD_TYPES,
  FORM_FIELD_TYPES,
  UPLOAD_ACCEPT,
  UPLOAD_MAX_BYTES,
  displayValue,
  embedUrl,
  fieldTypeLabels,
  iframeSnippet,
  keyFromLabel,
  linkSnippet,
  publicFormUrl,
  publicLogoUrl,
  uniqueKey,
} from './customization-api';
import { AutomationCatalog, visibleFields } from './automation-api';

describe('customization helpers', () => {
  it('builds the same keys as the server from Turkish labels', () => {
    expect(keyFromLabel('Sektör')).toBe('sektor');
    expect(keyFromLabel('Sözleşme bitiş tarihi')).toBe('sozlesmeBitisTarihi');
    expect(keyFromLabel('  Çalışan sayısı (kişi) ')).toBe('calisanSayisiKisi');
    expect(keyFromLabel('İl / İlçe')).toBe('ilIlce');
    expect(keyFromLabel('E-posta')).toBe('ePosta');
    expect(keyFromLabel('2. telefon')).toBe('f2Telefon');
    expect(keyFromLabel('!!!')).toBe('alan');
    expect(keyFromLabel('x'.repeat(80)).length).toBe(30);
  });

  it('makes keys unique without exceeding 30 characters', () => {
    expect(uniqueKey('sektor', ['Sektor'])).toBe('sektor2');
    expect(uniqueKey('sektor', ['sektor', 'sektor2'])).toBe('sektor3');
    expect(uniqueKey('a'.repeat(30), ['a'.repeat(30)])).toBe('a'.repeat(29) + '2');
  });

  it('displays stored values in Turkish', () => {
    expect(displayValue('Checkbox', 'true')).toBe('Evet');
    expect(displayValue('Checkbox', 'false')).toBe('Hayır');
    expect(displayValue('Date', '2026-12-31')).toBe('31.12.2026');
    expect(displayValue('Number', '1250')).toBe((1250).toLocaleString('tr-TR'));
    expect(displayValue('Text', null)).toBe('—');
  });

  it('builds the public link and a safe button snippet', () => {
    expect(publicFormUrl('https://app.example.com', 'abc')).toBe('https://app.example.com/f/abc');
    const snippet = linkSnippet('https://app.example.com', 'abc', 'Talep <formu>');
    expect(snippet).toBe('<a href="https://app.example.com/f/abc" target="_blank" rel="noopener">Talep formu</a>');
    expect(snippet).not.toContain('iframe');
  });

  it('offers file questions and addresses the public logo by the form token', () => {
    expect(FORM_FIELD_TYPES).toContain('File');
    expect(CUSTOM_FIELD_TYPES as string[]).not.toContain('File'); // custom fields on records cannot hold files
    expect(fieldTypeLabels.File).toContain('Dosya');
    expect(publicLogoUrl('abc_DEF-1')).toBe('/api/v1/public/forms/abc_DEF-1/logo');
    expect(publicLogoUrl('a/b')).toBe('/api/v1/public/forms/a%2Fb/logo'); // the token is never trusted as a path
    expect(UPLOAD_ACCEPT).toBe('.pdf,.png,.jpg,.jpeg,.docx,.xlsx');
    expect(UPLOAD_MAX_BYTES).toBe(5 * 1024 * 1024);
  });

  it('builds an iframe snippet for the embed page and strips markup from the title', () => {
    expect(embedUrl('https://app.example.com', 'abc')).toBe('https://app.example.com/f/abc?embed=1');
    const snippet = iframeSnippet('https://app.example.com', 'abc', 'Talep "<formu>"');
    expect(snippet).toContain('<iframe src="https://app.example.com/f/abc?embed=1" title="Talep formu"');
    expect(snippet).toContain('loading="lazy"');
    // the optional resize script only trusts messages from the app's own origin and caps the height
    expect(snippet).toContain("e.origin!=='https://app.example.com'");
    expect(snippet).toContain('Math.min(');
  });

  it('offers form answers and record custom fields to workflows', () => {
    const field = (key: string) => ({ key, label: key, type: 'Text' as const, options: null, hidden: false, sample: null });
    const catalog: AutomationCatalog = {
      events: [
        { type: 'form.submitted', label: 'Form gönderildi', description: '', fields: [{ ...field('formId'), hidden: true }, field('formName')] },
        { type: 'task.completed', label: 'Görev tamamlandı', description: '', fields: [field('taskTitle')] },
      ],
      commonFields: [field('runDate')],
      operators: [],
      actions: [],
      templates: [],
      eventFields: { 'task.completed': [field('cfTaskSprint')] },
      forms: [{ id: 'f1', name: 'Talep', fields: [field('adSoyad')] }],
    };

    expect(visibleFields({ kind: 'Event', eventType: 'form.submitted', schedule: null, formId: 'f1' }, catalog).map((f) => f.key)).toEqual([
      'formName',
      'adSoyad',
      'runDate',
    ]);
    expect(visibleFields({ kind: 'Event', eventType: 'form.submitted', schedule: null, formId: null }, catalog).map((f) => f.key)).toEqual(['formName', 'runDate']);
    expect(visibleFields({ kind: 'Event', eventType: 'task.completed', schedule: null }, catalog).map((f) => f.key)).toEqual(['taskTitle', 'cfTaskSprint', 'runDate']);
  });
});
