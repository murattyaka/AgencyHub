import { DOCUMENT } from '@angular/common';
import { Injectable, inject } from '@angular/core';
import { SettingsApi, contrastColor } from '../api/settings-api';
import { setAgencyTimeZone } from '../region';
import { ThemeService } from './theme.service';

/**
 * Applies the agency's appearance settings (ADR-048) after sign-in: the accent colour replaces the primary colour
 * tokens, the default theme applies to members without their own choice. Failures are ignored: the built-in look stays.
 */
@Injectable({ providedIn: 'root' })
export class AppearanceService {
  private readonly api = inject(SettingsApi);
  private readonly theme = inject(ThemeService);
  private readonly document = inject(DOCUMENT);

  refresh(): void {
    this.api.appearance().subscribe({
      next: (a) => {
        setAgencyTimeZone(a.timeZone);
        this.applyAccent(a.accentColor);
        this.theme.applyAgencyDefault(a.defaultTheme);
      },
      error: () => undefined,
    });
  }

  applyAccent(color: string | null): void {
    const style = this.document.documentElement.style;
    const names = ['--ah-primary', '--mat-sys-primary', '--mat-sys-on-primary'];
    if (!color || !/^#[0-9a-f]{6}$/i.test(color)) {
      names.forEach((n) => style.removeProperty(n));
      return;
    }
    style.setProperty('--ah-primary', color);
    style.setProperty('--mat-sys-primary', color);
    style.setProperty('--mat-sys-on-primary', contrastColor(color));
  }
}
