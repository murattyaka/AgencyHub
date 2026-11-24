import { HttpContextToken, HttpErrorResponse, HttpInterceptorFn, HttpRequest } from '@angular/common/http';
import { inject } from '@angular/core';
import { catchError, switchMap, throwError } from 'rxjs';
import { AuthService } from './auth.service';

/** Marks a request that has already been retried after a token refresh (prevents loops). */
const RETRIED_AFTER_REFRESH = new HttpContextToken<boolean>(() => false);

/** Endpoints that must never carry the access token or trigger a refresh. */
const ANONYMOUS_ENDPOINTS = /^\/api\/v1\/(auth\/(login|login\/mfa|refresh|logout)|agencies\/register|invitations\/(preview|accept))$/;

/**
 * Adds the Bearer token to API calls (same-origin /api only, so the token never leaks to third parties).
 * On 401 it refreshes once and retries; if refresh fails the session is ended.
 */
export const authInterceptor: HttpInterceptorFn = (request, next) => {
  if (!request.url.startsWith('/api/') || ANONYMOUS_ENDPOINTS.test(request.url)) {
    return next(request);
  }

  const auth = inject(AuthService);

  return next(withToken(request, auth.accessToken)).pipe(
    catchError((error: unknown) => {
      if (!(error instanceof HttpErrorResponse) || error.status !== 401 || request.context.get(RETRIED_AFTER_REFRESH)) {
        return throwError(() => error);
      }

      return auth.refresh().pipe(
        // Temporary refresh failure (429, 5xx, network): report the original 401, keep the session.
        catchError(() => throwError(() => error)),
        switchMap((token) => {
          if (!token) {
            auth.sessionExpired();
            return throwError(() => error);
          }

          const retry = withToken(request, token);
          retry.context.set(RETRIED_AFTER_REFRESH, true);
          return next(retry);
        }),
      );
    }),
  );
};

function withToken(request: HttpRequest<unknown>, token: string | null): HttpRequest<unknown> {
  return token ? request.clone({ setHeaders: { Authorization: `Bearer ${token}` } }) : request;
}
