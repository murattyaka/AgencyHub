import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { PagedResult } from './api-models';
import { toHttpParams } from './resource-api';
import { CurrencyAmount, ProductUnit, QuoteTotals, VatBreakdown, calculateQuote } from './sales-api';
import { todayInZone } from '../region';

export type InvoiceKind = 'Sales' | 'Return';
export type InvoiceStatus = 'Draft' | 'Issued' | 'Cancelled';
export type AccountType = 'Cash' | 'Bank' | 'CreditCard' | 'Other';
export type PaymentKind = 'ClientCollection' | 'ClientRefund' | 'SupplierPayment' | 'Transfer';
export type PaymentStatus = 'Active' | 'Cancelled';
export type RateKind = 'ForexBuying' | 'ForexSelling';

export interface FinanceSettings {
  invoicePrefix: string;
  returnPrefix: string;
  receiptPrefix: string;
  paymentTermDays: number;
  rateKind: RateKind;
  invoiceNotes: string | null;
  clientRemindersEnabled?: boolean;
  teamDigestEnabled?: boolean;
}

export type BillingPeriod = 'Monthly' | 'Yearly';
export type SubscriptionStatus = 'Active' | 'Paused' | 'Ended';
export type ReminderStage = 'Upcoming' | 'Due' | 'Overdue7' | 'Overdue30';

export interface SubscriptionInput {
  clientId: string;
  title: string;
  period: BillingPeriod;
  currency: string | null;
  startDate: string;
  endDate: string | null;
  discountPercent: number | null;
  autoIssue: boolean;
  notes: string | null;
  lines: InvoiceLineInput[];
}

export interface Subscription extends SubscriptionInput {
  id: string;
  clientName: string | null;
  quoteId: string | null;
  currency: string;
  discountPercent: number;
  status: SubscriptionStatus;
  nextInvoiceDate: string | null;
  lastInvoicedPeriodStart: string | null;
  lastError: string | null;
  netPerPeriod: number;
  grossPerPeriod: number;
  invoices: LinkedDocument[];
}

export interface AutomationStatus {
  lastRunDate: string | null;
  lastRunAtUtc: string | null;
  lastSummary: string | null;
  clientRemindersEnabled: boolean;
  teamDigestEnabled: boolean;
}

export const periodLabels: Record<BillingPeriod, string> = { Monthly: 'Aylık', Yearly: 'Yıllık' };

export const subscriptionStatusLabels: Record<SubscriptionStatus, string> = { Active: 'Aktif', Paused: 'Duraklatıldı', Ended: 'Bitti' };

export const reminderStageLabels: Record<ReminderStage, string> = {
  Upcoming: 'Vade yaklaşıyor (3 gün)',
  Due: 'Vade geldi',
  Overdue7: '7+ gün gecikme',
  Overdue30: '30+ gün gecikme',
};

/** The server writes the run summary in English (log-friendly); the panel shows it in Turkish. */
export function automationSummaryLabel(summary: string | null): string {
  if (!summary) return '—';
  return summary
    .replace('digest: sent', 'ekip özeti: gönderildi')
    .replace('digest: no', 'ekip özeti: yok')
    .replace('subscriptions:', 'Abonelikler:')
    .replace(' drafts', ' taslak')
    .replace(' issued', ' kesildi')
    .replace(' errors', ' hata')
    .replace('reminders:', 'hatırlatmalar:')
    .replace(' sent', ' gönderildi')
    .replace(' failed', ' başarısız')
    .replace('CRM tasks:', 'CRM görevleri:');
}

export interface BillingInput {
  legalName: string;
  taxNumber: string | null;
  taxOffice: string | null;
  address: string | null;
  city: string | null;
  email: string | null;
  remindersDisabled?: boolean | null;
}

export interface Billing extends BillingInput {
  clientId: string;
  clientName: string | null;
  isSaved: boolean;
}

export interface InvoiceLineInput {
  productId: string | null;
  description: string;
  quantity: number;
  unit: ProductUnit;
  unitPrice: number;
  discountPercent: number | null;
  vatRate: number;
}

