import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { PagedResult } from './api-models';

export type CustomEntityType = 'Client' | 'Project' | 'Task';
export type CustomFieldType = 'Text' | 'LongText' | 'Number' | 'Date' | 'Choice' | 'Checkbox';
export type FormFieldType = CustomFieldType | 'Email' | 'Phone';
export type SavedViewPage = 'tasks' | 'clients' | 'leads';

export interface CustomFieldDefinition {
  id: string;
  entityType: CustomEntityType;
  key: string;
  label: string;
  type: CustomFieldType;
  options: string[];
  isRequired: boolean;
  sortOrder: number;
}

export interface CustomFieldInput {
  entityType: CustomEntityType;
  label: string;
  type: CustomFieldType;
  options: string[] | null;
  isRequired: boolean;
  sortOrder: number | null;
}

export interface CustomFieldValues {
  entityType: CustomEntityType;
  entityId: string;
  fields: CustomFieldDefinition[];
  values: Record<string, string | null>;
  updatedAtUtc: string | null;
}

export interface FormField {
  key: string;
  label: string;
  type: FormFieldType;
  required: boolean;
  options: string[] | null;
  placeholder: string | null;
}

export interface LeadMapping {
  nameField: string | null;
  emailField: string | null;
  phoneField: string | null;
  companyField: string | null;
}

export interface FormInput {
  name: string;
  description: string | null;
  fields: FormField[];
  successMessage: string | null;
  createLead: boolean;
  leadMapping: LeadMapping;
  isPublished: boolean;
}

export interface FormDetail extends FormInput {
  id: string;
  publicToken: string;
  submissionCount: number;
  lastSubmissionAtUtc: string | null;
  createdAtUtc: string;
}

export interface Submission {
  id: string;
  submittedAtUtc: string;
  answers: { label: string; value: string }[];
  leadId: string | null;
}

export interface PublicFormField {
  key: string;
  label: string;
  type: FormFieldType;
  required: boolean;
  options: string[];
  placeholder: string | null;
}

export interface PublicForm {
  name: string;
  description: string | null;
  fields: PublicFormField[];
}

export interface SavedView<T = Record<string, unknown>> {
  id: string;
  page: SavedViewPage;
  name: string;
  state: T;
  isShared: boolean;
  isMine: boolean;
  canDelete: boolean;
  createdAtUtc: string;
}

@Injectable({ providedIn: 'root' })
export class CustomFieldsApi {
  private readonly http = inject(HttpClient);
  private readonly base = '/api/v1/custom-fields';

  list(entityType?: CustomEntityType): Observable<CustomFieldDefinition[]> {
    return this.http.get<CustomFieldDefinition[]>(this.base, { params: entityType ? { entityType } : {} });
  }

  /** One field of several records (list columns): record id → stored value; records without a value have no entry. */
  column(entityType: CustomEntityType, key: string, ids: readonly string[]): Observable<Record<string, string>> {
    return this.http.get<Record<string, string>>(`${this.base}/values/${entityType}`, { params: { key, ids: ids.join(',') } });
  }

  create(input: CustomFieldInput): Observable<CustomFieldDefinition> {
    return this.http.post<CustomFieldDefinition>(this.base, input);
  }

  update(id: string, input: CustomFieldInput): Observable<CustomFieldDefinition> {
    return this.http.put<CustomFieldDefinition>(`${this.base}/${id}`, input);
  }

  delete(id: string): Observable<void> {
    return this.http.delete<void>(`${this.base}/${id}`);
  }

  values(entityType: CustomEntityType, entityId: string): Observable<CustomFieldValues> {
    return this.http.get<CustomFieldValues>(`${this.base}/values/${entityType}/${entityId}`);
  }

  saveValues(entityType: CustomEntityType, entityId: string, values: Record<string, string | null>): Observable<CustomFieldValues> {
    return this.http.put<CustomFieldValues>(`${this.base}/values/${entityType}/${entityId}`, { values });
  }
}

@Injectable({ providedIn: 'root' })
export class FormsApi {
  private readonly http = inject(HttpClient);
  private readonly base = '/api/v1/forms';

  list(): Observable<FormDetail[]> {
    return this.http.get<FormDetail[]>(this.base);
  }

  get(id: string): Observable<FormDetail> {
    return this.http.get<FormDetail>(`${this.base}/${id}`);
  }

  create(input: FormInput): Observable<FormDetail> {
    return this.http.post<FormDetail>(this.base, input);
  }

  update(id: string, input: FormInput): Observable<FormDetail> {
    return this.http.put<FormDetail>(`${this.base}/${id}`, input);
  }

  rotateLink(id: string): Observable<FormDetail> {
    return this.http.post<FormDetail>(`${this.base}/${id}/rotate-link`, {});
  }

  delete(id: string): Observable<void> {
    return this.http.delete<void>(`${this.base}/${id}`);
  }

  submissions(id: string, page = 1, pageSize = 20): Observable<PagedResult<Submission>> {
    return this.http.get<PagedResult<Submission>>(`${this.base}/${id}/submissions`, { params: { page, pageSize } });
  }
}

