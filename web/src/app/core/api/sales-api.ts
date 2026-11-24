import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { PagedResult } from './api-models';
import { toHttpParams } from './resource-api';

export type ProductUnit = 'Piece' | 'Hour' | 'Day' | 'Month' | 'Year' | 'Package' | 'Project';
export type Recurrence = 'None' | 'Monthly' | 'Yearly';
export type QuoteStatus = 'Draft' | 'Sent' | 'Accepted' | 'Rejected' | 'Superseded';

export const VAT_RATES = [20, 10, 1, 0] as const;

export interface Product {
  id: string;
  name: string;
  code: string | null;
  description: string | null;
  unit: ProductUnit;
  unitPrice: number;
  currency: string;
  vatRate: number;
  recurrence: Recurrence;
  isActive: boolean;
}

export type ProductInput = Omit<Product, 'id'>;

export interface QuoteLineInput {
  productId: string | null;
  description: string;
  quantity: number;
  unit: ProductUnit;
  unitPrice: number;
  discountPercent: number | null;
  vatRate: number;
  recurrence: Recurrence;
}

export interface QuoteLine extends QuoteLineInput {
  id: string;
  sortOrder: number;
  discountPercent: number;
  netAmount: number;
  discountedAmount: number;
  vatAmount: number;
}

export interface QuoteInput {
  clientId: string;
  opportunityId: string | null;
  title: string;
  recipientName: string | null;
  recipientEmail: string | null;
  currency: string | null;
  issueDate: string | null;
  validUntil: string | null;
  discountPercent: number | null;
  notes: string | null;
  terms: string | null;
  lines: QuoteLineInput[];
}

export interface VatBreakdown {
  rate: number;
  base: number;
  vat: number;
}

export interface QuoteRevision {
  id: string;
  displayNumber: string;
  status: QuoteStatus;
  createdAtUtc: string;
}

export interface Quote {
  id: string;
  number: string;
  revision: number;
  displayNumber: string;
  clientId: string;
  clientName: string | null;
  opportunityId: string | null;
  opportunityTitle: string | null;
  title: string;
  recipientName: string | null;
  recipientEmail: string | null;
  currency: string;
  issueDate: string;
  validUntil: string;
  discountPercent: number;
  notes: string | null;
  terms: string | null;
  status: QuoteStatus;
  isExpired: boolean;
  subtotal: number;
  discountTotal: number;
  netTotal: number;
  vatTotal: number;
  grandTotal: number;
  vat: VatBreakdown[];
  recurringMonthlyNet: number;
  recurringYearlyNet: number;
  lines: QuoteLine[];
  revisions: QuoteRevision[];
  agencyName: string | null;
  createdAtUtc: string;
  sentAtUtc: string | null;
  decidedAtUtc: string | null;
  decisionNote: string | null;
}

export interface QuoteListItem {
  id: string;
  number: string;
  revision: number;
  displayNumber: string;
  title: string;
  clientId: string;
  clientName: string | null;
  opportunityId: string | null;
  status: QuoteStatus;
  isExpired: boolean;
  issueDate: string;
  validUntil: string;
  currency: string;
  netTotal: number;
  grandTotal: number;
  createdAtUtc: string;
  sentAtUtc: string | null;
  decidedAtUtc: string | null;
}

export interface SendQuoteResult {
  quote: Quote;
  emailSent: boolean;
  emailError: string | null;
}

export interface CurrencyAmount {
  currency: string;
  amount: number;
}

export interface SalesSummary {
  drafts: number;
  open: number;
  openNet: CurrencyAmount[];
  expiringSoon: number;
  expired: number;
  acceptedThisMonth: number;
  acceptedNetThisMonth: CurrencyAmount[];
  rejectedThisMonth: number;
}

export interface SalesSettings {
  quotePrefix: string;
  validityDays: number;
  defaultTerms: string | null;
}

export interface QuoteQuery {
  page?: number;
  pageSize?: number;
  status?: QuoteStatus | null;
  clientId?: string | null;
  opportunityId?: string | null;
  includeSuperseded?: boolean | null;
  search?: string | null;
}

@Injectable({ providedIn: 'root' })
export class SalesApi {
  private readonly http = inject(HttpClient);
  private readonly base = '/api/v1/sales';

  settings(): Observable<SalesSettings> {
    return this.http.get<SalesSettings>(`${this.base}/settings`);
  }

  updateSettings(input: SalesSettings): Observable<SalesSettings> {
    return this.http.put<SalesSettings>(`${this.base}/settings`, input);
  }

  summary(): Observable<SalesSummary> {
    return this.http.get<SalesSummary>(`${this.base}/summary`);
  }

  products(query: { page?: number; pageSize?: number; search?: string | null; includeInactive?: boolean | null }): Observable<PagedResult<Product>> {
    return this.http.get<PagedResult<Product>>(`${this.base}/products`, { params: toHttpParams(query) });
  }

  createProduct(input: ProductInput): Observable<Product> {
    return this.http.post<Product>(`${this.base}/products`, input);
  }