export interface InvoiceLine extends InvoiceLineInput {
  id: string;
  sortOrder: number;
  discountPercent: number;
  netAmount: number;
  discountedAmount: number;
  vatAmount: number;
}

export interface InvoiceInput {
  clientId: string;
  billing: BillingInput | null;
  currency: string | null;
  exchangeRate: number | null;
  issueDate: string | null;
  dueDate: string | null;
  discountPercent: number | null;
  notes: string | null;
  lines: InvoiceLineInput[];
}

export interface LinkedDocument {
  id: string;
  number: string | null;
  kind: string;
  date: string;
  amount: number;
  status: string;
}

export interface Invoice {
  id: string;
  kind: InvoiceKind;
  status: InvoiceStatus;
  number: string | null;
  clientId: string;
  clientName: string | null;
  quoteId: string | null;
  quoteNumber: string | null;
  originalInvoiceId: string | null;
  originalInvoiceNumber: string | null;
  billingName: string;
  taxNumber: string | null;
  taxOffice: string | null;
  billingAddress: string | null;
  billingCity: string | null;
  billingEmail: string | null;
  currency: string;
  exchangeRate: number;
  issueDate: string;
  dueDate: string;
  discountPercent: number;
  notes: string | null;
  subtotal: number;
  discountTotal: number;
  netTotal: number;
  vatTotal: number;
  grandTotal: number;
  grandTotalBase: number;
  paidAmount: number;
  returnedAmount: number;
  openAmount: number;
  isOverdue: boolean;
  vat: VatBreakdown[];
  lines: InvoiceLine[];
  payments: LinkedDocument[];
  returns: LinkedDocument[];
  agencyName: string | null;
  footerNotes: string | null;
  createdAtUtc: string;
  issuedAtUtc: string | null;
  cancelledAtUtc: string | null;
  cancelReason: string | null;
  subscriptionId: string | null;
  periodStart: string | null;
  periodEnd: string | null;
  reminders: { stage: ReminderStage; sentAtUtc: string; recipient: string }[] | null;
}

export interface InvoiceListItem {
  id: string;
  kind: InvoiceKind;
  status: InvoiceStatus;
  number: string | null;
  clientId: string;
  clientName: string | null;
  billingName: string;
  issueDate: string;
  dueDate: string;
  currency: string;
  netTotal: number;
  grandTotal: number;
  openAmount: number;
  isOverdue: boolean;
  daysOverdue: number;
  quoteId: string | null;
  originalInvoiceId: string | null;
  eDocumentStatus: EDocumentStatus | null;
  officialNumber: string | null;
}

export type EDocumentStatus = 'Queued' | 'Submitted' | 'Delivered' | 'Accepted' | 'Rejected' | 'Failed' | 'Cancelled';
export type EDocumentType = 'EInvoice' | 'EArchive';
export type EInvoiceProfile = 'Basic' | 'Commercial';

export interface EInvoiceSettings {
  provider: 'Simulator';
  isEnabled: boolean;
  username: string | null;
  hasSecret: boolean;
  senderAlias: string | null;
  sellerLegalName: string | null;
  sellerTaxNumber: string | null;
  sellerTaxOffice: string | null;
  sellerAddress: string | null;
  sellerDistrict: string | null;
  sellerCity: string | null;
  sellerEmail: string | null;
  sellerPhone: string | null;
  eInvoicePrefix: string;
  eArchivePrefix: string;
  defaultProfile: EInvoiceProfile;
  autoSendOnIssue: boolean;
  missing: string[];
}

export interface EInvoiceSettingsInput {
  provider: 'Simulator';
  isEnabled: boolean;
  username: string | null;
  /** Write-only: null keeps the stored secret. */
  secret: string | null;
  clearSecret: boolean;
  senderAlias: string | null;
  sellerLegalName: string;
  sellerTaxNumber: string;
  sellerTaxOffice: string;
  sellerAddress: string;
  sellerDistrict: string | null;
  sellerCity: string;
  sellerEmail: string | null;
  sellerPhone: string | null;
  eInvoicePrefix: string;
  eArchivePrefix: string;
  defaultProfile: EInvoiceProfile;
  autoSendOnIssue: boolean;
}

