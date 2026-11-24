import { Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatDialog } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { filter, switchMap } from 'rxjs';
import { toApiError } from '../../core/api/api-error';
import { Channel, ChannelKind, IntegrationsApi, NotificationEvent, eventLabels, parseEvents } from '../../core/api/integrations-api';
import { confirm } from '../../shared/confirm-dialog';
import { applyServerErrors, controlError } from '../../shared/form-errors';
import { Notifier } from '../../shared/notifier.service';
import { TimeAgoPipe } from '../../shared/time-ago';

const SELECTABLE_EVENTS: NotificationEvent[] = ['SiteDown', 'SiteRecovered', 'Report', 'Automation'];

@Component({
  selector: 'app-integrations-page',
  imports: [ReactiveFormsModule, MatButtonModule, MatCheckboxModule, MatFormFieldModule, MatInputModule, MatSelectModule, TimeAgoPipe],
  styles: `
    .grid {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(320px, 1fr));
      gap: 16px;
      align-items: start;
    }
    .card {
      border: 1px solid var(--ah-border);
      border-radius: 12px;
      padding: 16px 20px;
    }
    .card h2 {
      font-size: 1.05rem;
      margin: 0 0 8px;
    }
    form {
      display: flex;
      flex-direction: column;
      gap: 4px;
    }
    .events {
      display: flex;
      flex-wrap: wrap;
      gap: 4px 16px;
      margin-bottom: 8px;
    }
    .channels {
      list-style: none;
      padding: 0;
      margin: 0;
      display: grid;
      gap: 10px;
    }
    .channel {
      border: 1px solid var(--ah-border);
      border-radius: 10px;
      padding: 10px 14px;
    }
    .channel .head {
      display: flex;
      justify-content: space-between;
      gap: 8px;
      flex-wrap: wrap;
      align-items: center;
    }
    .error {
      color: var(--ah-bad);
    }
    .status {
      list-style: none;
      padding: 0;
      margin: 0;
      display: grid;
      gap: 10px;
    }
    .status li {
      display: grid;
      grid-template-columns: 1fr auto;
      gap: 4px 12px;
    }
    .pill {
      font: var(--mat-sys-label-small);
      padding: 2px 8px;
      border-radius: 999px;
      background: color-mix(in srgb, var(--ah-muted) 15%, transparent);
      align-self: start;
    }
    .pill.ok {
      background: color-mix(in srgb, var(--ah-good) 18%, transparent);
      color: var(--ah-good);
    }
    .help {
      font: var(--mat-sys-body-small);
      color: var(--ah-muted);
    }
  `,
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <h1>Entegrasyonlar</h1>
          <div class="subtitle">Bildirim kanalları ve dış servis bağlantıları. Webhook adresleri ve bot anahtarları şifreli saklanır; kaydedildikten sonra bir daha gösterilmez.</div>
        </div>
      </header>

      <div class="grid">
        <div class="card">
          <h2>Bildirim kanalları</h2>
          @if (channels().length === 0) {
            <p class="muted">Henüz kanal yok. Kesinti bildirimleri şu anda yalnızca e-posta ile gidiyor.</p>
          }
          <ul class="channels">
            @for (c of channels(); track c.id) {
              <li class="channel">
                <div class="head">
                  <strong>{{ c.name }}</strong>
                  <span class="pill" [class.ok]="c.isEnabled">{{ c.kind }} · {{ c.isEnabled ? 'açık' : 'kapalı' }}</span>
                </div>
                <div class="help">{{ c.target }} · {{ describe(c.events) }}</div>
                @if (c.lastError) {
                  <div class="error">Son gönderim başarısız: {{ c.lastError }}</div>
                } @else if (c.lastSentAtUtc) {
                  <div class="help">Son başarılı gönderim {{ c.lastSentAtUtc | timeAgo }}</div>
                }
                <div>
                  <button mat-button type="button" (click)="test(c)">Test mesajı gönder</button>
                  <button mat-button type="button" (click)="toggle(c)">{{ c.isEnabled ? 'Kapat' : 'Aç' }}</button>
                  <button mat-button type="button" (click)="remove(c)">Sil</button>
                </div>
              </li>
            }
          </ul>
        </div>

        <div class="card">
          <h2>Yeni kanal</h2>
          <form [formGroup]="form" (ngSubmit)="create()" novalidate>
            <mat-form-field appearance="outline">
              <mat-label>Tür</mat-label>
              <mat-select formControlName="kind">
                <mat-option value="Teams">Microsoft Teams</mat-option>
                <mat-option value="Telegram">Telegram</mat-option>
              </mat-select>
            </mat-form-field>
            <mat-form-field appearance="outline">
              <mat-label>Ad</mat-label>
              <input matInput formControlName="name" maxlength="100" required />
              <mat-error>{{ err('name') }}</mat-error>
            </mat-form-field>

            @if (form.controls.kind.value === 'Teams') {
              <mat-form-field appearance="outline">
                <mat-label>Webhook adresi</mat-label>
                <input matInput formControlName="webhookUrl" type="url" autocomplete="off" />
                <mat-error>{{ err('webhookUrl') }}</mat-error>
              </mat-form-field>
              <p class="help">
                Teams kanalında <em>Workflows → “Bir webhook isteği alındığında kanala gönder”</em> akışını oluşturun ve verdiği adresi yapıştırın.
                Yalnızca Microsoft alan adları (webhook.office.com, logic.azure.com, powerplatform.com) kabul edilir.
              </p>
            } @else {
              <mat-form-field appearance="outline">
                <mat-label>Bot anahtarı (token)</mat-label>
                <input matInput formControlName="botToken" type="password" autocomplete="off" />
                <mat-error>{{ err('botToken') }}</mat-error>
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>Sohbet kimliği (chat id)</mat-label>
                <input matInput formControlName="chatId" autocomplete="off" />
                <mat-error>{{ err('chatId') }}</mat-error>
              </mat-form-field>
              <p class="help">&#64;BotFather ile bot oluşturun, botu gruba ekleyin; grup kimliği genellikle -100 ile başlar.</p>
            }

            <div class="events">
              @for (e of selectable; track e) {
                <mat-checkbox [checked]="selected().includes(e)" (change)="toggleEvent(e, $event.checked)">{{ labels[e] }}</mat-checkbox>
              }
            </div>
            <div><button mat-flat-button type="submit" [disabled]="busy()">Kanalı ekle</button></div>
          </form>
        </div>

        <div class="card">
          <h2>Dış servisler</h2>
          <ul class="status">
            <li>
              <span><strong>Google PageSpeed Insights</strong><br /><span class="help">Performans testleri. Anahtar sunucu ortam değişkeninde: Performance__PageSpeedApiKey.</span></span>
              <span class="pill ok">bağlı</span>
            </li>
            <li>
              <span><strong>Google Analytics 4 ve Search Console</strong><br /><span class="help">Trafik ve indeks verileri – Trafik sayfasından bağlanır.</span></span>
              <span class="pill">Trafik sayfası</span>
            </li>
            <li>
              <span><strong>Microsoft Clarity</strong><br /><span class="help">Isı haritaları ve oturum metrikleri – Trafik sayfasından proje başına bağlanır.</span></span>
              <span class="pill">Trafik sayfası</span>
            </li>
            <li>
              <span><strong>E-posta (SMTP)</strong><br /><span class="help">Davet, görev ve kesinti e-postaları. Sunucu ayarı: Email__SmtpHost.</span></span>
              <span class="pill">sunucu ayarı</span>
            </li>
          </ul>
        </div>
      </div>
    </section>
  `,
})
export class IntegrationsPage {
  private readonly api = inject(IntegrationsApi);
  private readonly notifier = inject(Notifier);
  private readonly dialog = inject(MatDialog);

  protected readonly labels = eventLabels;
  protected readonly selectable = SELECTABLE_EVENTS;
  protected readonly channels = signal<Channel[]>([]);
  protected readonly selected = signal<NotificationEvent[]>(['SiteDown', 'SiteRecovered']);
  protected readonly busy = signal(false);

  protected readonly form = inject(FormBuilder).nonNullable.group({
    kind: ['Teams' as ChannelKind],
    name: ['', [Validators.required, Validators.maxLength(100)]],
    webhookUrl: [''],
    botToken: [''],
    chatId: [''],
  });

  constructor() {
    this.load();
  }

  protected err(name: string): string | null {
    return controlError(this.form.get(name));
  }

  protected describe(events: string): string {
    return parseEvents(events).map((e) => eventLabels[e]).join(', ');
  }

  protected toggleEvent(event: NotificationEvent, on: boolean): void {
    this.selected.update((list) => (on ? [...new Set([...list, event])] : list.filter((e) => e !== event)));
  }

  protected create(): void {
    if (this.form.invalid || this.selected().length === 0) {
      this.form.markAllAsTouched();
      if (this.selected().length === 0) {
        this.notifier.error('En az bir olay seçin.');
      }
      return;
    }

    const v = this.form.getRawValue();
    this.busy.set(true);
    this.api
      .create({
        name: v.name,
        kind: v.kind,
        events: this.selected().join(', '),
        isEnabled: true,
        webhookUrl: v.kind === 'Teams' ? v.webhookUrl : null,
        botToken: v.kind === 'Telegram' ? v.botToken : null,
        chatId: v.kind === 'Telegram' ? v.chatId : null,
      })
      .subscribe({
        next: () => {
          this.notifier.success('Kanal eklendi. “Test mesajı gönder” ile deneyin.');
          this.form.reset({ kind: v.kind, name: '', webhookUrl: '', botToken: '', chatId: '' });
          this.busy.set(false);
          this.load();
        },
        error: (e: unknown) => {
          const apiError = toApiError(e);
          applyServerErrors(this.form, apiError);
          this.notifier.error(apiError);
          this.busy.set(false);
        },
      });
  }

  protected test(channel: Channel): void {
    this.api.test(channel.id).subscribe({
      next: (r) => {
        if (r.success) {
          this.notifier.success('Test mesajı gönderildi.');
        } else {
          this.notifier.error(r.error ?? 'Gönderilemedi.');
        }
        this.load();
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  protected toggle(channel: Channel): void {
    this.api.update(channel.id, { name: channel.name, kind: channel.kind, events: channel.events, isEnabled: !channel.isEnabled }).subscribe({
      next: () => this.load(),
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  protected remove(channel: Channel): void {
    confirm(this.dialog, { title: 'Kanalı sil', message: `"${channel.name}" kanalı silinecek.`, confirmText: 'Sil' })
      .pipe(
        filter(Boolean),
        switchMap(() => this.api.delete(channel.id)),
      )
      .subscribe({
        next: () => this.load(),
        error: (e: unknown) => this.notifier.error(toApiError(e)),
      });
  }

  private load(): void {
    this.api.channels().subscribe({
      next: (c) => this.channels.set(c),
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }
}
