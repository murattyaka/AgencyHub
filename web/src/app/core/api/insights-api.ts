import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { FindingSeverity } from './api-models';

export interface ReportMetric {
  key: string;
  label: string;
  value: number | null;
  unit: string | null;
  higherIsBetter: boolean;
}

export interface ReportSite {
  websiteId: string;
  name: string;
  url: string;
  metrics: ReportMetric[];
  openActions: number;
  criticalActions: number;
}

export interface ReportAction {
  id: string;
  websiteId: string;
  websiteName: string;
  source: string;
  severity: FindingSeverity;
  title: string;
  evidence: string;
  recommendation: string;
  estimatedEffort: string | null;
}

export interface ExecutiveReport {
  generatedAtUtc: string;
  agencyName: string;
  sites: number;
  openActions: number;
  critical: number;
  high: number;
  medium: number;
  low: number;
  agencyMetrics: ReportMetric[];
  siteRows: ReportSite[];
  topActions: ReportAction[];
}

export interface InsightSettings {
  weeklyReportEnabled: boolean;
  aiEnabled: boolean;
  aiEnabledAtUtc: string | null;
  lastReportSentAtUtc: string | null;
  aiConfigured: boolean;
}

export interface AdvisorItem {
  priority: number;
  title: string;
  website: string;
  why: string;
  evidence: string;
  recommendation: string;
  effort: string;
  confidence: string;
}

export interface AdvisorRun {
  id: string;
  source: 'Rules' | 'Ai';
  model: string | null;
  summary: string;
  items: AdvisorItem[];
  note: string | null;
  inputTokens: number;
  outputTokens: number;
  createdAtUtc: string;
}

export interface AdvisorStatus {
  aiConfigured: boolean;
  aiEnabledForAgency: boolean;
  model: string | null;
  lastRunAtUtc: string | null;
}

@Injectable({ providedIn: 'root' })
export class InsightsApi {
  private readonly http = inject(HttpClient);
  private readonly base = '/api/v1/insights';

  report(): Observable<ExecutiveReport> {
    return this.http.get<ExecutiveReport>(`${this.base}/report`);
  }

  /** Downloaded through HttpClient so the Bearer token is attached (a plain link would not carry it). */
  excel(): Observable<Blob> {
    return this.http.get(`${this.base}/report.xlsx`, { responseType: 'blob' });
  }

  send(): Observable<{ recipients: number }> {
    return this.http.post<{ recipients: number }>(`${this.base}/report/send`, {});
  }

  settings(): Observable<InsightSettings> {
    return this.http.get<InsightSettings>(`${this.base}/settings`);
  }

  updateSettings(weeklyReportEnabled: boolean, aiEnabled: boolean): Observable<InsightSettings> {
    return this.http.put<InsightSettings>(`${this.base}/settings`, { weeklyReportEnabled, aiEnabled });
  }

  advisorStatus(): Observable<AdvisorStatus> {
    return this.http.get<AdvisorStatus>(`${this.base}/advisor/status`);
  }

  advisorRuns(): Observable<AdvisorRun[]> {
    return this.http.get<AdvisorRun[]>(`${this.base}/advisor/runs`);
  }

  runAdvisor(): Observable<AdvisorRun> {
    return this.http.post<AdvisorRun>(`${this.base}/advisor/runs`, {});
  }
}

export function metricText(metric: ReportMetric | undefined): string {
  if (!metric || metric.value === null) return '—';
  const value = Number.isInteger(metric.value) ? String(metric.value) : metric.value.toFixed(1).replace('.', ',');
  return metric.unit === '%' ? `%${value}` : metric.unit === 'ms' ? `${value} ms` : value;
}
