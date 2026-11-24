import { HttpClient, HttpErrorResponse, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Observable, of, throwError } from 'rxjs';
import { authInterceptor } from './auth.interceptor';
import { AuthService } from './auth.service';

class FakeAuth {
  accessToken: string | null = 'token-1';
  refreshResult: string | null = 'token-2';
  refreshThrows = false;
  refreshCalls = 0;
  expiredCalls = 0;

  refresh(): Observable<string | null> {
    this.refreshCalls++;
    if (this.refreshThrows) {
      return throwError(() => new HttpErrorResponse({ status: 429 }));
    }
    this.accessToken = this.refreshResult;
    return of(this.refreshResult);
  }

  sessionExpired(): void {
    this.expiredCalls++;
  }
}

describe('authInterceptor', () => {
  let http: HttpClient;
  let backend: HttpTestingController;
  let auth: FakeAuth;

  beforeEach(() => {
    auth = new FakeAuth();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: auth },
      ],
    });
    http = TestBed.inject(HttpClient);
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  it('adds the bearer token to API calls', () => {
    http.get('/api/v1/clients').subscribe();

    expect(backend.expectOne('/api/v1/clients').request.headers.get('Authorization')).toBe('Bearer token-1');
  });

  it('never sends the token to other origins', () => {
    http.get('https://evil.example/api/v1/clients').subscribe();

    expect(backend.expectOne('https://evil.example/api/v1/clients').request.headers.has('Authorization')).toBe(false);
  });

  it.each(['/api/v1/auth/login', '/api/v1/auth/login/mfa', '/api/v1/auth/refresh', '/api/v1/auth/logout', '/api/v1/agencies/register', '/api/v1/invitations/accept', '/api/v1/invitations/preview'])(
    'does not attach the token to %s',
    (url) => {
      http.post(url, {}).subscribe();

      expect(backend.expectOne(url).request.headers.has('Authorization')).toBe(false);
    },
  );

  it('refreshes once on 401 and retries with the new token', () => {
    let body: unknown;
    http.get('/api/v1/clients').subscribe((b) => (body = b));

    backend.expectOne('/api/v1/clients').flush(null, { status: 401, statusText: 'Unauthorized' });
    const retry = backend.expectOne('/api/v1/clients');
    expect(retry.request.headers.get('Authorization')).toBe('Bearer token-2');
    retry.flush({ items: [] });

    expect(body).toEqual({ items: [] });
    expect(auth.refreshCalls).toBe(1);
  });

  it('does not loop when the retried request is still unauthorized', () => {
    let error: HttpErrorResponse | undefined;
    http.get('/api/v1/clients').subscribe({ error: (e: HttpErrorResponse) => (error = e) });

    backend.expectOne('/api/v1/clients').flush(null, { status: 401, statusText: 'Unauthorized' });
    backend.expectOne('/api/v1/clients').flush(null, { status: 401, statusText: 'Unauthorized' });

    expect(error?.status).toBe(401);
    expect(auth.refreshCalls).toBe(1);
  });

  it('ends the session when refresh fails', () => {
    auth.refreshResult = null;
    let error: HttpErrorResponse | undefined;
    http.get('/api/v1/clients').subscribe({ error: (e: HttpErrorResponse) => (error = e) });

    backend.expectOne('/api/v1/clients').flush(null, { status: 401, statusText: 'Unauthorized' });

    expect(error?.status).toBe(401);
    expect(auth.expiredCalls).toBe(1);
  });

  it('keeps the session when refresh fails temporarily (e.g. 429)', () => {
    auth.refreshThrows = true;
    let error: HttpErrorResponse | undefined;
    http.get('/api/v1/clients').subscribe({ error: (e: HttpErrorResponse) => (error = e) });

    backend.expectOne('/api/v1/clients').flush(null, { status: 401, statusText: 'Unauthorized' });

    expect(error?.status).toBe(401);
    expect(auth.expiredCalls).toBe(0);
  });

  it('passes 403 through without refreshing', () => {
    http.get('/api/v1/clients').subscribe({ error: () => undefined });

    backend.expectOne('/api/v1/clients').flush(null, { status: 403, statusText: 'Forbidden' });

    expect(auth.refreshCalls).toBe(0);
  });
});