export interface EDocument {
  id: string;
  invoiceId: string;
  invoiceNumber: string | null;
  ettn: string;
  type: EDocumentType | null;
  profileId: string | null;
  officialNumber: string | null;
  status: EDocumentStatus;
  receiverAlias: string | null;
  attempts: number;
  nextAttemptAtUtc: string | null;
  lastError: string | null;
  submittedAtUtc: string | null;
  completedAtUtc: string | null;
  cancelRequestedAtUtc: string | null;
  createdAtUtc: string;
}

export const eDocumentStatusLabels: Record<EDocumentStatus, string> = {
  Queued: 'Gönderim sırasında',
  Submitted: "GİB'e iletildi",
  Delivered: 'Teslim edildi',
  Accepted: 'Alıcı kabul etti',
  Rejected: 'Reddedildi',
  Failed: 'Gönderilemedi',
  Cancelled: 'İptal edildi',
};

const MISSING_LABELS: Record<string, string> = {
  'e-document sending is disabled': 'gönderim kapalı',
  'integrator credentials': 'entegratör kullanıcı adı ve şifresi',
  'seller details (legal name, tax number, tax office, address, city)': 'satıcı bilgileri (unvan, VKN, vergi dairesi, adres, il)',
};

/** Server reports missing settings in English (API convention); the panel shows them in Turkish. */
export function missingLabel(item: string): string {
  return MISSING_LABELS[item] ?? item;
}

export const eDocumentTypeLabels: Record<EDocumentType, string> = {
  EInvoice: 'e-Fatura',
  EArchive: 'e-Arşiv',
};

export interface InvoiceQuery {
  page?: number;
  pageSize?: number;
  kind?: InvoiceKind | null;
  status?: InvoiceStatus | null;
  clientId?: string | null;
  quoteId?: string | null;
  openOnly?: boolean | null;
  overdueOnly?: boolean | null;
  from?: string | null;
  to?: string | null;
  search?: string | null;
}

export interface AccountInput {
  name: string;
  type: AccountType;
  currency: string | null;
  iban: string | null;
  openingBalance: number;
  isActive: boolean;
}

export interface Account extends AccountInput {
  id: string;
  currency: string;
  balance: number;
  hasTransactions: boolean;
}

export interface AccountTransaction {
  paymentId: string;
  date: string;
  kind: PaymentKind;
  number: string | null;
  counterparty: string;
  description: string | null;
  in: number;
  out: number;
  balance: number;
}

export interface SupplierInput {
  name: string;
  taxNumber: string | null;
  taxOffice: string | null;
  email: string | null;
  phone: string | null;
  address: string | null;
  notes: string | null;
  isActive: boolean;
}

export interface Supplier extends SupplierInput {
  id: string;
  balance: CurrencyAmount[];
}

export interface ExpenseCategory {
  id: string;
  name: string;
  isActive: boolean;
  expenseCount: number;
}

export interface ExpenseInput {
  categoryId: string;
  supplierId: string | null;
  description: string;
  documentNumber: string | null;
  expenseDate: string;
  dueDate: string | null;
  currency: string | null;
  exchangeRate: number | null;
  netAmount: number;
  vatRate: number;
  payFromAccountId: string | null;
  paidOn: string | null;
}

export interface Expense {
  id: string;
  categoryId: string;
  categoryName: string | null;
  supplierId: string | null;
  supplierName: string | null;
  description: string;
  documentNumber: string | null;
  expenseDate: string;
  dueDate: string | null;
  currency: string;
  exchangeRate: number;
  netAmount: number;
  vatRate: number;
  vatAmount: number;
  totalAmount: number;
  paidAmount: number;
  openAmount: number;
  isOverdue: boolean;
  payments: LinkedDocument[];
  createdAtUtc: string;
}

export interface AllocationInput {
  documentId: string;
  amount: number;
}

