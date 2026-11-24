import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { PagedResult } from './api-models';
import { toHttpParams } from './resource-api';

export type LeadSource = 'Website' | 'Referral' | 'Phone' | 'Email' | 'SocialMedia' | 'Event' | 'Other';
export type LeadStatus = 'New' | 'Contacted' | 'Qualified' | 'Converted' | 'Lost';
export type OpenLeadStatus = Extract<LeadStatus, 'New' | 'Contacted' | 'Qualified'>;
export type OpportunityStage = 'Discovery' | 'NeedsAnalysis' | 'Proposal' | 'Negotiation' | 'Won' | 'Lost';
export type ActivityType = 'Call' | 'Meeting' | 'Email' | 'Note' | 'Task';
export type ActivityView = 'open' | 'overdue' | 'today' | 'upcoming' | 'log';

export interface MoneyTotal {
  currency: string;
  amount: number;
}

export interface Lead {
  id: string;
  name: string;
  company: string | null;
  email: string | null;
  phone: string | null;
  source: LeadSource;
  status: LeadStatus;
  ownerUserId: string | null;
  ownerName: string | null;
  estimatedValue: number | null;
  notes: string | null;
  lostReason: string | null;
  convertedClientId: string | null;
  convertedOpportunityId: string | null;
  createdAtUtc: string;
  closedAtUtc: string | null;
}

export interface LeadInput {
  name: string;
  company: string | null;
  email: string | null;
  phone: string | null;
  source: LeadSource;
  status: OpenLeadStatus;
  ownerUserId: string | null;
  estimatedValue: number | null;
  notes: string | null;
}

export interface ConvertLeadInput {
  existingClientId: string | null;
  createOpportunity: boolean;
  opportunityTitle: string | null;
  amount: number | null;
}

export interface ConvertLeadResult {
  clientId: string;
  opportunityId: string | null;
  contactId: string | null;
}

export interface CrmOpportunity {
  id: string;
  clientId: string;
  clientName: string | null;
  title: string;
  stage: OpportunityStage;
  amount: number;
  currency: string;
  probability: number;
  weightedAmount: number;
  expectedCloseDate: string | null;
  isOverdue: boolean;
  ownerUserId: string | null;
  ownerName: string | null;
  notes: string | null;
  lostReason: string | null;
  sourceLeadId: string | null;
  createdAtUtc: string;
  closedAtUtc: string | null;
}

export interface OpportunityInput {
  clientId: string;
  title: string;
  amount: number;
  currency: string | null;
  ownerUserId: string | null;
  expectedCloseDate: string | null;
  notes: string | null;
  probability: number | null;
}

export interface PipelineStage {
  stage: OpportunityStage;
  count: number;
  amount: MoneyTotal[];
  weighted: MoneyTotal[];
  items: CrmOpportunity[];
}

export interface Pipeline {
  stages: PipelineStage[];
  openAmount: MoneyTotal[];
  weightedAmount: MoneyTotal[];
  wonThisMonth: number;
  wonAmountThisMonth: MoneyTotal[];
  lostThisMonth: number;
  winRatePercent: number | null;
}

export interface Activity {
  id: string;
  type: ActivityType;
  subject: string;
  body: string | null;
  dueAtUtc: string | null;
  completedAtUtc: string | null;
  isOverdue: boolean;
  ownerUserId: string | null;
  ownerName: string | null;
  leadId: string | null;
  leadName: string | null;
  opportunityId: string | null;
  opportunityTitle: string | null;
  clientId: string | null;
  clientName: string | null;
  contactId: string | null;
  contactName: string | null;
  createdAtUtc: string;
}

export interface ActivityInput {
  type: ActivityType;
  subject: string;
  body: string | null;
  dueAtUtc: string | null;
  completed: boolean;
  ownerUserId: string | null;
  leadId: string | null;
  opportunityId: string | null;
  clientId: string | null;
  contactId: string | null;
}

export interface Contact {
  id: string;
  clientId: string;
  fullName: string;
  title: string | null;
  email: string | null;
  phone: string | null;
  isPrimary: boolean;
  notes: string | null;
}

export type ContactInput = Omit<Contact, 'id'>;

export interface CrmSummary {
  openLeads: number;
  newLeadsThisMonth: number;
  openOpportunities: number;
  pipelineAmount: MoneyTotal[];
  weightedAmount: MoneyTotal[];
  wonThisMonth: number;
  wonAmountThisMonth: MoneyTotal[];
  overdueActivities: number;
  todayActivities: number;
  myOpenActivities: number;
}

