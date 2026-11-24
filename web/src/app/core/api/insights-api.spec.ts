import { metricText } from './insights-api';

describe('metricText', () => {
  it('formats units the Turkish way and never invents values', () => {
    expect(metricText({ key: 'u', label: 'Uptime', value: 99.53, unit: '%', higherIsBetter: true })).toBe('%99,5');
    expect(metricText({ key: 'r', label: 'Yanıt', value: 240, unit: 'ms', higherIsBetter: false })).toBe('240 ms');
    expect(metricText({ key: 's', label: 'SEO', value: 83, unit: '/100', higherIsBetter: true })).toBe('83');
    expect(metricText({ key: 's', label: 'SEO', value: null, unit: '/100', higherIsBetter: true })).toBe('—');
    expect(metricText(undefined)).toBe('—');
  });
});