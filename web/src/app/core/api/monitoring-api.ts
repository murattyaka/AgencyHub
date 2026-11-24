import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import {
  ActionItem,
  ActionQuery,
  ActionStatus,
  ActionSummary,
  CheckPoint,
  Incident,
  MonitoredSite,
  MonitoringOverview,
  PagedResult,
} from './api-models';
import { toHttpParams } from './resource-api';

@Injectable({ providedIn: 'root' })
export class MonitoringApi {
  private readonly http = inject(HttpClient);

  overview(): Observable<MonitoringOverview> {
    return this.http.get<MonitoringOverview>('/api/v1/monitoring/overview');
  }

  sites(): Observable<MonitoredSite[]> {
    return this.http.get<MonitoredSite[]>('/api/v1/monitoring/sites');
  }

  checks(websiteId: string, hours: number): Observable<CheckPoint[]> {
    return this.http.get<CheckPoint[]>(`/api/v1/monitoring/sites/${encodeURIComponent(websiteId)}/checks`, {
      params: new HttpParams().set('hours', hours),
    });
  }

  incidents(query: { websiteId?: string | null; onlyOpen?: boolean; page?: number; pageSize?: number }): Observable<PagedResult<Incident>> {
    return this.http.get<PagedResult<Incident>>('/api/v1/monitoring/incidents', { params: toHttpParams(query) });
  }

  checkNow(websiteId: string): Observable<void> {
    return this.http.post<void>(`/api/v1/monitoring/sites/${encodeURIComponent(websiteId)}/check-now`, null);
  }
}

@Injectable({ providedIn: 'root' })
export class ActionsApi {
  private readonly http = inject(HttpClient);

  list(query: ActionQuery): Observable<PagedResult<ActionItem>> {
    return this.http.get<PagedResult<ActionItem>>('/api/v1/actions', { params: toHttpParams(query) });
  }

  summary(): Observable<ActionSummary> {
    return this.http.get<ActionSummary>('/api/v1/actions/summary');
  }

  changeStatus(id: string, status: ActionStatus): Observable<void> {
    return this.http.put<void>(`/api/v1/actions/${encodeURIComponent(id)}/status`, { status });
  }
}
