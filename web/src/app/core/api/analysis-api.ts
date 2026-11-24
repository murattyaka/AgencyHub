import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import {
  IssueCategory,
  PagedResult,
  PerformanceOverview,
  PerformanceSite,
  ScorePoint,
  SeoIssue,
  SeoOverview,
  SeoPage,
  SeoSite,
} from './api-models';
import { toHttpParams } from './resource-api';

const id = (value: string) => encodeURIComponent(value);

@Injectable({ providedIn: 'root' })
export class SeoApi {
  private readonly http = inject(HttpClient);

  overview(): Observable<SeoOverview> {
    return this.http.get<SeoOverview>('/api/v1/seo/overview');
  }

  sites(): Observable<SeoSite[]> {
    return this.http.get<SeoSite[]>('/api/v1/seo/sites');
  }

  issues(websiteId: string, category?: IssueCategory): Observable<SeoIssue[]> {
    const params = category ? new HttpParams().set('category', category) : undefined;
    return this.http.get<SeoIssue[]>(`/api/v1/seo/sites/${id(websiteId)}/issues`, { params });
  }

  pages(websiteId: string, query: { page?: number; pageSize?: number; onlyWithIssues?: boolean }): Observable<PagedResult<SeoPage>> {
    return this.http.get<PagedResult<SeoPage>>(`/api/v1/seo/sites/${id(websiteId)}/pages`, { params: toHttpParams(query) });
  }

  crawlNow(websiteId: string): Observable<void> {
    return this.http.post<void>(`/api/v1/seo/sites/${id(websiteId)}/crawl-now`, null);
  }
}

@Injectable({ providedIn: 'root' })
export class PerformanceApi {
  private readonly http = inject(HttpClient);

  overview(): Observable<PerformanceOverview> {
    return this.http.get<PerformanceOverview>('/api/v1/performance/overview');
  }

  sites(): Observable<PerformanceSite[]> {
    return this.http.get<PerformanceSite[]>('/api/v1/performance/sites');
  }

  history(websiteId: string, days: number): Observable<ScorePoint[]> {
    return this.http.get<ScorePoint[]>(`/api/v1/performance/sites/${id(websiteId)}/history`, {
      params: new HttpParams().set('days', days),
    });
  }

  runNow(websiteId: string): Observable<void> {
    return this.http.post<void>(`/api/v1/performance/sites/${id(websiteId)}/run-now`, null);
  }
}
