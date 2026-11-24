import { formatMoney, formatTotals, localInputToUtc, utcToLocalInput } from './crm-api';

describe('crm money helpers', () => {
  it('formats amounts per currency and never sums across currencies', () => {
    expect(formatMoney(120000, 'TRY')).toContain('120.000');
    expect(formatTotals([])).toBe('—');
    const text = formatTotals([
      { currency: 'TRY', amount: 1000 },
      { currency: 'USD', amount: 500 },
    ]);
    expect(text).toContain(' + ');
    expect(text).toContain('1.000');
    expect(text).toContain('500');
  });

  it('falls back to the plain code for unknown currencies', () => {
    expect(formatMoney(5, 'ZZZ')).toContain('ZZZ');
  });
});

describe('crm date helpers', () => {
  it('round-trips a local date-time through UTC', () => {
    const utc = localInputToUtc('2026-11-20T14:30');
    expect(utc).not.toBeNull();
    expect(utcToLocalInput(utc)).toBe('2026-11-20T14:30');
  });

  it('treats empty or invalid input as no date', () => {
    expect(localInputToUtc('')).toBeNull();
    expect(localInputToUtc('not a date')).toBeNull();
    expect(utcToLocalInput(null)).toBeNull();
  });
});
