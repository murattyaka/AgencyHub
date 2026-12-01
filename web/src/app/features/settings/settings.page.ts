import { Component, computed, inject, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatButtonToggleModule } from '@angular/material/button-toggle';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { RouterLink } from '@angular/router';
import { toApiError } from '../../core/api/api-error';
import { SettingGroup, SettingItem, SettingsApi, changedSettings, settingHint } from '../../core/api/settings-api';
import { AppearanceService } from '../../core/theme/appearance.service';
import { Notifier } from '../../shared/notifier.service';
import { AgencySettingsPage } from '../agency/agency-settings.page';
import { AgencyLogo } from './agency-logo';
import { PlatformSettings } from './platform-settings';
import { SettingsHistory } from './settings-history';

type Section = 'settings' | 'agency' | 'history' | 'platform';

/**
 * Ayarlar (ADR-048): every parameter an agency can change without code, grouped by topic; the agency's own name
 * and, for platform administrators, the platform defaults and bounds.
 */
@Component({
  selector: 'app-settings-page',
  imports: [MatButtonModule, MatButtonToggleModule, MatFormFieldModule, MatInputModule, MatSelectModule, RouterLink, AgencySettingsPage, PlatformSettings, AgencyLogo, SettingsHistory],
  styles: `
    .group {
      margin-bottom: 16px;
    }
    .group h2 {
      margin: 0 0 4px;
    }
    .group > p {
      color: var(--ah-muted);
      font: var(--mat-sys-body-small);
      margin: 0 0 12px;
    }
    .item {
      display: grid;
      grid-template-columns: minmax(220px, 1fr) minmax(220px, 320px) auto;
      gap: 4px 16px;
      align-items: start;
      padding: 10px 0;
      border-top: 1px solid var(--ah-outline);
    }
    .item:first-of-type {
      border-top: 0;
    }
    .item .label {
      font: var(--mat-sys-label-large);
    }
    .item .desc {
      color: var(--ah-muted);
      font: var(--mat-sys-body-small);
      margin-top: 2px;
    }
    .pill {
      font: var(--mat-sys-label-small);
      padding: 1px 8px;
      border-radius: 999px;
      background: color-mix(in srgb, var(--ah-primary) 18%, transparent);
      margin-left: 6px;
    }
    .color {
      display: flex;
      gap: 8px;
      align-items: center;
    }
    .color input[type='color'] {
      width: 44px;
      height: 40px;
      padding: 0;
      border: 1px solid var(--ah-outline);
      border-radius: 8px;
      background: transparent;
      cursor: pointer;
    }
    .error {
      color: var(--ah-bad);
      font: var(--mat-sys-body-small);
    }
    .links {
      display: flex;
      gap: 8px;
      flex-wrap: wrap;
    }
    .bar {
      position: sticky;
      bottom: 8px;
      display: flex;
      gap: 8px;
      align-items: center;
      margin-top: 8px;
    }
    @media (max-width: 800px) {
      .item {
        grid-template-columns: 1fr;
      }
    }
  `,
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <h1>Ayarlar</h1>
          <div class="subtitle">Ajansınızın çalışma biçimini kod yazmadan buradan ayarlayın. Her değerin varsayılanı ve izin verilen aralığı yanında yazar; "Varsayılana dön" ile geri alırsınız.</div>
        </div>
        <mat-button-toggle-group [value]="section()" (change)="openSection($event.value)" hideSingleSelectionIndicator aria-label="Bölüm">
          <mat-button-toggle value="settings">Parametreler</mat-button-toggle>
          <mat-button-toggle value="agency">Ajans bilgileri</mat-button-toggle>
          <mat-button-toggle value="history">Değişiklik geçmişi</mat-button-toggle>
          @if (isPlatformAdmin()) {
            <mat-button-toggle value="platform">Platform</mat-button-toggle>
          }
        </mat-button-toggle-group>
      </header>

      @switch (section()) {
        @case ('agency') {
          <app-agency-settings-page />
        }
        @case ('platform') {
          <app-platform-settings />
        }
        @case ('history') {
          <app-settings-history />
        }
        @default {
          <app-agency-logo />
          @for (g of groups(); track g.id) {
            <div class="panel group">
              <h2>{{ g.label }}</h2>
              <p>{{ g.description }}</p>
              @if (g.id === 'finance') {
                <div class="links">
                  <a mat-stroked-button routerLink="/finance">Finans ayarları (vade, önekler, hatırlatmalar)</a>
                  <a mat-stroked-button routerLink="/sales/quotes">Satış ayarları (teklif öneki, geçerlilik)</a>
                  <a mat-stroked-button routerLink="/integrations">Bildirim kanalları (Teams / Telegram)</a>
                </div>
              }
              @for (item of itemsOf(g.id); track item.key) {
                <div class="item">
                  <div>
                    <div class="label">{{ item.label }} @if (isCustom(item)) { <span class="pill">özel</span> }</div>
                    <div class="desc">{{ item.description }}</div>
                  </div>
                  <div>
                    @switch (item.type) {
                      @case ('Choice') {
                        <mat-form-field appearance="outline" subscriptSizing="dynamic" style="width: 100%">
                          <mat-label>{{ item.label }}</mat-label>
                          <mat-select [value]="current(item)" (selectionChange)="set(item, $event.value)">
                            @for (o of item.options ?? []; track o.value) {
                              <mat-option [value]="o.value">{{ o.label }}</mat-option>
                            }
                          </mat-select>
                          <mat-hint>{{ hint(item) }}</mat-hint>
                        </mat-form-field>
                      }
                      @case ('Color') {
                        <div class="color">
                          <input type="color" [value]="current(item) || '#2457e6'" (input)="set(item, $any($event.target).value)" [attr.aria-label]="item.label" />
                          <mat-form-field appearance="outline" subscriptSizing="dynamic" style="flex: 1">
                            <mat-label>#RRGGBB</mat-label>
                            <input matInput maxlength="7" [value]="current(item)" (input)="set(item, $any($event.target).value)" />
                            <mat-hint>{{ hint(item) }}</mat-hint>
                          </mat-form-field>
                        </div>
                      }
                      @default {
                        <mat-form-field appearance="outline" subscriptSizing="dynamic" style="width: 100%">
                          <mat-label>{{ item.label }}{{ item.unit ? ' (' + item.unit + ')' : '' }}</mat-label>
                          <input matInput type="number" [min]="item.min ?? 0" [max]="item.max ?? 100000" step="1" [value]="current(item)" (input)="set(item, $any($event.target).value)" />
                          <mat-hint>{{ hint(item) }}</mat-hint>
                        </mat-form-field>
                      }
                    }
                    @if (errors()['values.' + item.key]; as e) {
                      <div class="error">{{ e.join(' ') }}</div>
                    }
                  </div>
                  <div>
                    <button mat-button type="button" (click)="reset(item)" [disabled]="!isCustom(item) && draft()[item.key] === undefined">Varsayılana dön</button>
                  </div>
                </div>
              }
            </div>
          }
          @if (loaded()) {
            <div class="panel bar">
              <button mat-flat-button type="button" (click)="save()" [disabled]="busy() || dirtyCount() === 0">Kaydet{{ dirtyCount() ? ' (' + dirtyCount() + ')' : '' }}</button>
              <button mat-button type="button" (click)="discard()" [disabled]="busy() || dirtyCount() === 0">Değişiklikleri at</button>
            </div>
          }
        }
      }
    </section>
  `,
})
export class SettingsPage {
  private readonly api = inject(SettingsApi);
  private readonly notifier = inject(Notifier);
  private readonly appearance = inject(AppearanceService);

  protected readonly section = signal<Section>('settings');
  protected readonly groups = signal<SettingGroup[]>([]);
  protected readonly items = signal<SettingItem[]>([]);
  protected readonly draft = signal<Record<string, string | null>>({});
  protected readonly errors = signal<Record<string, string[]>>({});
  protected readonly loaded = signal(false);
  protected readonly busy = signal(false);
  protected readonly isPlatformAdmin = signal(false);

  protected readonly dirtyCount = computed(() => Object.keys(changedSettings(this.items(), this.draft())).length);

  constructor() {
    this.load();
    this.api.isPlatformAdmin().subscribe({
      next: (r) => this.isPlatformAdmin.set(r.isPlatformAdmin),
      error: () => this.isPlatformAdmin.set(false),
    });
  }

  /** Switching back to the parameters reloads them (the platform tab may have changed defaults and bounds) unless edits are pending. */
  protected openSection(section: Section): void {
    this.section.set(section);
    if (section === 'settings' && this.dirtyCount() === 0) {
      this.load();
    }
  }

  protected itemsOf(group: string): SettingItem[] {
    return this.items().filter((i) => i.group === group);
  }

  /** What the field shows: the draft, else the saved custom value, else nothing (the hint names the default). */
  protected current(item: SettingItem): string {
    const d = this.draft()[item.key];
    if (d !== undefined) {
      return d ?? '';
    }
    return item.isCustom || item.type !== 'Color' ? item.value : '';
  }

  protected isCustom(item: SettingItem): boolean {
    return item.isCustom && this.draft()[item.key] === undefined;
  }

  protected hint(item: SettingItem): string {
    return settingHint(item);
  }

  protected set(item: SettingItem, value: string | null): void {
    this.draft.update((d) => ({ ...d, [item.key]: value }));
  }

  protected reset(item: SettingItem): void {
    this.draft.update((d) => ({ ...d, [item.key]: null }));
  }

  protected discard(): void {
    this.draft.set({});
    this.errors.set({});
  }

  protected save(): void {
    const changes = changedSettings(this.items(), this.draft());
    if (Object.keys(changes).length === 0) {
      return;
    }
    this.busy.set(true);
    this.api.save(changes).subscribe({
      next: (r) => {
        this.apply(r.groups, r.items);
        this.busy.set(false);
        this.notifier.success('Ayarlar kaydedildi.');
        this.appearance.refresh(); // colour and theme take effect at once for this user
      },
      error: (e: unknown) => {
        const apiError = toApiError(e, { 400: 'Bazı değerler geçersiz; işaretli alanları düzeltin.' });
        this.errors.set(apiError.fieldErrors);
        this.notifier.error(apiError);
        this.busy.set(false);
      },
    });
  }

  private load(): void {
    this.api.get().subscribe({
      next: (r) => this.apply(r.groups, r.items),
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  private apply(groups: SettingGroup[], items: SettingItem[]): void {
    this.groups.set(groups.filter((g) => g.id === 'finance' || items.some((i) => i.group === g.id)));
    this.items.set(items);
    this.draft.set({});
    this.errors.set({});
    this.loaded.set(true);
  }
}
