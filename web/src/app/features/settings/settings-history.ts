import { DatePipe } from '@angular/common';
import { Component, OnInit, inject, input, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { toApiError } from '../../core/api/api-error';
import { SettingAuditItem, SettingsApi, auditValue } from '../../core/api/settings-api';
import { Notifier } from '../../shared/notifier.service';

/** Who changed which setting (or the logo), when, from what to what. The last 100 changes of this agency. */
@Component({
  selector: 'app-settings-history',
  imports: [DatePipe, MatButtonModule],
  styles: `
    table {
      width: 100%;
      border-collapse: collapse;
    }
    th,
    td {
      text-align: left;
      padding: 6px 8px;
      border-bottom: 1px solid var(--ah-outline);
      vertical-align: top;
    }
    th {
      font: var(--mat-sys-label-large);
    }
    .arrow {
      color: var(--ah-muted);
    }
    .scroll {
      overflow-x: auto;
    }
  `,
  template: `
    <div class="panel">
      <div class="bar" style="display: flex; align-items: center">
        <h2 style="margin: 0">{{ scope() === 'platform' ? 'Platform değişiklik geçmişi' : 'Değişiklik geçmişi' }}</h2>
        <span style="flex: 1 1 auto"></span>
        <button mat-button type="button" (click)="load()">Yenile</button>
      </div>
      @if (loaded() && items().length === 0) {
        <p class="muted">Henüz kayıtlı bir değişiklik yok.</p>
      }
      @if (items().length > 0) {
        <div class="scroll">
          <table>
            <thead>
              <tr>
                <th>Zaman</th>
                <th>Kim</th>
                <th>Ayar</th>
                <th>Değişiklik</th>
              </tr>
            </thead>
            <tbody>
              @for (i of items(); track $index) {
                <tr>
                  <td>{{ i.changedAtUtc | date: 'dd.MM.yyyy HH:mm' }}</td>
                  <td>{{ i.changedBy ?? '—' }}</td>
                  <td>{{ i.label }}</td>
                  <td>{{ value(i, i.oldValue) }} <span class="arrow">→</span> {{ value(i, i.newValue) }}</td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      }
    </div>
  `,
})
export class SettingsHistory implements OnInit {
  private readonly api = inject(SettingsApi);
  private readonly notifier = inject(Notifier);

  /** "agency": this agency's settings and logo; "platform": platform defaults and bounds (platform administrators). */
  readonly scope = input<'agency' | 'platform'>('agency');

  protected readonly items = signal<SettingAuditItem[]>([]);
  protected readonly loaded = signal(false);

  ngOnInit(): void {
    this.load();
  }

  /** The logo is a file, not a parameter: "no value" reads "yok" there instead of "varsayılan". */
  protected value(item: SettingAuditItem, v: string | null): string {
    return item.key === 'appearance.logo' && (v === null || v === '') ? 'yok' : auditValue(v);
  }

  protected load(): void {
    (this.scope() === 'platform' ? this.api.platformAudit() : this.api.audit()).subscribe({
      next: (items) => {
        this.items.set(items);
        this.loaded.set(true);
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }
}
