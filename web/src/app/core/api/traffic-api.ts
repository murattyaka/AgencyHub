import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

export interface NamedCount {
  name: string;
  value: number;
}

export interface Ga4Summary {
  sessions: number;
  activeUsers: number;
  engagementRate: number;
  averageSessionSeconds: number;
  countries: NamedCount[];
  devices: NamedCount[];
  channels: NamedCount[];
  topPages: NamedCount[];
}

export interface SearchConsoleSummary {
  clicks: number;
  impressions: number;
  ctr: number;
  position: number;
  topQueries: { query: string; clicks: number; impressions: number; position: number }[];
}

export interface ClaritySummary {
  sessions: number | null;
  averageScrollDepth: number | null;
  rageClickPercent: number | null;
  deadClickPercent: number | null;
  activeTimeSeconds: number | null;
}

export interface TrafficSite {
  websiteId: string;
  name: string;
  url: string;
  ga4PropertyId: string | null;
  searchConsoleSite: string | null;
  clarityProjectId: string | null;
  clarityConnected: boolean;
  capturedAtUtc: string | null;
  ga4: Ga4Summary | null;
  searchConsole: SearchConsoleSummary | null;
  clarity: ClaritySummary | null;
  errors: string | null;
}

export interface TrafficStatus {
  googleConfigured: boolean;
  googleConnected: boolean;
  connectedAtUtc: string | null;
  lastError: string | null;
}

export interface GoogleProperty {
  id: string;
  name: string;
}

@Injectable({ providedIn: 'root' })
export class TrafficApi {
  private readonly http = inject(HttpClient);
  private readonly base = '/api/v1/traffic';

  status(): Observable<TrafficStatus> {
    return this.http.get<TrafficStatus>(`${this.base}/status`);
  }

  sites(): Observable<TrafficSite[]> {
    return this.http.get<TrafficSite[]>(`${this.base}/sites`);
  }

  connect(): Observable<{ url: string }> {
    return this.http.post<{ url: string }>(`${this.base}/google/connect`, {});
  }

  disconnect(): Observable<void> {
    return this.http.delete<void>(`${this.base}/google`);
  }

  properties(): Observable<{ ga4: GoogleProperty[]; searchConsole: GoogleProperty[] }> {
    return this.http.get<{ ga4: GoogleProperty[]; searchConsole: GoogleProperty[] }>(`${this.base}/google/properties`);
  }

  setSources(websiteId: string, body: { ga4PropertyId: string | null; searchConsoleSite: string | null; clarityProjectId: string | null; clarityToken: string | null }): Observable<void> {
    return this.http.put<void>(`${this.base}/sites/${websiteId}/sources`, body);
  }

  refresh(websiteId: string): Observable<void> {
    return this.http.post<void>(`${this.base}/sites/${websiteId}/refresh`, {});
  }
}

/** Only https://accounts.google.com may receive the browser: never follow an unexpected redirect target. */
export function isGoogleConsentUrl(url: string): boolean {
  try {
    const parsed = new URL(url);
    return parsed.protocol === 'https:' && parsed.hostname === 'accounts.google.com';
  } catch {
    return false;
  }
}
