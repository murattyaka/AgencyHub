import { describe, expect, it } from 'vitest';
import { VITALS, rateVital, seconds } from './performance.page';

describe('rateVital', () => {
  it('uses the Web Vitals thresholds (inclusive good/poor limits)', () => {
    expect(rateVital(null, VITALS.lcp)).toBe('idle');
    expect(rateVital(2500, VITALS.lcp)).toBe('good');
    expect(rateVital(2501, VITALS.lcp)).toBe('warn');
    expect(rateVital(4000, VITALS.lcp)).toBe('warn');
    expect(rateVital(4001, VITALS.lcp)).toBe('bad');
    expect(rateVital(0.1, VITALS.cls)).toBe('good');
    expect(rateVital(0.26, VITALS.cls)).toBe('bad');
  });
});

describe('seconds', () => {
  it('formats milliseconds as Turkish seconds with one decimal', () => {
    expect(seconds(null)).toBe('—');
    expect(seconds(2500)).toBe('2,5 sn');
    expect(seconds(1000)).toBe('1,0 sn');
  });
});
