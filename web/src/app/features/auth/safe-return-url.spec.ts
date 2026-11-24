import { safeReturnUrl } from './login.page';

describe('safeReturnUrl (open redirect protection)', () => {
  it.each([
    ['/clients', '/clients'],
    ['/projects?clientId=1', '/projects?clientId=1'],
    [undefined, '/'],
    ['', '/'],
    ['https://evil.example', '/'],
    ['//evil.example', '/'],
    ['/\\evil.example', '/'],
    ['javascript:alert(1)', '/'],
  ])('%s → %s', (input, expected) => {
    expect(safeReturnUrl(input)).toBe(expected);
  });
});
