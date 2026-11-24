import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { FindingSeverity } from './api-models';

export type VerificationStatus = 'Pending' | 'Checking' | 'Verified' | 'Failed';
export type VerificationMethod = 'DnsTxt' | 'File';
export type SecurityScanStatus = 'Running' | 'Completed' | 'Failed';

export interface VerificationInfo {
  status: VerificationStatus;
  method: VerificationMethod | null;
  token: string;
  txtName: string;
  txtValue: string;
  fileUrl: string;
  verifiedAtUtc: string | null;
  checkedAtUtc: string | null;
  error: string | null;
}

export interface SecurityScanInfo {
  id: string;
  status: SecurityScanStatus;
  startedAtUtc: string;
  completedAtUtc: string | null;
  requestCount: number;
  findingCount: number;
  cms: string | null;
  cmsVersion: string | null;
  serverHeader: string | null;
  poweredBy: string | null;
  failureReason: string | null;
}

export interface SeverityCounts {
  critical: number;
  high: number;
  medium: number;
  low: number;
}

export interface SecuritySite {
  websiteId: string;
  name: string;
  url: string;
  riskScore: number;
  openFindings: SeverityCounts;
  verification: VerificationInfo | null;
  lastScan: SecurityScanInfo | null;
  nextScanAtUtc: string | null;
  scanRequested: boolean;
  unapprovedScriptHosts: string[];
}

export interface SecurityOverview {
  sites: number;
  verifiedSites: number;
  averageRiskScore: number;
  criticalFindings: number;
  highFindings: number;
}

export interface SecurityFinding {
  actionId: string;
  source: string;
  severity: FindingSeverity;
  title: string;
  evidence: string;
  recommendation: string;
}

export interface SiteChange {
  id: string;
  capturedAtUtc: string;
  title: string | null;
  scriptHosts: string[];
  changeSummary: string | null;
}

@Injectable({ providedIn: 'root' })
export class SecurityApi {
  private readonly http = inject(HttpClient);
  private readonly base = '/api/v1/security';

  overview(): Observable<SecurityOverview> {
    return this.http.get<SecurityOverview>(`${this.base}/overview`);
  }

  sites(): Observable<SecuritySite[]> {
    return this.http.get<SecuritySite[]>(`${this.base}/sites`);
  }

  findings(websiteId: string): Observable<SecurityFinding[]> {
    return this.http.get<SecurityFinding[]>(`${this.base}/sites/${websiteId}/findings`);
  }

  changes(websiteId: string): Observable<SiteChange[]> {
    return this.http.get<SiteChange[]>(`${this.base}/sites/${websiteId}/changes`);
  }

  verification(websiteId: string): Observable<VerificationInfo> {
    return this.http.post<VerificationInfo>(`${this.base}/sites/${websiteId}/verification`, {});
  }

  checkVerification(websiteId: string): Observable<VerificationInfo> {
    return this.http.post<VerificationInfo>(`${this.base}/sites/${websiteId}/verification/check`, {});
  }

  resetVerification(websiteId: string): Observable<VerificationInfo> {
    return this.http.post<VerificationInfo>(`${this.base}/sites/${websiteId}/verification/reset`, {});
  }

  scanNow(websiteId: string): Observable<void> {
    return this.http.post<void>(`${this.base}/sites/${websiteId}/scan-now`, {});
  }

  approveScripts(websiteId: string): Observable<void> {
    return this.http.post<void>(`${this.base}/sites/${websiteId}/approve-scripts`, {});
  }
}

export const verificationLabels: Record<VerificationStatus, string> = {
  Pending: 'Doğrulanmadı',
  Checking: 'Kontrol ediliyor',
  Verified: 'Doğrulandı',
  Failed: 'Doğrulanamadı',
};