/** Anonymous: the public form page. */
@Injectable({ providedIn: 'root' })
export class PublicFormsApi {
  private readonly http = inject(HttpClient);

  get(token: string): Observable<PublicForm> {
    return this.http.get<PublicForm>(`/api/v1/public/forms/${encodeURIComponent(token)}`);
  }

  submit(token: string, values: Record<string, string | boolean | null>, hp: string): Observable<{ message: string }> {
    return this.http.post<{ message: string }>(`/api/v1/public/forms/${encodeURIComponent(token)}`, { values, hp });
  }
}

@Injectable({ providedIn: 'root' })
export class SavedViewsApi {
  private readonly http = inject(HttpClient);
  private readonly base = '/api/v1/saved-views';

  list<T>(page: SavedViewPage): Observable<SavedView<T>[]> {
    return this.http.get<SavedView<T>[]>(this.base, { params: { page } });
  }

  create<T>(page: SavedViewPage, name: string, state: T, isShared: boolean): Observable<SavedView<T>> {
    return this.http.post<SavedView<T>>(this.base, { page, name, state, isShared });
  }

  delete(id: string): Observable<void> {
    return this.http.delete<void>(`${this.base}/${id}`);
  }
}

// ---- Labels and helpers ----------------------------------------------------------------------------

export const entityTypeLabels: Record<CustomEntityType, string> = {
  Client: 'Müşteriler',
  Project: 'Projeler',
  Task: 'Görevler',
};

export const fieldTypeLabels: Record<FormFieldType, string> = {
  Text: 'Kısa metin',
  LongText: 'Uzun metin',
  Number: 'Sayı',
  Date: 'Tarih',
  Choice: 'Seçim listesi',
  Checkbox: 'Onay kutusu (evet/hayır)',
  Email: 'E-posta',
  Phone: 'Telefon',
};

export const CUSTOM_FIELD_TYPES: CustomFieldType[] = ['Text', 'LongText', 'Number', 'Date', 'Choice', 'Checkbox'];
export const FORM_FIELD_TYPES: FormFieldType[] = ['Text', 'Email', 'Phone', 'LongText', 'Number', 'Date', 'Choice', 'Checkbox'];

const FOLD: Record<string, string> = { ç: 'c', ğ: 'g', ı: 'i', i: 'i', ö: 'o', ş: 's', ü: 'u', â: 'a', î: 'i', û: 'u' };

/** Same rule as the server: "Sözleşme bitiş tarihi" → "sozlesmeBitisTarihi" (letters and digits only). */
export function keyFromLabel(label: string, maxLength = 30): string {
  let key = '';
  let upperNext = false;
  for (const raw of label.trim()) {
    const lower = raw.toLocaleLowerCase('tr-TR');
    const c = FOLD[lower] ?? lower;
    if (/^[a-z0-9]$/.test(c)) {
      if (key.length === 0 && /[0-9]/.test(c)) {
        key += 'f';
      }
      key += upperNext && key.length > 0 ? c.toUpperCase() : c;
      upperNext = false;
    } else {
      upperNext = true;
    }
    if (key.length >= maxLength) {
      break;
    }
  }
  return key || 'alan';
}

/** "key", "key2", … until unused (case-insensitive). */
export function uniqueKey(key: string, taken: string[]): string {
  const used = new Set(taken.map((k) => k.toLowerCase()));
  let candidate = key;
  for (let i = 2; used.has(candidate.toLowerCase()); i++) {
    const suffix = String(i);
    candidate = (key.length + suffix.length > 30 ? key.slice(0, 30 - suffix.length) : key) + suffix;
  }
  return candidate;
}

/** Display of a stored value: dates dd.MM.yyyy, checkboxes Evet/Hayır, numbers Turkish. */
export function displayValue(type: FormFieldType, value: string | null | undefined): string {
  if (value === null || value === undefined || value === '') {
    return '—';
  }
  switch (type) {
    case 'Checkbox':
      return value === 'true' ? 'Evet' : 'Hayır';
    case 'Date': {
      const [y, m, d] = value.split('-');
      return y && m && d ? `${d}.${m}.${y}` : value;
    }
    case 'Number': {
      const n = Number(value);
      return Number.isFinite(n) ? n.toLocaleString('tr-TR') : value;
    }
    default:
      return value;
  }
}

/** Public link of a form, opened by visitors without signing in. */
export function publicFormUrl(origin: string, token: string): string {
  return `${origin}/f/${token}`;
}

/**
 * Button snippet for a website. Not an iframe: the app forbids framing (X-Frame-Options: DENY, clickjacking
 * protection); allowing it for forms would be a separate security decision.
 */
export function linkSnippet(origin: string, token: string, name: string): string {
  const safe = name.replace(/[<>&"]/g, '');
  return `<a href="${publicFormUrl(origin, token)}" target="_blank" rel="noopener">${safe}</a>`;
}
