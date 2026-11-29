import { describe, expect, it } from 'vitest';
import { CustomFieldDefinition } from '../../core/api/customization-api';
import { formatFieldValue } from './custom-field-column';

const def = (type: CustomFieldDefinition['type']): CustomFieldDefinition => ({
  id: '1',
  entityType: 'Client',
  key: 'k',
  label: 'K',
  type,
  options: [],
  isRequired: false,
  sortOrder: 0,
});

describe('formatFieldValue', () => {
  it('shows a dash when there is no value', () => {
    expect(formatFieldValue(def('Text'), undefined)).toBe('—');
    expect(formatFieldValue(def('Text'), '')).toBe('—');
  });

  it('turns checkbox values into Evet/Hayır', () => {
    expect(formatFieldValue(def('Checkbox'), 'true')).toBe('Evet');
    expect(formatFieldValue(def('Checkbox'), 'false')).toBe('Hayır');
  });

  it('formats dates as dd.MM.yyyy and leaves other text alone', () => {
    expect(formatFieldValue(def('Date'), '2027-01-31')).toBe('31.01.2027');
    expect(formatFieldValue(def('Date'), 'not a date')).toBe('not a date');
    expect(formatFieldValue(def('Choice'), 'Turizm')).toBe('Turizm');
    expect(formatFieldValue(null, 'x')).toBe('x');
  });
});
