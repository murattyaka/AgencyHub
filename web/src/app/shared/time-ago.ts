import { Pipe, PipeTransform } from '@angular/core';

/** "3 dk önce" style relative time in Turkish. Pure: re-evaluated when the page reloads its data. */
export function timeAgo(value: string | null | undefined, now: number = Date.now()): string {
  if (!value) {
    return '—';
  }

  const seconds = Math.round((now - new Date(value).getTime()) / 1000);
  if (seconds < 0) {
    return 'az sonra';
  }
  if (seconds < 45) {
    return 'az önce';
  }
  const minutes = Math.round(seconds / 60);
  if (minutes < 60) {
    return `${minutes} dk önce`;
  }
  const hours = Math.round(minutes / 60);
  if (hours < 24) {
    return `${hours} sa önce`;
  }
  return `${Math.round(hours / 24)} gün önce`;
}

@Pipe({ name: 'timeAgo' })
export class TimeAgoPipe implements PipeTransform {
  transform(value: string | null | undefined): string {
    return timeAgo(value);
  }
}

/** Formats a percentage with Turkish decimal comma, e.g. 99,95 %. */
export function percent(value: number | null | undefined, digits = 2): string {
  return value === null || value === undefined ? '—' : `%${value.toLocaleString('tr-TR', { maximumFractionDigits: digits })}`;
}
