import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

export type SettingType = 'Int' | 'Choice' | 'Color';
export type SettingScope = 'Agency' | 'Platform';

export interface SettingOption {
  value: string;
  label: string;
}

export interface SettingGroup {
  id: string;
  label: string;
  description: string;
}

export interface SettingItem {
  key: string;
  group: string;
  label: string;
  description: string;
  type: SettingType;
  unit: string | null;
  options: SettingOption[] | null;
  /** Effective bounds (code bounds tightened by the platform). */
  min: number | null;
  max: number | null;
  default: string;
  value: string;
  isCustom: boolean;
}

export interface SettingsResponse {
  groups: SettingGroup[];
  items: SettingItem[];
}

export interface Appearance {
  accentColor: string | null;
  defaultTheme: 'dark' | 'light';
  /** IANA id of the agency's time zone. */
  timeZone: string;
}

export interface PlatformItem {
  key: string;
  group: string;
  label: string;
  description: string;
  type: SettingType;
  scope: SettingScope;
  unit: string | null;
  options: SettingOption[] | null;
  codeMin: number | null;
  codeMax: number | null;
  codeDefault: string;
  defaultOverride: string | null;
  minOverride: number | null;
  maxOverride: number | null;
}

export interface PlatformSettingsResponse {
  groups: SettingGroup[];
  items: PlatformItem[];
}

export interface PlatformChange {
  key: string;
  defaultValue: string | null;
  min: number | null;
  max: number | null;
}

/** One recorded change of an agency setting or its logo. A null value means "default" (or "none"). */
export interface SettingAuditItem {
  key: string;
  label: string;
  oldValue: string | null;
  newValue: string | null;
  changedAtUtc: string;
  changedBy: string | null;
}

/** "25", or "varsayılan" for no own value. */
export function auditValue(value: string | null): string {
  return value === null || value === '' ? 'varsayılan' : value;
}

export const LOGO_MAX_BYTES = 512 * 1024;

@Injectable({ providedIn: 'root' })
export class SettingsApi {
  private readonly http = inject(HttpClient);
  private readonly base = '/api/v1/settings';

  get(): Observable<SettingsResponse> {
    return this.http.get<SettingsResponse>(this.base);
  }

  /** Changed keys only; null resets a key to its default. */
  save(values: Record<string, string | null>): Observable<SettingsResponse> {
    return this.http.put<SettingsResponse>(this.base, { values });
  }

  appearance(): Observable<Appearance> {
    return this.http.get<Appearance>(`${this.base}/appearance`);
  }

  /** Who changed what (newest first, up to 100). Owner/Admin only. */
  audit(): Observable<SettingAuditItem[]> {
    return this.http.get<SettingAuditItem[]>(`${this.base}/audit`);
  }

  /** Changes of platform defaults and bounds (platform administrators only). */
  platformAudit(): Observable<SettingAuditItem[]> {
    return this.http.get<SettingAuditItem[]>('/api/v1/platform/settings/audit');
  }

  /** The agency logo as a blob; 404 (error) when there is none. */
  logo(): Observable<Blob> {
    return this.http.get(`${this.base}/logo`, { responseType: 'blob' });
  }

  uploadLogo(file: File): Observable<void> {
    const body = new FormData();
    body.append('file', file, file.name);
    return this.http.put<void>(`${this.base}/logo`, body);
  }

  deleteLogo(): Observable<void> {
    return this.http.delete<void>(`${this.base}/logo`);
  }

  isPlatformAdmin(): Observable<{ isPlatformAdmin: boolean }> {
    return this.http.get<{ isPlatformAdmin: boolean }>(`${this.base}/me`);
  }

  platform(): Observable<PlatformSettingsResponse> {
    return this.http.get<PlatformSettingsResponse>('/api/v1/platform/settings');
  }

  savePlatform(items: PlatformChange[]): Observable<PlatformSettingsResponse> {
    return this.http.put<PlatformSettingsResponse>('/api/v1/platform/settings', { items });
  }
}

// ---- Pure helpers ---------------------------------------------------------------------------------

/** Keys whose draft differs from the saved value; an empty draft (or "back to default") is sent as null. */
export function changedSettings(items: SettingItem[], draft: Record<string, string | null>): Record<string, string | null> {
  const changes: Record<string, string | null> = {};
  for (const item of items) {
    if (!(item.key in draft)) {
      continue;
    }
    const text = draft[item.key]?.trim();
    const wanted = text ? text : null;
    const saved = item.isCustom ? item.value : null;
    // Unchanged: same as the saved custom value, or the default typed again while nothing custom is saved.
    const unchanged = wanted === saved || (!item.isCustom && wanted === item.value);
    if (!unchanged) {
      changes[item.key] = wanted;
    }
  }
  return changes;
}

/** "Varsayılan 8 saat · 0–23 arası" for the hint under a field. */
export function settingHint(item: SettingItem): string {
  const unit = item.unit ? ` ${item.unit}` : '';
  switch (item.type) {
    case 'Int':
      return `Varsayılan ${item.default}${unit} · ${item.min}–${item.max} arası`;
    case 'Choice':
      return `Varsayılan: ${item.options?.find((o) => o.value === item.default)?.label ?? item.default}`;
    default:
      return item.default ? `Varsayılan ${item.default}` : 'Boşsa varsayılan renk kullanılır';
  }
}

/** Readable text colour (black/white) for a background hex (#RRGGBB), by relative luminance. */
export function contrastColor(hex: string): '#000000' | '#ffffff' {
  const m = /^#([0-9a-f]{6})$/i.exec(hex);
  if (!m) {
    return '#ffffff';
  }
  const channel = (offset: number) => {
    const c = parseInt(m[1].slice(offset, offset + 2), 16) / 255;
    return c <= 0.03928 ? c / 12.92 : Math.pow((c + 0.055) / 1.055, 2.4);
  };
  const luminance = 0.2126 * channel(0) + 0.7152 * channel(2) + 0.0722 * channel(4);
  return luminance > 0.4 ? '#000000' : '#ffffff';
}
