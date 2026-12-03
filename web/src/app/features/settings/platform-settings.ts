import { Component, computed, inject, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { toApiError } from '../../core/api/api-error';
import { PlatformChange, PlatformItem, SettingGroup, SettingsApi } from '../../core/api/settings-api';
import { Notifier } from '../../shared/notifier.service';
import { SettingsHistory } from './settings-history';

interface Row {
  defaultValue: string;
  min: string;
  max: string;
}

/**
 * Platform ayarları (platform yöneticisi): for agency settings the default new agencies get and tighter bounds than
 * the built-in ones; for platform-only settings the value itself (e.g. retention of background cleanups).
 */
@Component({
  selector: 'app-platform-settings',
  imports: [MatButtonModule, MatFormFieldModule, MatInputModule, MatSelectModule, SettingsHistory],
  styles: `
    .item {
      display: grid;
      grid-template-columns: minmax(200px, 1fr) repeat(3, minmax(110px, 150px));
      gap: 4px 12px;
      align-items: start;
      padding: 10px 0;
      border-top: 1px solid var(--ah-outline);
    }
    .item .label {
      font: var(--mat-sys-label-large);
    }
    .item .desc,
    .meta {
      color: var(--ah-muted);
      font: var(--mat-sys-body-small);
    }
    .head {
      display: grid;
      grid-template-columns: minmax(200px, 1fr) repeat(3, minmax(110px, 150px));
      gap: 12px;
      color: var(--ah-muted);
      font: var(--mat-sys-label-medium);
      margin-bottom: 4px;
    }
    .error {
      color: var(--ah-bad);
      font: var(--mat-sys-body-small);
      grid-column: 2 / -1;
    }
    .bar {
      position: sticky;
      bottom: 8px;
      display: flex;
      gap: 8px;
      margin-top: 8px;
    }
    @media (max-width: 900px) {
      .item,
      .head {
        grid-template-columns: 1fr 1fr 1fr;
      }
      .item > div:first-child,
      .head > :first-child {
        grid-column: 1 / -1;
      }
    }
  `,
  template: `
    <div class="panel">
      <p class="meta" style="margin-top: 0">
        Bu bölümü yalnızca platform yöneticileri görür. "Varsayılan", ayarını hiç değiştirmemiş tüm ajanslara uygulanır; "alt/üst sınır" ajansların seçebileceği aralığı daraltır
        (ajansların kayıtlı değeri sınırın dışındaysa sınıra çekilir). Boş bırakılan alan, yerleşik değer anlamına gelir.
      </p>
    </div>
    @for (g of groups(); track g.id) {
      @if (itemsOf(g.id).length > 0) {
        <div class="panel" style="margin-top: 12px">
          <h2 style="margin: 0 0 8px">{{ g.label }}</h2>
          <div class="head"><span>Ayar</span><span>Varsayılan</span><span>Alt sınır</span><span>Üst sınır</span></div>
          @for (item of itemsOf(g.id); track item.key) {
            <div class="item">
              <div>
                <div class="label">{{ item.label }}</div>
                <div class="desc">{{ item.description }}</div>
                <div class="meta">Yerleşik: {{ builtIn(item) }}</div>
              </div>
              @if (item.type === 'Choice') {
                <mat-form-field appearance="outline" subscriptSizing="dynamic">
                  <mat-label>Varsayılan</mat-label>
                  <mat-select [value]="row(item).defaultValue || null" (selectionChange)="patch(item, { defaultValue: $event.value ?? '' })">
                    <mat-option [value]="null">— Yerleşik —</mat-option>
                    @for (o of item.options ?? []; track o.value) {
                      <mat-option [value]="o.value">{{ o.label }}</mat-option>
                    }
                  </mat-select>
                </mat-form-field>
              } @else {
                <mat-form-field appearance="outline" subscriptSizing="dynamic">
                  <mat-label>Varsayılan</mat-label>
                  <input matInput [type]="item.type === 'Int' ? 'number' : 'text'" [value]="row(item).defaultValue" (input)="patch(item, { defaultValue: $any($event.target).value })" />
                </mat-form-field>
              }
              @if (item.type === 'Int' && item.scope === 'Agency') {
                <mat-form-field appearance="outline" subscriptSizing="dynamic">
                  <mat-label>Alt ({{ item.codeMin }})</mat-label>
                  <input matInput type="number" [min]="item.codeMin ?? 0" [max]="item.codeMax ?? 100000" [value]="row(item).min" (input)="patch(item, { min: $any($event.target).value })" />
                </mat-form-field>
                <mat-form-field appearance="outline" subscriptSizing="dynamic">
                  <mat-label>Üst ({{ item.codeMax }})</mat-label>
                  <input matInput type="number" [min]="item.codeMin ?? 0" [max]="item.codeMax ?? 100000" [value]="row(item).max" (input)="patch(item, { max: $any($event.target).value })" />
                </mat-form-field>
              } @else {
                <span></span>
                <span></span>
              }
              @for (e of errorsFor(item.key); track $index) {
                <div class="error">{{ e }}</div>
              }
            </div>
          }
        </div>
      }
    }
    @if (loaded()) {
      <div class="panel bar">
        <button mat-flat-button type="button" (click)="save()" [disabled]="busy() || changes().length === 0">Platform ayarlarını kaydet{{ changes().length ? ' (' + changes().length + ')' : '' }}</button>
        <button mat-button type="button" (click)="discard()" [disabled]="busy() || changes().length === 0">Değişiklikleri at</button>
      </div>
      <app-settings-history scope="platform" style="display: block; margin-top: 16px" />
    }
  `,
})
export class PlatformSettings {
  private readonly api = inject(SettingsApi);
  private readonly notifier = inject(Notifier);

  protected readonly groups = signal<SettingGroup[]>([]);
  protected readonly items = signal<PlatformItem[]>([]);
  protected readonly rows = signal<Record<string, Row>>({});
  protected readonly errors = signal<Record<string, string[]>>({});
  protected readonly loaded = signal(false);
  protected readonly busy = signal(false);

  protected readonly changes = computed<PlatformChange[]>(() => {
    const out: PlatformChange[] = [];
    for (const item of this.items()) {
      const r = this.rows()[item.key];
      if (!r) {
        continue;
      }
      const next = toChange(item, r);
      if (next.defaultValue !== item.defaultOverride || next.min !== item.minOverride || next.max !== item.maxOverride) {
        out.push(next);
      }
    }
    return out;
  });

  constructor() {
    this.load();
  }

  protected itemsOf(group: string): PlatformItem[] {
    return this.items().filter((i) => i.group === group);
  }

  protected row(item: PlatformItem): Row {
    return this.rows()[item.key] ?? { defaultValue: '', min: '', max: '' };
  }

  protected builtIn(item: PlatformItem): string {
    const unit = item.unit ? ` ${item.unit}` : '';
    const range = item.type === 'Int' ? ` · ${item.codeMin}–${item.codeMax} arası` : '';
    const label = item.options?.find((o) => o.value === item.codeDefault)?.label ?? (item.codeDefault || '—');
    return `${label}${item.type === 'Int' ? unit : ''}${range}`;
  }

  protected errorsFor(key: string): string[] {
    return Object.entries(this.errors())
      .filter(([k]) => k === `items.${key}` || k.startsWith(`items.${key}.`))
      .flatMap(([, v]) => v);
  }

  protected patch(item: PlatformItem, change: Partial<Row>): void {
    this.rows.update((r) => ({ ...r, [item.key]: { ...this.row(item), ...change } }));
  }

  protected discard(): void {
    this.rows.set(initialRows(this.items()));
    this.errors.set({});
  }

  protected save(): void {
    this.busy.set(true);
    this.api.savePlatform(this.changes()).subscribe({
      next: (r) => {
        this.apply(r.groups, r.items);
        this.busy.set(false);
        this.notifier.success('Platform ayarları kaydedildi.');
      },
      error: (e: unknown) => {
        const apiError = toApiError(e, { 400: 'Bazı değerler geçersiz; işaretli alanları düzeltin.', 403: 'Bu işlem için platform yöneticisi olmalısınız.' });
        this.errors.set(apiError.fieldErrors);
        this.notifier.error(apiError);
        this.busy.set(false);
      },
    });
  }

  private load(): void {
    this.api.platform().subscribe({
      next: (r) => this.apply(r.groups, r.items),
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  private apply(groups: SettingGroup[], items: PlatformItem[]): void {
    this.groups.set(groups);
    this.items.set(items);
    this.rows.set(initialRows(items));
    this.errors.set({});
    this.loaded.set(true);
  }
}

function initialRows(items: PlatformItem[]): Record<string, Row> {
  return Object.fromEntries(
    items.map((i) => [i.key, { defaultValue: i.defaultOverride ?? '', min: i.minOverride?.toString() ?? '', max: i.maxOverride?.toString() ?? '' }]),
  );
}

function toInt(value: string): number | null {
  const n = Number.parseInt(value, 10);
  return value.trim() !== '' && Number.isFinite(n) ? n : null;
}

/** A row as the API change (empty fields = unset). */
export function toChange(item: PlatformItem, row: Row): PlatformChange {
  return {
    key: item.key,
    defaultValue: row.defaultValue.trim() ? row.defaultValue.trim() : null,
    min: item.type === 'Int' && item.scope === 'Agency' ? toInt(row.min) : null,
    max: item.type === 'Int' && item.scope === 'Agency' ? toInt(row.max) : null,
  };
}
