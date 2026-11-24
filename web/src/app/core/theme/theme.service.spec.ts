import { TestBed } from '@angular/core/testing';
import { ThemeService } from './theme.service';

describe('ThemeService', () => {
  beforeEach(() => {
    localStorage.clear();
    document.documentElement.classList.remove('theme-light');
  });

  it('defaults to dark', () => {
    const theme = TestBed.inject(ThemeService);
    TestBed.tick();

    expect(theme.mode()).toBe('dark');
    expect(document.documentElement.classList.contains('theme-light')).toBe(false);
  });

  it('toggles to light, applies the class and remembers the choice', () => {
    const theme = TestBed.inject(ThemeService);
    theme.toggle();
    TestBed.tick();

    expect(theme.mode()).toBe('light');
    expect(document.documentElement.classList.contains('theme-light')).toBe(true);
    expect(localStorage.getItem('agencyhub.theme')).toBe('light');
  });

  it('restores a stored light preference', () => {
    localStorage.setItem('agencyhub.theme', 'light');

    expect(TestBed.inject(ThemeService).mode()).toBe('light');
  });

  it('applies the agency default only when the member never chose a theme', () => {
    const theme = TestBed.inject(ThemeService);

    theme.applyAgencyDefault('light');
    expect(theme.mode()).toBe('light');
    expect(localStorage.getItem('agencyhub.theme')).toBeNull(); // not stored: it is not the member's choice

    theme.toggle(); // the member picks dark
    theme.applyAgencyDefault('light');
    expect(theme.mode()).toBe('dark');
    expect(localStorage.getItem('agencyhub.theme')).toBe('dark');
  });
});
