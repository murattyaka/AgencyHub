import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { AuthResponse, CurrentUser, MfaChallengeResponse } from '../api/api-models';
import { AuthService } from './auth.service';

const user: CurrentUser = {
  userId: 'u1',
  email: 'ayse@ornek.com',
  displayName: 'Ayşe',
  agencyId: 'a1',
  role: 'Member',
};

function authResponse(token: string, role: CurrentUser['role'] = 'Member'): AuthResponse {
  return {
    accessToken: token,
    tokenType: 'Bearer',
    expiresAtUtc: new Date(Date.now() + 15 * 60_000).toISOString(),
    agencyId: 'a1',
    role,
  };
}

describe('AuthService', () => {
  let auth: AuthService;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])],
    });
    auth = TestBed.inject(AuthService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('keeps the access token in memory only and loads the current user after login', () => {
    let loaded: CurrentUser | MfaChallengeResponse | undefined;
    auth.login('ayse@ornek.com', 'secret-password', null).subscribe((u) => (loaded = u));

    const login = http.expectOne('/api/v1/auth/login');
    expect(login.request.method).toBe('POST');
    expect(login.request.withCredentials).toBe(true);
    expect(login.request.body).toEqual({ email: 'ayse@ornek.com', password: 'secret-password', agencyId: null });
    login.flush(authResponse('token-1'));

    http.expectOne('/api/v1/auth/me').flush(user);

    expect(loaded).toEqual(user);
    expect(auth.accessToken).toBe('token-1');
    expect(auth.isAuthenticated()).toBe(true);
    expect(localStorage.length).toBe(0);
    expect(sessionStorage.length).toBe(0);
  });

  it('stops after the password step when the account requires a second factor', () => {
    let result: CurrentUser | MfaChallengeResponse | undefined;
    auth.login('ayse@ornek.com', 'secret-password').subscribe((r) => (result = r));
    http.expectOne('/api/v1/auth/login').flush({ mfaRequired: true, mfaToken: 'challenge', expiresAtUtc: new Date().toISOString() });

    expect(result).toEqual(expect.objectContaining({ mfaRequired: true, mfaToken: 'challenge' }));
    expect(auth.isAuthenticated()).toBe(false);
    expect(auth.accessToken).toBeNull();

    let loaded: CurrentUser | undefined;
    auth.completeMfa('challenge', '123456').subscribe((u) => (loaded = u));
    const second = http.expectOne('/api/v1/auth/login/mfa');
    expect(second.request.body).toEqual({ mfaToken: 'challenge', code: '123456' });
    expect(second.request.withCredentials).toBe(true);
    second.flush(authResponse('token-mfa'));
    http.expectOne('/api/v1/auth/me').flush(user);

    expect(loaded).toEqual(user);
    expect(auth.accessToken).toBe('token-mfa');
  });
  it('shares one refresh request between concurrent callers (refresh tokens are single-use)', () => {
    const results: (string | null)[] = [];
    auth.refresh().subscribe((t) => results.push(t));
    auth.refresh().subscribe((t) => results.push(t));

    const requests = http.match('/api/v1/auth/refresh');
    expect(requests.length).toBe(1);
    requests[0].flush(authResponse('token-2'));

    expect(results).toEqual(['token-2', 'token-2']);
    expect(auth.accessToken).toBe('token-2');
  });

  it('clears the session when refresh fails', () => {
    let result: string | null | undefined;
    auth.refresh().subscribe((t) => (result = t));

    http.expectOne('/api/v1/auth/refresh').flush({ status: 401 }, { status: 401, statusText: 'Unauthorized' });

    expect(result).toBeNull();
    expect(auth.accessToken).toBeNull();
    expect(auth.isAuthenticated()).toBe(false);
  });

  it('keeps the session when refresh fails temporarily (429 rate limit, 5xx)', () => {
    auth.login('ayse@ornek.com', 'secret-password').subscribe();
    http.expectOne('/api/v1/auth/login').flush(authResponse('token-1'));
    http.expectOne('/api/v1/auth/me').flush(user);

    let error: unknown;
    auth.refresh().subscribe({ error: (e: unknown) => (error = e) });
    http.expectOne('/api/v1/auth/refresh').flush(null, { status: 429, statusText: 'Too Many Requests' });

    expect(error).toBeDefined();
    expect(auth.accessToken).toBe('token-1');
    expect(auth.isAuthenticated()).toBe(true);
  });

  it('restoreSession does not throw when refresh is rate limited', async () => {
    const restoring = auth.restoreSession();
    http.expectOne('/api/v1/auth/refresh').flush(null, { status: 429, statusText: 'Too Many Requests' });

    await expect(restoring).resolves.toBeUndefined();
  });

  it('restoreSession never throws when there is no refresh cookie', async () => {
    const restoring = auth.restoreSession();
    http.expectOne('/api/v1/auth/refresh').flush(null, { status: 401, statusText: 'Unauthorized' });

    await expect(restoring).resolves.toBeUndefined();
    expect(auth.isAuthenticated()).toBe(false);
  });

  it.each([
    ['Owner', true, true],
    ['Admin', true, true],
    ['Member', true, false],
    ['Viewer', false, false],
  ] as const)('role %s → canEdit=%s, canAdmin=%s', (role, canEdit, canAdmin) => {
    auth.login('x@ornek.com', 'secret-password').subscribe();
    http.expectOne('/api/v1/auth/login').flush(authResponse('t', role));
    http.expectOne('/api/v1/auth/me').flush({ ...user, role });

    expect(auth.canEdit()).toBe(canEdit);
    expect(auth.canAdmin()).toBe(canAdmin);
  });
});
