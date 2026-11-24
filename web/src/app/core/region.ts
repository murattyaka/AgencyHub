/**
 * The agency's time zone (ADR-049): business "today", date formatting and schedule hints follow it, like the server.
 * Set once after sign-in by AppearanceService; Türkiye until then.
 */
export const DEFAULT_TIME_ZONE = 'Europe/Istanbul';

let zone = DEFAULT_TIME_ZONE;

export function setAgencyTimeZone(id: string | null | undefined): void {
  zone = id && isValidZone(id) ? id : DEFAULT_TIME_ZONE;
}

export function agencyTimeZone(): string {
  return zone;
}

function isValidZone(id: string): boolean {
  try {
    new Intl.DateTimeFormat('en-CA', { timeZone: id });
    return true;
  } catch {
    return false;
  }
}

/** The agency's calendar date of an instant as yyyy-MM-dd. */
export function dateInZone(instant: Date | number, timeZone: string = zone): string {
  return new Intl.DateTimeFormat('en-CA', { timeZone, year: 'numeric', month: '2-digit', day: '2-digit' }).format(instant);
}

/** Today in the agency's time zone as yyyy-MM-dd (what the server uses for business dates). */
export function todayInZone(now: number = Date.now()): string {
  return dateInZone(now);
}

/** "24.11.2026 09:00" in the agency's time zone. */
export function formatInZone(value: string | Date | null | undefined, timeZone: string = zone): string {
  return value ? new Date(value).toLocaleString('tr-TR', { dateStyle: 'short', timeStyle: 'short', timeZone }) : '—';
}

/** Turkish label of a zone for hints, e.g. "Türkiye saati". */
export function zoneLabel(id: string = zone): string {
  const labels: Record<string, string> = {
    'Europe/Istanbul': 'Türkiye saati',
    'Europe/London': 'Londra saati',
    'Europe/Berlin': 'Orta Avrupa saati',
    'Europe/Athens': 'Doğu Avrupa saati',
    'Asia/Dubai': 'Dubai saati',
    'Asia/Baku': 'Bakü saati',
    'America/New_York': 'New York saati',
    'America/Los_Angeles': 'Los Angeles saati',
    UTC: 'UTC',
  };
  return labels[id] ?? id;
}
