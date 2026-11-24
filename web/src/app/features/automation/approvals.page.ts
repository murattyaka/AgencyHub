import { Component, inject, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatButtonToggleModule } from '@angular/material/button-toggle';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { toApiError } from '../../core/api/api-error';
import { ApprovalItem, ApprovalStatus, ApprovalsApi, approvalStatusLabels, formatDateTime } from '../../core/api/automation-api';
import { Notifier } from '../../shared/notifier.service';
import { TimeAgoPipe } from '../../shared/time-ago';

/**
 * "Onaylarım": approval steps of Akış Stüdyosu workflows waiting for the user's decision. Members see requests
 * addressed to them; Owner/Admins also see the ones addressed to "Yöneticiler".
 */
@Component({
  selector: 'app-approvals-page',
  imports: [MatButtonModule, MatButtonToggleModule, MatFormFieldModule, MatInputModule, TimeAgoPipe],
  styles: `
    .list {
      display: grid;
      gap: 12px;
    }
    .item h2 {
      font: var(--mat-sys-title-medium);
      margin: 0 0 4px;
    }
    .meta {
      display: flex;
      flex-wrap: wrap;
      gap: 4px 14px;
      color: var(--ah-muted);
      font: var(--mat-sys-body-small);
    }
    .message {
      white-space: pre-line;
      margin: 10px 0;
    }
    .decide {
      display: flex;
      flex-wrap: wrap;
      gap: 8px 12px;
      align-items: flex-start;
      margin-top: 8px;
    }
    .decide mat-form-field {
      flex: 1 1 280px;
    }
    .pill {
      font: var(--mat-sys-label-small);
      padding: 2px 8px;
      border-radius: 999px;
      background: color-mix(in srgb, var(--ah-idle) 18%, transparent);
      color: var(--ah-muted);
    }
    .pill.Approved {
      background: color-mix(in srgb, var(--ah-good) 16%, transparent);
      color: var(--ah-good);
    }
    .pill.Rejected,
    .pill.Expired {
      background: color-mix(in srgb, var(--ah-bad) 14%, transparent);
      color: var(--ah-bad);
    }
    .pill.Pending {
      background: color-mix(in srgb, var(--ah-warn) 16%, transparent);
      color: var(--ah-warn);
    }
  `,
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <h1>Onaylarım</h1>
          <div class="subtitle">Akış Stüdyosu'ndaki akışlar burada kararınızı bekler. Onaylarsanız akış devam eder; reddederseniz durur.</div>
        </div>
        <mat-button-toggle-group [value]="view()" (change)="setView($event.value)" aria-label="Görünüm">
          <mat-button-toggle value="pending">Bekleyenler</mat-button-toggle>
          <mat-button-toggle value="all">Tümü</mat-button-toggle>
        </mat-button-toggle-group>
      </header>

      @if (loaded() && items().length === 0) {
        <div class="panel">
          <p class="muted" style="margin: 0">{{ view() === 'pending' ? 'Kararınızı bekleyen bir onay yok.' : 'Henüz onay isteği yok.' }}</p>
        </div>
      }

      <div class="list">
        @for (a of items(); track a.id) {
          <article class="panel item">
            <h2>{{ a.title }}</h2>
            <div class="meta">
              <span class="pill" [class]="a.status">{{ statusLabel(a.status) }}</span>
              <span>Akış: {{ a.workflowName }}</span>
              <span>Onaylayacak: {{ a.approverName }}</span>
              <span>İstendi: {{ a.requestedAtUtc | timeAgo }}</span>
              @if (a.status === 'Pending') {
                <span>Son karar: {{ dateTime(a.expiresAtUtc) }}</span>
              }
              @if (a.decidedByName) {
                <span>Karar veren: {{ a.decidedByName }} · {{ dateTime(a.decidedAtUtc) }}</span>
              }
            </div>
            @if (a.message) {
              <p class="message">{{ a.message }}</p>
            }
            @if (a.comment) {
              <p class="message"><strong>Not:</strong> {{ a.comment }}</p>
            }
            @if (a.canDecide) {
              <div class="decide">
                <mat-form-field appearance="outline">
                  <mat-label>Not (isteğe bağlı)</mat-label>
                  <input matInput [value]="comments()[a.id] ?? ''" (input)="setComment(a.id, $any($event.target).value)" maxlength="500" />
                </mat-form-field>
                <button mat-flat-button type="button" (click)="decide(a, true)" [disabled]="busy()">Onayla</button>
                <button mat-stroked-button type="button" (click)="decide(a, false)" [disabled]="busy()">Reddet</button>
              </div>
            } @else if (a.status === 'Pending') {
              <p class="muted" style="margin: 8px 0 0">Bu isteğe yalnızca {{ a.approverName }} karar verebilir.</p>
            }
          </article>
        }
      </div>
    </section>
  `,
})
export class ApprovalsPage {
  private readonly api = inject(ApprovalsApi);
  private readonly notifier = inject(Notifier);

  protected readonly items = signal<ApprovalItem[]>([]);
  protected readonly view = signal<'pending' | 'all'>('pending');
  protected readonly comments = signal<Record<string, string>>({});
  protected readonly loaded = signal(false);
  protected readonly busy = signal(false);
  protected readonly dateTime = formatDateTime;

  constructor() {
    this.load();
  }

  protected statusLabel(status: ApprovalStatus): string {
    return approvalStatusLabels[status];
  }

  protected setView(view: 'pending' | 'all'): void {
    this.view.set(view);
    this.load();
  }

  protected setComment(id: string, value: string): void {
    this.comments.update((c) => ({ ...c, [id]: value }));
  }

  protected decide(item: ApprovalItem, approve: boolean): void {
    this.busy.set(true);
    const comment = this.comments()[item.id]?.trim() || null;
    this.api.decide(item.id, approve, comment).subscribe({
      next: () => {
        this.busy.set(false);
        this.notifier.success(approve ? 'Onaylandı; akış yarım dakika içinde devam eder.' : 'Reddedildi; akış durduruldu.');
        this.load();
      },
      error: (e: unknown) => {
        this.busy.set(false);
        this.notifier.error(toApiError(e));
        this.load();
      },
    });
  }

  private load(): void {
    this.api.list(this.view()).subscribe({
      next: (items) => {
        this.items.set(items);
        this.loaded.set(true);
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }
}
