import { pickId, pickOneOf, pickText } from './view-state';

describe('saved view helpers', () => {
  it('keeps only usable text', () => {
    expect(pickText('abc', 5)).toBe('abc');
    expect(pickText('x'.repeat(200), 100)).toHaveLength(100);
    expect(pickText(42, 10)).toBe('');
    expect(pickText(null, 10, 'yok')).toBe('yok');
  });

  it('accepts only known options', () => {
    const allowed = ['open', 'all', 'New'] as const;
    expect(pickOneOf('all', allowed, 'open')).toBe('all');
    expect(pickOneOf('<script>', allowed, 'open')).toBe('open');
    expect(pickOneOf(undefined, allowed, 'open')).toBe('open');
  });

  it('accepts only ids', () => {
    expect(pickId('2f1b6c1e-8d2a-4b8c-9a55-0c1d2e3f4a5b')).toBe('2f1b6c1e-8d2a-4b8c-9a55-0c1d2e3f4a5b');
    expect(pickId('1; DROP TABLE')).toBeNull();
    expect(pickId(5)).toBeNull();
  });
});