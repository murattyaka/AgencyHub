import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import {
  Client,
  ClientInput,
  ClientQuery,
  ClientStatus,
  PagedResult,
  PageQuery,
  Project,
  ProjectCreate,
  ProjectQuery,
  ProjectUpdate,
  Website,
  WebsiteCreate,
  WebsiteQuery,
  WebsiteUpdate,
} from './api-models';

/** Converts a query object to HttpParams, dropping empty values. */
export function toHttpParams(query: object): HttpParams {
  let params = new HttpParams();
  for (const [key, value] of Object.entries(query)) {
    if (value !== null && value !== undefined && value !== '') {
      params = params.set(key, String(value));
    }
  }
  return params;
}

/** Thin typed wrapper around one REST collection of the API. */
export abstract class ResourceApi<T, TCreate, TUpdate, TQuery extends PageQuery> {
  protected readonly http = inject(HttpClient);

  protected constructor(private readonly baseUrl: string) {}

  list(query: TQuery): Observable<PagedResult<T>> {
    return this.http.get<PagedResult<T>>(this.baseUrl, { params: toHttpParams(query) });
  }

  get(id: string): Observable<T> {
    return this.http.get<T>(`${this.baseUrl}/${encodeURIComponent(id)}`);
  }

  create(body: TCreate): Observable<T> {
    return this.http.post<T>(this.baseUrl, body);
  }

  update(id: string, body: TUpdate): Observable<T> {
    return this.http.put<T>(`${this.baseUrl}/${encodeURIComponent(id)}`, body);
  }

  delete(id: string): Observable<void> {
    return this.http.delete<void>(`${this.baseUrl}/${encodeURIComponent(id)}`);
  }
}

@Injectable({ providedIn: 'root' })
export class ClientsApi extends ResourceApi<Client, ClientInput, ClientInput & { status: ClientStatus }, ClientQuery> {
  constructor() {
    super('/api/v1/clients');
  }
}

@Injectable({ providedIn: 'root' })
export class ProjectsApi extends ResourceApi<Project, ProjectCreate, ProjectUpdate, ProjectQuery> {
  constructor() {
    super('/api/v1/projects');
  }
}

@Injectable({ providedIn: 'root' })
export class WebsitesApi extends ResourceApi<Website, WebsiteCreate, WebsiteUpdate, WebsiteQuery> {
  constructor() {
    super('/api/v1/websites');
  }
}
