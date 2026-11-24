import { HttpErrorResponse } from '@angular/common/http';
import { toApiError } from './api-error';

describe('toApiError', () => {
  it('maps validation problem details to camelCase field errors', () => {
    const error = new HttpErrorResponse({
      status: 400,
      error: { title: 'Validation failed', errors: { Name: ['Name is required.'], ContactEmail: ['Invalid.'] }, traceId: 't-1' },
    });

    const result = toApiError(error);

    expect(result.status).toBe(400);
    expect(result.fieldErrors).toEqual({ name: ['Name is required.'], contactEmail: ['Invalid.'] });
    expect(result.traceId).toBe('t-1');
  });

  it('uses Turkish default messages and never the English server detail', () => {
    const error = new HttpErrorResponse({ status: 409, error: { detail: 'The client has projects.' } });

    expect(toApiError(error).message).toBe('İşlem mevcut verilerle çakışıyor.');
  });

  it('prefers caller overrides', () => {
    const error = new HttpErrorResponse({ status: 409 });

    expect(toApiError(error, { 409: 'Özel mesaj' }).message).toBe('Özel mesaj');
  });

  it('handles network failures and server errors', () => {
    expect(toApiError(new HttpErrorResponse({ status: 0 })).message).toContain('Sunucuya ulaşılamadı');
    expect(toApiError(new HttpErrorResponse({ status: 503 })).message).toContain('Sunucuda beklenmeyen');
    expect(toApiError(new Error('boom')).status).toBe(-1);
  });
});
