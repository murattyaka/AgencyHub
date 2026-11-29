// Mirrors the backend DTOs (see API_DOCUMENTATION.md). Enums travel as strings.

export type AgencyRole = 'Owner' | 'Admin' | 'Member' | 'Viewer';
export type ClientStatus = 'Active' | 'Archived';
export type ProjectStatus = 'Active' | 'Completed' | 'Archived';
export type WebsiteStatus = 'Active' | 'Paused';

export interface AuthResponse {
  accessToken: string;
  tokenType: string;
  expiresAtUtc: string;
  agencyId: string;
  role: AgencyRole;
}

/** Password step succeeded but the account has two-factor authentication enabled. */
export interface MfaChallengeResponse {
  mfaRequired: true;
  mfaToken: string;
  expiresAtUtc: string;
}

export interface MfaStatus {
  enabled: boolean;
  recoveryCodesRemaining: number;
}

export interface MfaSetup {
  secret: string;
  otpauthUri: string;
}

export interface RecoveryCodes {
  recoveryCodes: string[];
}

export interface Member {
  userId: string;
  email: string;
  displayName: string;
  role: AgencyRole;
  isActive: boolean;
  mfaEnabled: boolean;
  joinedAtUtc: string;
  isCurrentUser: boolean;
}

export interface Invitation {
  id: string;
  email: string;
  role: AgencyRole;
  createdAtUtc: string;
  expiresAtUtc: string;
}

export interface InvitationPreview {
  agencyName: string;
  email: string;
  role: AgencyRole;
  hasAccount: boolean;
  expiresAtUtc: string;
}

export interface CurrentUser {
  userId: string;
  email: string;
  displayName: string;
  agencyId: string;
  role: AgencyRole;
}

export interface RegisterAgencyRequest {
  agencyName: string;
  ownerEmail: string;
  ownerDisplayName: string;
  ownerPassword: string;
}

export interface Agency {
  id: string;
  name: string;
  status: string;
  createdAtUtc: string;
}

export interface PagedResult<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
}

export interface PageQuery {
  page?: number;
  pageSize?: number;
  search?: string | null;
}

export interface Client {
  id: string;
  name: string;
  contactName: string | null;
  contactEmail: string | null;
  notes: string | null;
  status: ClientStatus;
  createdAtUtc: string;
  updatedAtUtc: string | null;
}

export interface ClientInput {
  name: string;
  contactName: string | null;
  contactEmail: string | null;
  notes: string | null;
}

export interface ClientQuery extends PageQuery {
  status?: ClientStatus | null;
  /** Custom field filter (both needed): the field key and the wanted value. */
  fieldKey?: string | null;
  fieldValue?: string | null;
}

export interface Project {
  id: string;
  clientId: string;
  name: string;
  description: string | null;
  status: ProjectStatus;
  createdAtUtc: string;
  updatedAtUtc: string | null;
}

export interface ProjectCreate {
  clientId: string;
  name: string;
  description: string | null;
}

export interface ProjectUpdate {
  name: string;
  description: string | null;
  status: ProjectStatus;
}

export interface ProjectQuery extends PageQuery {
  clientId?: string | null;
  status?: ProjectStatus | null;
  fieldKey?: string | null;
  fieldValue?: string | null;
}

export interface Website {
  id: string;
  projectId: string;
  name: string;
  url: string;
  host: string;
  status: WebsiteStatus;
  createdAtUtc: string;
  updatedAtUtc: string | null;
}

export interface WebsiteCreate {
  projectId: string;
  url: string;
  name: string | null;
}

export interface WebsiteUpdate {
  url: string;
  name: string | null;
  status: WebsiteStatus;
}

// ---- Monitoring ----------------------------------------------------------------------

export type SiteState = 'Unknown' | 'Up' | 'Down';
export type CheckFailure =
  | 'None'
  | 'DnsFailure'
  | 'BlockedAddress'
  | 'ConnectionRefused'
  | 'Unreachable'
  | 'Timeout'
  | 'TlsError'
  | 'TooManyRedirects'
  | 'RedirectBlocked'
  | 'ProtocolError'
  | 'HttpError';

export interface MonitoringOverview {
  monitoredSites: number;
  up: number;
  down: number;
  unknown: number;
  uptime30dPercent: number | null;
  averageResponseMs24h: number | null;
  openIncidents: number;
  sslExpiringWithin30Days: number;
  sslInvalid: number;
  lastCheckedAtUtc: string | null;
}

export interface OpenIncident {
  id: string;
  startedAtUtc: string;
  cause: string;
  recommendation: string;
}

export interface MonitoredSite {
  websiteId: string;
  name: string;
  url: string;
  host: string;
  isEnabled: boolean;
  state: SiteState;
  lastCheckedAtUtc: string | null;
  nextCheckAtUtc: string;
  lastHttpStatus: number | null;
  lastResponseTimeMs: number | null;
  lastFailure: CheckFailure;
  uptime24hPercent: number | null;
  uptime30dPercent: number | null;
  sslNotAfterUtc: string | null;
  sslDaysRemaining: number | null;
  sslValid: boolean | null;
  sslIssuer: string | null;
  sslProtocol: string | null;
  openIncident: OpenIncident | null;
}

