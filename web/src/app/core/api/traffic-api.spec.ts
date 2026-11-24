import { isGoogleConsentUrl } from './traffic-api';

describe('isGoogleConsentUrl', () => {
  it('only lets the browser go to Google consent over HTTPS', () => {
    expect(isGoogleConsentUrl('https://accounts.google.com/o/oauth2/v2/auth?client_id=x')).toBe(true);
    expect(isGoogleConsentUrl('https://accounts.google.com.evil.example/x')).toBe(false);
    expect(isGoogleConsentUrl('http://accounts.google.com/x')).toBe(false);
    expect(isGoogleConsentUrl('javascript:alert(1)')).toBe(false);
    expect(isGoogleConsentUrl('not a url')).toBe(false);
  });
});