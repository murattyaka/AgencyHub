import { DEFAULT_TIME_ZONE, agencyTimeZone, dateInZone, formatInZone, setAgencyTimeZone, todayInZone, zoneLabel } from './region';

describe('agency time zone', () => {
  afterEach(() => setAgencyTimeZone(null));

  it('defaults to Türkiye and ignores unknown zones', () => {
    expect(agencyTimeZone()).toBe(DEFAULT_TIME_ZONE);
    setAgencyTimeZone('Mars/Olympus');
    expect(agencyTimeZone()).toBe(DEFAULT_TIME_ZONE);
    setAgencyTimeZone('America/New_York');
    expect(agencyTimeZone()).toBe('America/New_York');
  });

  it('computes the calendar date of an instant in the chosen zone', () => {
    const instant = Date.UTC(2026, 10, 23, 22, 30); // 22:30 UTC on 23 Nov
    expect(dateInZone(instant, 'Europe/Istanbul')).toBe('2026-11-24'); // 01:30 next day
    expect(dateInZone(instant, 'America/New_York')).toBe('2026-11-23'); // 17:30
    expect(dateInZone(instant, 'UTC')).toBe('2026-11-23');
  });

  it('uses the configured zone for "today"', () => {
    const instant = Date.UTC(2026, 10, 23, 22, 30);
    setAgencyTimeZone('Europe/Istanbul');
    expect(todayInZone(instant)).toBe('2026-11-24');
    setAgencyTimeZone('America/Los_Angeles');
    expect(todayInZone(instant)).toBe('2026-11-23');
  });

  it('formats instants in the zone and labels it in Turkish', () => {
    const instant = new Date(Date.UTC(2026, 10, 23, 6, 0));
    expect(formatInZone(instant, 'Europe/Istanbul')).toContain('09:00');
    expect(formatInZone(instant, 'UTC')).toContain('06:00');
    expect(formatInZone(null)).toBe('—');
    expect(zoneLabel('Europe/Istanbul')).toBe('Türkiye saati');
    expect(zoneLabel('Asia/Tokyo')).toBe('Asia/Tokyo');
  });
});