export interface ClientWebsiteInfo {
  id: string;
  name: string;
  url: string;
  openActions: number;
  criticalOrHighActions: number;
}

export interface ClientProjectInfo {
  id: string;
  name: string;
  status: string;
  websites: ClientWebsiteInfo[];
}

export interface ClientOverview {
  id: string;
  name: string;
  contactName: string | null;
  contactEmail: string | null;
  notes: string | null;
  isActive: boolean;
  createdAtUtc: string;
  contacts: Contact[];
  opportunities: CrmOpportunity[];
  recentActivities: Activity[];
  openActivities: Activity[];
  projects: ClientProjectInfo[];
  openPipeline: MoneyTotal[];
  wonTotal: MoneyTotal[];
}

export interface AssignableUser {
  userId: string;
  displayName: string;
}

export interface LeadQuery {
  page?: number;
  pageSize?: number;
  status?: LeadStatus | null;
  ownerId?: string | null;
  includeClosed?: boolean | null;
  search?: string | null;
}

export interface ActivityQuery {
  page?: number;
  pageSize?: number;
  view?: ActivityView | null;
  leadId?: string | null;
  opportunityId?: string | null;
  clientId?: string | null;
  mine?: boolean | null;
}

@Injectable({ providedIn: 'root' })
export class CrmApi {
  private readonly http = inject(HttpClient);
  private readonly base = '/api/v1/crm';

  summary(): Observable<CrmSummary> {
    return this.http.get<CrmSummary>(`${this.base}/summary`);
  }

  users(): Observable<AssignableUser[]> {
    return this.http.get<AssignableUser[]>(`${this.base}/users`);
  }

  clientOverview(clientId: string): Observable<ClientOverview> {
    return this.http.get<ClientOverview>(`${this.base}/clients/${clientId}/overview`);
  }

  // Leads
  leads(query: LeadQuery): Observable<PagedResult<Lead>> {
    return this.http.get<PagedResult<Lead>>(`${this.base}/leads`, { params: toHttpParams(query) });
  }

  createLead(input: LeadInput): Observable<Lead> {
    return this.http.post<Lead>(`${this.base}/leads`, input);
  }

  updateLead(id: string, input: LeadInput): Observable<Lead> {
    return this.http.put<Lead>(`${this.base}/leads/${id}`, input);
  }

  convertLead(id: string, input: ConvertLeadInput): Observable<ConvertLeadResult> {
    return this.http.post<ConvertLeadResult>(`${this.base}/leads/${id}/convert`, input);
  }

  loseLead(id: string, reason: string): Observable<Lead> {
    return this.http.post<Lead>(`${this.base}/leads/${id}/lose`, { reason });
  }

  reopenLead(id: string): Observable<Lead> {
    return this.http.post<Lead>(`${this.base}/leads/${id}/reopen`, {});
  }

  deleteLead(id: string): Observable<void> {
    return this.http.delete<void>(`${this.base}/leads/${id}`);
  }

  // Opportunities
  pipeline(ownerId: string | null): Observable<Pipeline> {
    return this.http.get<Pipeline>(`${this.base}/pipeline`, { params: toHttpParams({ ownerId }) });
  }

  opportunities(query: { clientId?: string | null; includeClosed?: boolean | null; page?: number; pageSize?: number }): Observable<PagedResult<CrmOpportunity>> {
    return this.http.get<PagedResult<CrmOpportunity>>(`${this.base}/opportunities`, { params: toHttpParams(query) });
  }

  createOpportunity(input: OpportunityInput): Observable<CrmOpportunity> {
    return this.http.post<CrmOpportunity>(`${this.base}/opportunities`, input);
  }

  updateOpportunity(id: string, input: OpportunityInput): Observable<CrmOpportunity> {
    return this.http.put<CrmOpportunity>(`${this.base}/opportunities/${id}`, input);
  }

  moveStage(id: string, stage: OpportunityStage, lostReason: string | null = null): Observable<CrmOpportunity> {
    return this.http.post<CrmOpportunity>(`${this.base}/opportunities/${id}/stage`, { stage, lostReason });
  }

  deleteOpportunity(id: string): Observable<void> {
    return this.http.delete<void>(`${this.base}/opportunities/${id}`);
  }

