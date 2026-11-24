import { percent, timeAgo } from './time-ago';

describe('timeAgo / percent', () => {
  const now = new Date('2026-11-13T10:00:00Z').getTime();

  it.each([
    [null, '—'],
    ['2026-11-13T09:59:50Z', 'az önce'],
    ['2026-11-13T09:55:00Z', '5 dk önce'],
    ['2026-11-13T07:00:00Z', '3 sa önce'],
    ['2026-11-11T10:00:00Z', '2 gün önce'],
    ['2026-11-13T10:05:00Z', 'az sonra'],
  ])('timeAgo(%s) = %s', (value, expected) => {
    expect(timeAgo(value, now)).toBe(expected);
  });

  it('formats percentages with a Turkish decimal comma and a dash for missing data', () => {
    expect(percent(99.95)).toBe('%99,95');
    expect(percent(100)).toBe('%100');
    expect(percent(null)).toBe('—');
    expect(percent(87.456, 1)).toBe('%87,5');
  });
});