  updateProduct(id: string, input: ProductInput): Observable<Product> {
    return this.http.put<Product>(`${this.base}/products/${id}`, input);
  }

  deleteProduct(id: string): Observable<void> {
    return this.http.delete<void>(`${this.base}/products/${id}`);
  }

  quotes(query: QuoteQuery): Observable<PagedResult<QuoteListItem>> {
    return this.http.get<PagedResult<QuoteListItem>>(`${this.base}/quotes`, { params: toHttpParams(query) });
  }

  quote(id: string): Observable<Quote> {
    return this.http.get<Quote>(`${this.base}/quotes/${id}`);
  }

  createQuote(input: QuoteInput): Observable<Quote> {
    return this.http.post<Quote>(`${this.base}/quotes`, input);
  }

  updateQuote(id: string, input: QuoteInput): Observable<Quote> {
    return this.http.put<Quote>(`${this.base}/quotes/${id}`, input);
  }

  send(id: string, sendEmail: boolean, to: string | null, message: string | null): Observable<SendQuoteResult> {
    return this.http.post<SendQuoteResult>(`${this.base}/quotes/${id}/send`, { sendEmail, to, message });
  }

  accept(id: string, note: string | null): Observable<Quote> {
    return this.http.post<Quote>(`${this.base}/quotes/${id}/accept`, { note });
  }

  reject(id: string, reason: string): Observable<Quote> {
    return this.http.post<Quote>(`${this.base}/quotes/${id}/reject`, { reason });
  }

  revise(id: string): Observable<Quote> {
    return this.http.post<Quote>(`${this.base}/quotes/${id}/revise`, {});
  }

  deleteQuote(id: string): Observable<void> {
    return this.http.delete<void>(`${this.base}/quotes/${id}`);
  }
}

export const unitLabels: Record<ProductUnit, string> = {
  Piece: 'Adet',
  Hour: 'Saat',
  Day: 'Gün',
  Month: 'Ay',
  Year: 'Yıl',
  Package: 'Paket',
  Project: 'Proje',
};

export const recurrenceLabels: Record<Recurrence, string> = {
  None: 'Tek seferlik',
  Monthly: 'Aylık',
  Yearly: 'Yıllık',
};

export const quoteStatusLabels: Record<QuoteStatus, string> = {
  Draft: 'Taslak',
  Sent: 'Gönderildi',
  Accepted: 'Kabul edildi',
  Rejected: 'Reddedildi',
  Superseded: 'Revize edildi',
};

/** Same rule as the server: half away from zero, 2 decimals (avoids binary float drift via a scaled integer). */
export function roundMoney(value: number): number {
  const scaled = Math.abs(value) * 100;
  const rounded = Math.round(Number(scaled.toPrecision(15))) / 100;
  return value < 0 ? -rounded : rounded;
}

export interface QuoteTotals {
  lines: { net: number; discounted: number; vat: number }[];
  subtotal: number;
  discountTotal: number;
  netTotal: number;
  vat: VatBreakdown[];
  vatTotal: number;
  grandTotal: number;
  recurringMonthly: number;
  recurringYearly: number;
}

/** Live preview of the totals while editing; the server recalculates with the same rules on save. */
export function calculateQuote(lines: QuoteLineInput[], generalDiscountPercent: number): QuoteTotals {
  const g = Math.min(Math.max(generalDiscountPercent || 0, 0), 100);
  const byRate = new Map<number, VatBreakdown>();
  let subtotal = 0;
  let discounted = 0;
  let vatTotal = 0;
  let monthly = 0;
  let yearly = 0;
  const computed = lines.map((line) => {
    const price = roundMoney(line.unitPrice || 0);
    const d = Math.min(Math.max(line.discountPercent || 0, 0), 100);
    const net = roundMoney((line.quantity || 0) * price * (1 - d / 100));
    const after = roundMoney(net * (1 - g / 100));
    const vat = roundMoney((after * line.vatRate) / 100);
    subtotal += net;
    discounted += after;
    vatTotal += vat;
    if (line.recurrence === 'Monthly') monthly += after;
    if (line.recurrence === 'Yearly') yearly += after;
    const entry = byRate.get(line.vatRate) ?? { rate: line.vatRate, base: 0, vat: 0 };
    entry.base = roundMoney(entry.base + after);
    entry.vat = roundMoney(entry.vat + vat);
    byRate.set(line.vatRate, entry);
    return { net, discounted: after, vat };
  });

  subtotal = roundMoney(subtotal);
  const netTotal = roundMoney(discounted);
  vatTotal = roundMoney(vatTotal);
  return {
    lines: computed,
    subtotal,
    discountTotal: roundMoney(subtotal - netTotal),
    netTotal,
    vat: [...byRate.values()].sort((a, b) => a.rate - b.rate),
    vatTotal,
    grandTotal: roundMoney(netTotal + vatTotal),
    recurringMonthly: roundMoney(monthly),
    recurringYearly: roundMoney(yearly),
  };
}