export interface PaymentInput {
  kind: PaymentKind;
  accountId: string;
  targetAccountId: string | null;
  clientId: string | null;
  supplierId: string | null;
  date: string | null;
  amount: number;
  exchangeRate: number | null;
  description: string | null;
  allocations: AllocationInput[];
}

export interface Payment {
  id: string;
  kind: PaymentKind;
  status: PaymentStatus;
  number: string | null;
  accountId: string;
  accountName: string | null;
  targetAccountId: string | null;
  targetAccountName: string | null;
  clientId: string | null;
  clientName: string | null;
  supplierId: string | null;
  supplierName: string | null;
  date: string;
  amount: number;
  currency: string;
  exchangeRate: number;
  amountBase: number;
  unallocatedAmount: number;
  description: string | null;
  allocations: { documentId: string; documentType: 'Invoice' | 'Expense'; number: string | null; description: string | null; amount: number }[];
  agencyName: string | null;
  createdAtUtc: string;
  cancelledAtUtc: string | null;
  cancelReason: string | null;
}

export interface PartyBalance {
  id: string;
  name: string;
  currency: string;
  debit: number;
  credit: number;
  balance: number;
  overdue: number;
}

export interface StatementLine {
  date: string;
  type: string;
  documentId: string;
  number: string | null;
  description: string | null;
  debit: number;
  credit: number;
  balance: number;
}

export interface Statement {
  partyId: string;
  partyName: string;
  partyType: 'Client' | 'Supplier';
  currencies: { currency: string; debit: number; credit: number; balance: number; lines: StatementLine[] }[];
}

export interface AgingRow {
  partyId: string;
  partyName: string;
  currency: string;
  current: number;
  days1To30: number;
  days31To60: number;
  days61To90: number;
  over90: number;
  total: number;
}

export interface Aging {
  type: 'receivable' | 'payable';
  asOf: string;
  totals: Omit<AgingRow, 'partyId' | 'partyName'>[];
  rows: AgingRow[];
}

export interface FinanceSummary {
  receivable: CurrencyAmount[];
  overdue: CurrencyAmount[];
  overdueInvoices: number;
  payable: CurrencyAmount[];
  invoicedThisMonth: CurrencyAmount[];
  collectedThisMonth: CurrencyAmount[];
  expensesThisMonth: CurrencyAmount[];
  draftInvoices: number;
  accounts: { id: string; name: string; type: AccountType; currency: string; balance: number }[];
}

export interface Rate {
  currency: string;
  bulletinDate: string;
  forexBuying: number;
  forexSelling: number;
  suggested: number;
}

@Injectable({ providedIn: 'root' })
export class FinanceApi {
  private readonly http = inject(HttpClient);
  private readonly base = '/api/v1/finance';

  settings(): Observable<FinanceSettings> {
    return this.http.get<FinanceSettings>(`${this.base}/settings`);
  }

  updateSettings(input: FinanceSettings): Observable<FinanceSettings> {
    return this.http.put<FinanceSettings>(`${this.base}/settings`, input);
  }

  summary(): Observable<FinanceSummary> {
    return this.http.get<FinanceSummary>(`${this.base}/summary`);
  }

  rates(date: string | null): Observable<Rate[]> {
    return this.http.get<Rate[]>(`${this.base}/rates`, { params: toHttpParams({ date }) });
  }

  aging(type: 'receivable' | 'payable'): Observable<Aging> {
    return this.http.get<Aging>(`${this.base}/aging`, { params: toHttpParams({ type }) });
  }

  exportExcel(from: string | null, to: string | null): Observable<Blob> {
    return this.http.get(`${this.base}/export`, { params: toHttpParams({ from, to }), responseType: 'blob' });
  }

  clientBalances(): Observable<PartyBalance[]> {
    return this.http.get<PartyBalance[]>(`${this.base}/clients/balances`);
  }

  clientStatement(clientId: string): Observable<Statement> {
    return this.http.get<Statement>(`${this.base}/clients/${clientId}/statement`);
  }

  billing(clientId: string): Observable<Billing> {
    return this.http.get<Billing>(`${this.base}/clients/${clientId}/billing`);
  }

