import { DOCUMENT } from '@angular/common';
import { Injectable, effect, inject, signal } from '@angular/core';

export type ThemeMode = 'dark' | 'light';

const STORAGE_KEY = 'agencyhub.theme';

/**
 * Light/dark theme. Dark is the built-in default; an agency can choose another default in Ayarlar (ADR-048), which
 * applies only to members who never picked a theme themselves. The member's own choice is a per-browser
 * convenience (localStorage, every access guarded because storage can be blocked) and always wins.
 */
@Injectable({ providedIn: 'root' })
export class ThemeService {
  private readonly document = inject(DOCUMENT);

  readonly mode = signal<ThemeMode>(readStoredMode() ?? 'dark');

  constructor() {
    effect(() => {
      this.document.documentElement.classList.toggle('theme-light', this.mode() === 'light');
    });
  }

  /** The member's own choice: remembered and stronger than the agency default. */
  toggle(): void {
    const next = this.mode() === 'dark' ? 'light' : 'dark';
    this.mode.set(next);
    try {
      localStorage.setItem(STORAGE_KEY, next);
    } catch {
      // Storage unavailable (private mode, blocked): theme still works for this page load.
    }
  }

  /** The agency's default theme; ignored when the member already chose one. */
  applyAgencyDefault(mode: ThemeMode): void {
    if (readStoredMode() === null) {
      this.mode.set(mode);
    }
  }
}

function readStoredMode(): ThemeMode | null {
  try {
    const value = localStorage.getItem(STORAGE_KEY);
    return value === 'light' || value === 'dark' ? value : null;
  } catch {
    return null;
  }
}
