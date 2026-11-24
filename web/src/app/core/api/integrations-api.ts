import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

export type ChannelKind = 'Teams' | 'Telegram';
export type NotificationEvent = 'SiteDown' | 'SiteRecovered' | 'CriticalFinding' | 'Report' | 'Automation';

export interface Channel {
  id: string;
  name: string;
  kind: ChannelKind;
  target: string;
  /** Comma-separated flags as serialized by the API, e.g. "SiteDown, SiteRecovered". */
  events: string;
  isEnabled: boolean;
  lastSentAtUtc: string | null;
  lastError: string | null;
}

export interface ChannelInput {
  name: string;
  kind: ChannelKind;
  events: string;
  isEnabled: boolean;
  webhookUrl?: string | null;
  botToken?: string | null;
  chatId?: string | null;
}

export interface DomainProfile {
  websiteId: string;
  host: string;
  domain: string;
  rdapStatus: 'Unknown' | 'Ok' | 'Unsupported' | 'Failed';
  expiresAtUtc: string | null;
  daysToExpiry: number | null;
  registrar: string | null;
  nameServers: string[];
  previousNameServers: string | null;
  nameServersChangedAtUtc: string | null;
  spfRecord: string | null;
  dmarcRecord: string | null;
  mxHosts: string[];
  lastCheckedAtUtc: string | null;
  lastError: string | null;
}

@Injectable({ providedIn: 'root' })
export class IntegrationsApi {
  private readonly http = inject(HttpClient);
  private readonly base = '/api/v1/integrations/channels';

  channels(): Observable<Channel[]> {
    return this.http.get<Channel[]>(this.base);
  }

  create(input: ChannelInput): Observable<Channel> {
    return this.http.post<Channel>(this.base, input);
  }

  update(id: string, input: ChannelInput): Observable<Channel> {
    return this.http.put<Channel>(`${this.base}/${id}`, input);
  }

  delete(id: string): Observable<void> {
    return this.http.delete<void>(`${this.base}/${id}`);
  }

  test(id: string): Observable<{ success: boolean; error: string | null }> {
    return this.http.post<{ success: boolean; error: string | null }>(`${this.base}/${id}/test`, {});
  }

  domains(): Observable<DomainProfile[]> {
    return this.http.get<DomainProfile[]>('/api/v1/domains');
  }
}

export const eventLabels: Record<NotificationEvent, string> = {
  SiteDown: 'Site erişilemiyor',
  SiteRecovered: 'Site geri döndü',
  CriticalFinding: 'Kritik bulgu',
  Report: 'Haftalık rapor',
  Automation: 'Akış Stüdyosu mesajları',
};

export function parseEvents(value: string): NotificationEvent[] {
  return value
    .split(',')
    .map((v) => v.trim())
    .filter((v): v is NotificationEvent => v in eventLabels);
}
