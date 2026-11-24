import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { Observable, catchError, finalize, firstValueFrom, map, of, shareReplay, switchMap, tap, throwError } from 'rxjs';
import { AgencyRole, AuthResponse, CurrentUser, MfaChallengeResponse, RegisterAgencyRequest } from '../api/api-models';

const EDITOR_ROLES: readonly AgencyRole[] = ['Owner', 'Admin', 'Member'];
const ADMIN_ROLES: readonly AgencyRole[] = ['Owner', 'Admin'];

/** Refresh this long before the access token expires. */
const REFRESH_LEAD_MS = 60_000;

/** Retry delay for a background refresh that failed temporarily (429, 5xx, network). */
const RETRY_AFTER_FAILURE_MS = 30_000;

/**
 * Session state.
 * - The access token lives only in memory (never localStorage/sessionStorage: XSS could read it).
 * - The refresh token is an HttpOnly cookie the browser sends to /api/v1/auth/*; JavaScript never sees it.
 * - On page load the session is restored silently via the cookie.
 */
@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);

  private readonly token = signal<string | null>(null);
  private readonly currentUser = signal<CurrentUser | null>(null);
  private refreshTimer: ReturnType<typeof setTimeout> | undefined;
  private refreshInFlight: Observable<string | null> | null = null;

  readonly user = this.currentUser.asReadonly();
  readonly isAuthenticated = computed(() => this.token() !== null && this.currentUser() !== null);
  readonly role = computed(() => this.currentUser()?.role ?? null);
  /** Owner, Admin, Member: may create and edit. */
  readonly canEdit = computed(() => hasRole(this.role(), EDITOR_ROLES));
  /** Owner, Admin: may delete and change agency settings. */
  readonly canAdmin = computed(() => hasRole(this.role(), ADMIN_ROLES));

  get accessToken(): string | null {
    return this.token();
  }

  /**
   * Password step. Emits the signed-in user, or an MFA challenge when the account uses two-factor
   * authentication; the challenge is then completed with {@link completeMfa}.
   */
  login(email: string, password: string, agencyId?: string | null): Observable<CurrentUser | MfaChallengeResponse> {
    return this.http
      .post<AuthResponse | MfaChallengeResponse>('/api/v1/auth/login', { email, password, agencyId: agencyId || null }, { withCredentials: true })
      .pipe(
        switchMap((response): Observable<CurrentUser | MfaChallengeResponse> => {
          if ('mfaRequired' in response && response.mfaRequired) {
            return of(response);
          }
          this.startSession(response as AuthResponse);
          return this.loadCurrentUser();
        }),
      );
  }

  /** Second step: authenticator code or recovery code. The challenge expires after 5 minutes. */
  completeMfa(mfaToken: string, code: string): Observable<CurrentUser> {
    return this.http.post<AuthResponse>('/api/v1/auth/login/mfa', { mfaToken, code }, { withCredentials: true }).pipe(
      tap((response) => this.startSession(response)),
      switchMap(() => this.loadCurrentUser()),
    );
  }

  /** After the user renamed themselves. */
  reloadCurrentUser(): void {
    this.loadCurrentUser().pipe(catchError(() => of(null))).subscribe();
  }

  /** The server revoked every session (e.g. password change): drop local state without calling /logout. */
  endSessionLocally(reason: string): void {
    this.clearSession();
    void this.router.navigate(['/login'], { queryParams: { [reason]: 1 } });
  }

  register(request: RegisterAgencyRequest): Observable<{ agencyId: string; ownerUserId: string }> {
    return this.http.post<{ agencyId: string; ownerUserId: string }>('/api/v1/agencies/register', request);
  }

  /** Called once at start-up: restores the session from the refresh cookie, if any. Never throws. */
  async restoreSession(): Promise<void> {
    const token = await firstValueFrom(this.refresh().pipe(catchError(() => of(null))));
    if (token) {
      await firstValueFrom(this.loadCurrentUser().pipe(catchError(() => of(null))));
    }
  }

  /**
   * Exchanges the refresh cookie for a new access token. Concurrent callers share one request,
   * because a refresh token is single-use: a second parallel exchange would revoke the session.
   *
   * Emits `null` only when the server rejects the refresh token (401): the session is over.
   * Other failures (429 rate limit, 5xx, network) are re-thrown and leave the session untouched,
   * so a temporary problem never signs the user out.
   */
  refresh(): Observable<string | null> {
    this.refreshInFlight ??= this.http
      .post<AuthResponse>('/api/v1/auth/refresh', null, { withCredentials: true })
      .pipe(
        tap((response) => this.startSession(response)),
        map((response): string | null => response.accessToken),
        catchError((error: unknown) => {
          if (error instanceof HttpErrorResponse && error.status === 401) {
            this.clearSession();
            return of(null);
          }
          return throwError(() => error);
        }),
        finalize(() => (this.refreshInFlight = null)),
        shareReplay(1),
      );
    return this.refreshInFlight;
  }

  logout(): void {
    this.http
      .post('/api/v1/auth/logout', null, { withCredentials: true })
      .pipe(catchError(() => of(null)))
      .subscribe();
    this.clearSession();
    void this.router.navigate(['/login']);
  }

  /** The refresh token is no longer valid: drop local state and send the user to the login page. */
  sessionExpired(): void {
    this.clearSession();
    void this.router.navigate(['/login'], { queryParams: { returnUrl: this.router.url, expired: 1 } });
  }

  private loadCurrentUser(): Observable<CurrentUser> {
    return this.http.get<CurrentUser>('/api/v1/auth/me').pipe(tap((user) => this.currentUser.set(user)));
  }

  private startSession(response: AuthResponse): void {
    this.token.set(response.accessToken);
    this.scheduleRefresh(response.expiresAtUtc);
  }

  private scheduleRefresh(expiresAtUtc: string): void {
    clearTimeout(this.refreshTimer);
    const delay = Math.max(5_000, new Date(expiresAtUtc).getTime() - Date.now() - REFRESH_LEAD_MS);
    this.refreshTimer = setTimeout(() => this.runScheduledRefresh(), delay);
  }

  /** Background refresh; a temporary failure is retried instead of ending the session. */
  private runScheduledRefresh(): void {
    this.refresh().subscribe({
      error: () => {
        clearTimeout(this.refreshTimer);
        this.refreshTimer = setTimeout(() => this.runScheduledRefresh(), RETRY_AFTER_FAILURE_MS);
      },
    });
  }

  private clearSession(): void {
    clearTimeout(this.refreshTimer);
    this.token.set(null);
    this.currentUser.set(null);
  }
}

function hasRole(role: AgencyRole | null, allowed: readonly AgencyRole[]): boolean {
  return role !== null && allowed.includes(role);
}
