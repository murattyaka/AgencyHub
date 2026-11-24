import { HttpErrorResponse } from '@angular/common/http';

/** Normalized view of an RFC 9457 ProblemDetails response (or a network failure). */
export interface ApiError {
  status: number;
  message: string;
  /** Field name (camelCase, as in the request body) → messages from the server. */
  fieldErrors: Record<string, string[]>;
  traceId: string | null;
}

const defaultMessages: Record<number, string> = {
  0: 'Sunucuya ulaşılamadı. Bağlantınızı kontrol edip tekrar deneyin.',
  400: 'Girilen bilgilerde hata var.',
  401: 'Oturumunuz sona erdi. Lütfen tekrar giriş yapın.',
  403: 'Bu işlem için yetkiniz yok.',
  404: 'Kayıt bulunamadı.',
  409: 'İşlem mevcut verilerle çakışıyor.',
  422: 'İşlem kurallara uymuyor.',
  429: 'Çok fazla deneme yapıldı. Lütfen biraz bekleyip tekrar deneyin.',
};

/**
 * Turns any HTTP error into a user-facing Turkish message.
 * Server "detail" texts are English and are therefore not shown, except where a caller maps them explicitly;
 * the trace id is kept so support can find the request in the logs.
 */
export function toApiError(error: unknown, overrides: Partial<Record<number, string>> = {}): ApiError {
  if (!(error instanceof HttpErrorResponse)) {
    return { status: -1, message: 'Beklenmeyen bir hata oluştu.', fieldErrors: {}, traceId: null };
  }

  const body = (typeof error.error === 'object' && error.error !== null ? error.error : {}) as {
    errors?: Record<string, string[]>;
    traceId?: string;
  };

  const fieldErrors: Record<string, string[]> = {};
  for (const [key, messages] of Object.entries(body.errors ?? {})) {
    fieldErrors[camelCase(key)] = messages;
  }

  const message =
    overrides[error.status] ??
    defaultMessages[error.status] ??
    (error.status >= 500 ? 'Sunucuda beklenmeyen bir hata oluştu. Lütfen daha sonra tekrar deneyin.' : 'İşlem tamamlanamadı.');

  return { status: error.status, message, fieldErrors, traceId: body.traceId ?? null };
}

function camelCase(value: string): string {
  return value.length === 0 ? value : value[0].toLowerCase() + value.slice(1);
}