  updateBilling(clientId: string, input: BillingInput): Observable<Billing> {
    return this.http.put<Billing>(`${this.base}/clients/${clientId}/billing`, input);
  }

  invoices(query: InvoiceQuery): Observable<PagedResult<InvoiceListItem>> {
    return this.http.get<PagedResult<InvoiceListItem>>(`${this.base}/invoices`, { params: toHttpParams(query) });
  }

  invoice(id: string): Observable<Invoice> {
    return this.http.get<Invoice>(`${this.base}/invoices/${id}`);
  }

  createInvoice(input: InvoiceInput): Observable<Invoice> {
    return this.http.post<Invoice>(`${this.base}/invoices`, input);
  }

  createFromQuote(quoteId: string): Observable<Invoice> {
    return this.http.post<Invoice>(`${this.base}/invoices/from-quote/${quoteId}`, {});
  }

  updateInvoice(id: string, input: InvoiceInput): Observable<Invoice> {
    return this.http.put<Invoice>(`${this.base}/invoices/${id}`, input);
  }

  deleteInvoice(id: string): Observable<void> {
    return this.http.delete<void>(`${this.base}/invoices/${id}`);
  }

  issue(id: string): Observable<Invoice> {
    return this.http.post<Invoice>(`${this.base}/invoices/${id}/issue`, {});
  }

  cancelInvoice(id: string, reason: string): Observable<Invoice> {
    return this.http.post<Invoice>(`${this.base}/invoices/${id}/cancel`, { reason });
  }

  createReturn(id: string): Observable<Invoice> {
    return this.http.post<Invoice>(`${this.base}/invoices/${id}/return`, {});
  }

  payments(query: { page?: number; pageSize?: number; kind?: PaymentKind | null; accountId?: string | null; clientId?: string | null; supplierId?: string | null; includeCancelled?: boolean | null; from?: string | null; to?: string | null }): Observable<PagedResult<Payment>> {
    return this.http.get<PagedResult<Payment>>(`${this.base}/payments`, { params: toHttpParams(query) });
  }

  payment(id: string): Observable<Payment> {
    return this.http.get<Payment>(`${this.base}/payments/${id}`);
  }

  createPayment(input: PaymentInput): Observable<Payment> {
    return this.http.post<Payment>(`${this.base}/payments`, input);
  }

  cancelPayment(id: string, reason: string): Observable<Payment> {
    return this.http.post<Payment>(`${this.base}/payments/${id}/cancel`, { reason });
  }

  accounts(includeInactive = false): Observable<Account[]> {
    return this.http.get<Account[]>(`${this.base}/accounts`, { params: toHttpParams({ includeInactive }) });
  }

  createAccount(input: AccountInput): Observable<Account> {
    return this.http.post<Account>(`${this.base}/accounts`, input);
  }

  updateAccount(id: string, input: AccountInput): Observable<Account> {
    return this.http.put<Account>(`${this.base}/accounts/${id}`, input);
  }

  deleteAccount(id: string): Observable<void> {
    return this.http.delete<void>(`${this.base}/accounts/${id}`);
  }

  accountTransactions(id: string): Observable<AccountTransaction[]> {
    return this.http.get<AccountTransaction[]>(`${this.base}/accounts/${id}/transactions`);
  }

  suppliers(includeInactive = false, search: string | null = null): Observable<Supplier[]> {
    return this.http.get<Supplier[]>(`${this.base}/suppliers`, { params: toHttpParams({ includeInactive, search }) });
  }

  createSupplier(input: SupplierInput): Observable<Supplier> {
    return this.http.post<Supplier>(`${this.base}/suppliers`, input);
  }

  updateSupplier(id: string, input: SupplierInput): Observable<Supplier> {
    return this.http.put<Supplier>(`${this.base}/suppliers/${id}`, input);
  }

  deleteSupplier(id: string): Observable<void> {
    return this.http.delete<void>(`${this.base}/suppliers/${id}`);
  }

  supplierStatement(id: string): Observable<Statement> {
    return this.http.get<Statement>(`${this.base}/suppliers/${id}/statement`);
  }