export interface CheckPoint {
  at: string;
  responseTimeMs: number | null;
  upRatio: number;
  count: number;
}

export interface Incident {
  id: string;
  websiteId: string;
  siteName: string;
  startedAtUtc: string;
  resolvedAtUtc: string | null;
  failure: CheckFailure;
  httpStatus: number | null;
  cause: string;
  recommendation: string;
}

// ---- Action Center -------------------------------------------------------------------

export type FindingSeverity = 'Critical' | 'High' | 'Medium' | 'Low';
export type ActionStatus = 'Open' | 'InProgress' | 'Resolved' | 'Dismissed';

export interface ActionItem {
  id: string;
  websiteId: string;
  source: string;
  ruleKey: string;
  severity: FindingSeverity;
  title: string;
  evidence: string;
  recommendation: string;
  estimatedEffort: string | null;
  status: ActionStatus;
  resolvedAutomatically: boolean;
  firstDetectedAtUtc: string;
  lastDetectedAtUtc: string;
  resolvedAtUtc: string | null;
}

export interface ActionSummary {
  open: number;
  critical: number;
  high: number;
  medium: number;
  low: number;
}

export interface ActionQuery extends PageQuery {
  status?: ActionStatus | null;
  severity?: FindingSeverity | null;
  websiteId?: string | null;
  onlyOpen?: boolean | null;
}

export interface WebsiteQuery extends PageQuery {
  projectId?: string | null;
  status?: WebsiteStatus | null;
}

// ---- V2: SEO, content and performance ----

export type CrawlStatus = 'Queued' | 'Running' | 'Completed' | 'Failed';
export type IssueCategory = 'Seo' | 'Content';

export interface SeoOverview {
  sites: number;
  crawledSites: number;
  averageSeoScore: number | null;
  averageContentScore: number | null;
  pagesCrawled: number;
  criticalIssues: number;
  highIssues: number;
  mediumIssues: number;
  lowIssues: number;
  thinContentPages: number;
  duplicateContentPages: number;
  crawlsInProgress: number;
  lastCrawledAtUtc: string | null;
}

export interface CrawlInfo {
  id: string;
  status: CrawlStatus;
  startedAtUtc: string;
  completedAtUtc: string | null;
  pagesCrawled: number;
  seoScore: number | null;
  contentScore: number | null;
  criticalIssues: number;
  highIssues: number;
  mediumIssues: number;
  lowIssues: number;
  robotsTxtFound: boolean;
  sitemapFound: boolean;
  sitemapUrlCount: number;
  failureReason: string | null;
}

export interface SeoSite {
  websiteId: string;
  name: string;
  url: string;
  isEnabled: boolean;
  lastCrawledAtUtc: string | null;
  nextCrawlAtUtc: string;
  current: CrawlInfo | null;
  latest: CrawlInfo | null;
}

export interface SeoIssue {
  id: string;
  ruleKey: string;
  category: IssueCategory;
  severity: FindingSeverity;
  title: string;
  recommendation: string;
  affectedPages: number;
  sampleUrls: string[];
}

export interface SeoPage {
  id: string;
  url: string;
  statusCode: number | null;
  loadTimeMs: number;
  depth: number;
  title: string | null;
  metaDescription: string | null;
  h1: string | null;
  h1Count: number;
  wordCount: number;
  canonicalUrl: string | null;
  isNoIndex: boolean;
  imageCount: number;
  imagesWithoutAlt: number;
  internalLinkCount: number;
  issueCount: number;
}

export type Strategy = 'Mobile' | 'Desktop';
export type RunStatus = 'Completed' | 'Failed';

export interface VitalsSummary {
  good: number;
  needsImprovement: number;
  poor: number;
}

export interface PerformanceOverview {
  sites: number;
  testedSites: number;
  averageMobileScore: number | null;
  averageDesktopScore: number | null;
  lcp: VitalsSummary;
  cls: VitalsSummary;
  responsiveness: VitalsSummary;
  lastRunAtUtc: string | null;
  usesApiKey: boolean;
}

export interface Opportunity {
  id: string;
  title: string;
  savingsMs: number;
}

export interface PerformanceRun {
  id: string;
  strategy: Strategy;
  status: RunStatus;
  runAtUtc: string;
  score: number | null;
  lcpMs: number | null;
  cls: number | null;
  tbtMs: number | null;
  fcpMs: number | null;
  speedIndexMs: number | null;
  ttfbMs: number | null;
  fieldLcpMs: number | null;
  fieldInpMs: number | null;
  fieldCls: number | null;
  fieldCategory: string | null;
  opportunities: Opportunity[];
  failureReason: string | null;
}

export interface PerformanceSite {
  websiteId: string;
  name: string;
  url: string;
  isEnabled: boolean;
  lastRunAtUtc: string | null;
  nextRunAtUtc: string;
  mobile: PerformanceRun | null;
  desktop: PerformanceRun | null;
  lastFailure: string | null;
  lastFailureAtUtc: string | null;
}

export interface ScorePoint {
  at: string;
  strategy: Strategy;
  score: number;
  lcpMs: number | null;
  cls: number | null;
  tbtMs: number | null;
}