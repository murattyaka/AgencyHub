import { BreakpointObserver } from '@angular/cdk/layout';
import { Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { MatButtonModule } from '@angular/material/button';
import { MatMenuModule } from '@angular/material/menu';
import { MatSidenavModule } from '@angular/material/sidenav';
import { MatTooltipModule } from '@angular/material/tooltip';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { filter, map } from 'rxjs';
import { AuthService } from '../core/auth/auth.service';
import { AppearanceService } from '../core/theme/appearance.service';
import { ThemeService } from '../core/theme/theme.service';
import { Icon } from '../shared/icon';
import { roleLabels } from '../shared/labels';
import { NAVIGATION, NavGroup } from './navigation';

@Component({
  selector: 'app-shell',
  imports: [RouterOutlet, RouterLink, RouterLinkActive, MatSidenavModule, MatButtonModule, MatMenuModule, MatTooltipModule, Icon],
  templateUrl: './shell.html',
  styleUrl: './shell.scss',
})
export class Shell {
  protected readonly auth = inject(AuthService);
  protected readonly theme = inject(ThemeService);
  private readonly appearance = inject(AppearanceService);
  protected readonly isHandset = toSignal(
    inject(BreakpointObserver).observe('(max-width: 960px)').pipe(map((state) => state.matches)),
    { initialValue: false },
  );

  /** Admin-only and editor-only items are hidden for other roles (the API rejects them anyway). */
  protected readonly navigation = computed<NavGroup[]>(() => {
    const canAdmin = this.auth.canAdmin();
    const canEdit = this.auth.canEdit();
    return NAVIGATION.map((group) => ({
      ...group,
      items: group.items.filter((item) => (canAdmin || !item.adminOnly) && (canEdit || !item.editorOnly)),
    })).filter(
      (group) => group.items.length > 0,
    );
  });

  /** Current URL path (without query/fragment), updated on every navigation. */
  private readonly url = toSignal(
    inject(Router).events.pipe(
      filter((e): e is NavigationEnd => e instanceof NavigationEnd),
      map((e) => e.urlAfterRedirects.split(/[?#]/)[0]),
    ),
    { initialValue: inject(Router).url.split(/[?#]/)[0] },
  );

  /** Group that contains the current page (longest matching item path wins, e.g. /finance/invoices over /finance). */
  protected readonly activeGroup = computed(() => {
    const url = this.url();
    let best: { label: string | null; length: number } = { label: null, length: 0 };
    for (const group of this.navigation()) {
      for (const item of group.items) {
        const matches = item.path === '/' ? url === '/' : url === item.path || url.startsWith(item.path + '/');
        if (matches && item.path.length > best.length) {
          best = { label: group.label, length: item.path.length };
        }
      }
    }
    return best.label;
  });

  /** Groups the user opened (remembered per browser); the group of the current page is always open. */
  private readonly openGroups = signal<ReadonlySet<string>>(readOpenGroups());

  constructor() {
    this.appearance.refresh(); // agency accent colour and default theme (ADR-048)
    effect(() => {
      const active = this.activeGroup();
      if (active && !untracked(this.openGroups).has(active)) {
        this.setOpen(new Set([...untracked(this.openGroups), active]));
      }
    });
  }

  protected isOpen(label: string): boolean {
    return this.openGroups().has(label);
  }

  protected toggle(label: string): void {
    const next = new Set(this.openGroups());
    if (next.has(label)) {
      next.delete(label);
    } else {
      next.add(label);
    }
    this.setOpen(next);
  }

  private setOpen(groups: Set<string>): void {
    this.openGroups.set(groups);
    try {
      localStorage.setItem(OPEN_GROUPS_KEY, JSON.stringify([...groups]));
    } catch {
      // storage unavailable (private mode): keep the state for this session only
    }
  }

  protected readonly roleLabel = computed(() => {
    const role = this.auth.role();
    return role ? roleLabels[role] : '';
  });

  protected readonly initials = computed(() =>
    (this.auth.user()?.displayName ?? '?')
      .split(/\s+/)
      .filter(Boolean)
      .slice(0, 2)
      .map((part) => part[0]!.toLocaleUpperCase('tr'))
      .join(''),
  );
}

const OPEN_GROUPS_KEY = 'ah.nav.openGroups';

/** First visit: only "Portföy" is open (plus the current page's group, opened by the shell). */
function readOpenGroups(): ReadonlySet<string> {
  try {
    const raw = localStorage.getItem(OPEN_GROUPS_KEY);
    const parsed: unknown = raw ? JSON.parse(raw) : null;
    if (Array.isArray(parsed)) {
      return new Set(parsed.filter((x): x is string => typeof x === 'string'));
    }
  } catch {
    // ignore unreadable storage
  }
  return new Set(['Portföy']);
}