  categories(): Observable<ExpenseCategory[]> {
    return this.http.get<ExpenseCategory[]>(`${this.base}/expense-categories`);
  }

  createCategory(name: string): Observable<ExpenseCategory> {
    return this.http.post<ExpenseCategory>(`${this.base}/expense-categories`, { name, isActive: true });
  }

  updateCategory(id: string, name: string, isActive: boolean): Observable<ExpenseCategory> {
    return this.http.put<ExpenseCategory>(`${this.base}/expense-categories/${id}`, { name, isActive });
  }

  deleteCategory(id: string): Observable<void> {
    return this.http.delete<void>(`${this.base}/expense-categories/${id}`);
  }

  subscriptions(query: { status?: SubscriptionStatus | null; clientId?: string | null } = {}): Observable<Subscription[]> {
    return this.http.get<Subscription[]>(`${this.base}/subscriptions`, { params: toHttpParams(query) });
  }

  subscription(id: string): Observable<Subscription> {
    return this.http.get<Subscription>(`${this.base}/subscriptions/${id}`);
  }

  createSubscription(input: SubscriptionInput): Observable<Subscription> {
    return this.http.post<Subscription>(`${this.base}/subscriptions`, input);
  }

  updateSubscription(id: string, input: SubscriptionInput): Observable<Subscription> {
    return this.http.put<Subscription>(`${this.base}/subscriptions/${id}`, input);
  }

  subscriptionsFromQuote(quoteId: string, startDate: string, autoIssue: boolean): Observable<Subscription[]> {
    return this.http.post<Subscription[]>(`${this.base}/subscriptions/from-quote/${quoteId}`, { startDate, autoIssue });
  }

  subscriptionAction(id: string, action: 'pause' | 'resume'): Observable<Subscription> {
    return this.http.post<Subscription>(`${this.base}/subscriptions/${id}/${action}`, {});
  }

  endSubscription(id: string, lastDay: string): Observable<Subscription> {
    return this.http.post<Subscription>(`${this.base}/subscriptions/${id}/end`, { lastDay });
  }

  invoiceSubscriptionNow(id: string): Observable<Invoice> {
    return this.http.post<Invoice>(`${this.base}/subscriptions/${id}/invoice-now`, {});
  }

  deleteSubscription(id: string): Observable<void> {
    return this.http.delete<void>(`${this.base}/subscriptions/${id}`);
  }

  automation(): Observable<AutomationStatus> {
    return this.http.get<AutomationStatus>(`${this.base}/automation`);
  }

  runAutomation(): Observable<AutomationStatus> {
    return this.http.post<AutomationStatus>(`${this.base}/automation/run`, {});
  }

  eInvoiceSettings(): Observable<EInvoiceSettings> {
    return this.http.get<EInvoiceSettings>(`${this.base}/e-invoice/settings`);
  }

  updateEInvoiceSettings(input: EInvoiceSettingsInput): Observable<EInvoiceSettings> {
    return this.http.put<EInvoiceSettings>(`${this.base}/e-invoice/settings`, input);
  }

  /** Null (204) when the invoice has no e-document yet. */
  eDocument(invoiceId: string): Observable<EDocument | null> {
    return this.http.get<EDocument | null>(`${this.base}/invoices/${invoiceId}/e-document`);
  }

  queueEDocument(invoiceId: string): Observable<EDocument> {
    return this.http.post<EDocument>(`${this.base}/invoices/${invoiceId}/e-document`, {});
  }

  cancelEDocument(invoiceId: string): Observable<EDocument> {
    return this.http.post<EDocument>(`${this.base}/invoices/${invoiceId}/e-document/cancel`, {});
  }

  eDocumentXml(invoiceId: string): Observable<Blob> {
    return this.http.get(`${this.base}/invoices/${invoiceId}/e-document/xml`, { responseType: 'blob' });
  }