  // Activities
  activities(query: ActivityQuery): Observable<PagedResult<Activity>> {
    return this.http.get<PagedResult<Activity>>(`${this.base}/activities`, { params: toHttpParams(query) });
  }

  createActivity(input: ActivityInput): Observable<Activity> {
    return this.http.post<Activity>(`${this.base}/activities`, input);
  }

  updateActivity(id: string, input: ActivityInput): Observable<Activity> {
    return this.http.put<Activity>(`${this.base}/activities/${id}`, input);
  }

  completeActivity(id: string): Observable<Activity> {
    return this.http.post<Activity>(`${this.base}/activities/${id}/complete`, {});
  }

  deleteActivity(id: string): Observable<void> {
    return this.http.delete<void>(`${this.base}/activities/${id}`);
  }

  // Contacts
  contacts(clientId: string): Observable<Contact[]> {
    return this.http.get<Contact[]>(`${this.base}/clients/${clientId}/contacts`);
  }

  createContact(input: ContactInput): Observable<Contact> {
    return this.http.post<Contact>(`${this.base}/contacts`, input);
  }

  updateContact(id: string, input: ContactInput): Observable<Contact> {
    return this.http.put<Contact>(`${this.base}/contacts/${id}`, input);
  }

  deleteContact(id: string): Observable<void> {
    return this.http.delete<void>(`${this.base}/contacts/${id}`);
  }
}

export const leadSourceLabels: Record<LeadSource, string> = {
  Website: 'Web sitesi',
  Referral: 'Referans',
  Phone: 'Telefon',
  Email: 'E-posta',
  SocialMedia: 'Sosyal medya',
  Event: 'Etkinlik',
  Other: 'Diğer',
};

export const leadStatusLabels: Record<LeadStatus, string> = {
  New: 'Yeni',
  Contacted: 'İletişime geçildi',
  Qualified: 'Nitelikli',
  Converted: 'Müşteriye dönüştü',
  Lost: 'Kaybedildi',
};

export const openLeadStatusLabels: Record<OpenLeadStatus, string> = {
  New: leadStatusLabels.New,
  Contacted: leadStatusLabels.Contacted,
  Qualified: leadStatusLabels.Qualified,
};

export const stageLabels: Record<OpportunityStage, string> = {
  Discovery: 'İlk görüşme',
  NeedsAnalysis: 'İhtiyaç analizi',
  Proposal: 'Teklif',
  Negotiation: 'Pazarlık',
  Won: 'Kazanıldı',
  Lost: 'Kaybedildi',
};

export const OPEN_STAGES: OpportunityStage[] = ['Discovery', 'NeedsAnalysis', 'Proposal', 'Negotiation'];

export const activityTypeLabels: Record<ActivityType, string> = {
  Call: 'Arama',
  Meeting: 'Toplantı',
  Email: 'E-posta',
  Note: 'Not',
  Task: 'Hatırlatma',
};

const moneyFormatters = new Map<string, Intl.NumberFormat>();

/** "₺120.000" style amount; unknown currency codes fall back to "1.000 XYZ". */
export function formatMoney(amount: number, currency: string): string {
  let formatter = moneyFormatters.get(currency);
  if (!formatter) {
    try {
      formatter = new Intl.NumberFormat('tr-TR', { style: 'currency', currency, maximumFractionDigits: 0 });
    } catch {
      formatter = new Intl.NumberFormat('tr-TR', { maximumFractionDigits: 0 });
    }
    moneyFormatters.set(currency, formatter);
  }
  const text = formatter.format(amount);
  return formatter.resolvedOptions().style === 'currency' ? text : `${text} ${currency}`;
}

/** Per-currency totals joined for display ("₺10.000 + $500"); amounts are never summed across currencies. */
export function formatTotals(totals: MoneyTotal[]): string {
  return totals.length === 0 ? '—' : totals.map((t) => formatMoney(t.amount, t.currency)).join(' + ');
}

/** Local "yyyy-MM-ddTHH:mm" (datetime-local input) → ISO UTC string, or null. */
export function localInputToUtc(value: string | null | undefined): string | null {
  if (!value) {
    return null;
  }
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? null : date.toISOString();
}

/** ISO UTC string → local "yyyy-MM-ddTHH:mm" for a datetime-local input. */
export function utcToLocalInput(value: string | null | undefined): string | null {
  if (!value) {
    return null;
  }
  const d = new Date(value);
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`;
}
