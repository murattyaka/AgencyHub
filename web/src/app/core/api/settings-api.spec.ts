import { LOGO_MAX_BYTES, SettingItem, auditValue, changedSettings, contrastColor, settingHint } from './settings-api';

const item = (over: Partial<SettingItem>): SettingItem => ({
  key: 'finance.runHour',
  group: 'notifications',
  label: 'Günlük otomasyon saati',
  description: '',
  type: 'Int',
  unit: 'saat',
  options: null,
  min: 0,
  max: 23,
  default: '8',
  value: '8',
  isCustom: false,
  ...over,
});

describe('settings helpers', () => {
  it('sends only real changes', () => {
    const items = [item({}), item({ key: 'forms.maxSubmissionsPerHour', value: '40', isCustom: true }), item({ key: 'appearance.accentColor', type: 'Color', default: '', value: '' })];

    expect(changedSettings(items, {})).toEqual({});
    expect(changedSettings(items, { 'finance.runHour': '8' })).toEqual({}); // default typed again: nothing to save
    expect(changedSettings(items, { 'finance.runHour': ' 9 ' })).toEqual({ 'finance.runHour': '9' });
    expect(changedSettings(items, { 'forms.maxSubmissionsPerHour': '40' })).toEqual({}); // same as saved
    expect(changedSettings(items, { 'forms.maxSubmissionsPerHour': null })).toEqual({ 'forms.maxSubmissionsPerHour': null }); // reset
    expect(changedSettings(items, { 'appearance.accentColor': '' })).toEqual({}); // clearing an unset colour
    expect(changedSettings(items, { 'appearance.accentColor': '#0F766E' })).toEqual({ 'appearance.accentColor': '#0F766E' });
  });

  it('hints at the default and the allowed range', () => {
    expect(settingHint(item({}))).toBe('Varsayılan 8 saat · 0–23 arası');
    expect(settingHint(item({ type: 'Choice', options: [{ value: 'dark', label: 'Koyu' }], default: 'dark' }))).toBe('Varsayılan: Koyu');
    expect(settingHint(item({ type: 'Color', default: '' }))).toBe('Boşsa varsayılan renk kullanılır');
  });

  it('picks a readable text colour for an accent', () => {
    expect(contrastColor('#FFFFFF')).toBe('#000000');
    expect(contrastColor('#000000')).toBe('#ffffff');
    expect(contrastColor('#2457E6')).toBe('#ffffff');
    expect(contrastColor('#FFD600')).toBe('#000000');
    expect(contrastColor('mavi')).toBe('#ffffff');
  });
});

describe('settings history', () => {
  it('shows "varsayılan" for a missing own value', () => {
    expect(auditValue(null)).toBe('varsayılan');
    expect(auditValue('')).toBe('varsayılan');
    expect(auditValue('25')).toBe('25');
  });

  it('limits the logo to 512 KB like the server', () => {
    expect(LOGO_MAX_BYTES).toBe(512 * 1024);
  });
});