  expenses(query: { page?: number; pageSize?: number; categoryId?: string | null; supplierId?: string | null; openOnly?: boolean | null; from?: string | null; to?: string | null; search?: string | null }): Observable<PagedResult<Expense>> {
    return this.http.get<PagedResult<Expense>>(`${this.base}/expenses`, { params: toHttpParams(query) });
  }

  createExpense(input: ExpenseInput): Observable<Expense> {
    return this.http.post<Expense>(`${this.base}/expenses`, input);
  }

  updateExpense(id: string, input: ExpenseInput): Observable<Expense> {
    return this.http.put<Expense>(`${this.base}/expenses/${id}`, input);
  }

  deleteExpense(id: string): Observable<void> {
    return this.http.delete<void>(`${this.base}/expenses/${id}`);
  }
}

export const invoiceStatusLabels: Record<InvoiceStatus, string> = {
  Draft: 'Taslak',
  Issued: 'Kesildi',
  Cancelled: 'İptal',
};

export const accountTypeLabels: Record<AccountType, string> = {
  Cash: 'Kasa',
  Bank: 'Banka',
  CreditCard: 'Kredi kartı',
  Other: 'Diğer',
};

export const paymentKindLabels: Record<PaymentKind, string> = {
  ClientCollection: 'Tahsilat',
  ClientRefund: 'Müşteriye iade',
  SupplierPayment: 'Ödeme',
  Transfer: 'Virman',
};

export const CURRENCIES = ['TRY', 'USD', 'EUR', 'GBP', 'CHF'] as const;

/** Invoice totals use exactly the quote rules (line discount → general discount → VAT per line). */
export function calculateInvoice(lines: InvoiceLineInput[], generalDiscountPercent: number): QuoteTotals {
  return calculateQuote(lines.map((l) => ({ ...l, recurrence: 'None' as const })), generalDiscountPercent);
}

/** Spreads an amount over open invoices, oldest due date first (the user can still edit each amount). */
export function autoAllocate(amount: number, open: { id: string; dueDate: string; openAmount: number }[]): AllocationInput[] {
  let left = Math.round(amount * 100);
  const result: AllocationInput[] = [];
  for (const doc of [...open].sort((a, b) => a.dueDate.localeCompare(b.dueDate))) {
    if (left <= 0) break;
    const take = Math.min(left, Math.round(doc.openAmount * 100));
    if (take > 0) {
      result.push({ documentId: doc.id, amount: take / 100 });
      left -= take;
    }
  }
  return result;
}

const amountFormatters = new Map<string, Intl.NumberFormat>();

/** Accounting format with kuruş: "1.234,50 ₺". */
export function formatAmount(amount: number, currency: string): string {
  let formatter = amountFormatters.get(currency);
  if (!formatter) {
    try {
      formatter = new Intl.NumberFormat('tr-TR', { style: 'currency', currency, minimumFractionDigits: 2, maximumFractionDigits: 2 });
    } catch {
      formatter = new Intl.NumberFormat('tr-TR', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
    }
    amountFormatters.set(currency, formatter);
  }
  return formatter.format(amount);
}

/** A fully collected sales invoice reads "Ödendi"; everything else shows its document status. */
export function isInvoicePaid(i: Pick<InvoiceListItem, 'kind' | 'status' | 'openAmount'>): boolean {
  return i.kind === 'Sales' && i.status === 'Issued' && i.openAmount === 0;
}

export function invoiceStatusText(i: Pick<InvoiceListItem, 'kind' | 'status' | 'openAmount'>): string {
  return isInvoicePaid(i) ? 'Ödendi' : invoiceStatusLabels[i.status];
}

export function formatAmounts(totals: CurrencyAmount[]): string {
  return totals.length === 0 ? '—' : totals.map((t) => formatAmount(t.amount, t.currency)).join(' + ');
}

/** Today in the agency's time zone as yyyy-MM-dd (business dates follow it on the server too; Türkiye by default). */
export function todayIso(): string {
  return todayInZone();
}

/** Saves a downloaded blob under a file name (Excel export). */
export function saveBlob(blob: Blob, fileName: string): void {
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = fileName;
  a.click();
  URL.revokeObjectURL(url);
}
