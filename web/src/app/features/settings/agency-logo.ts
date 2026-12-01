import { Component, OnInit, inject, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { toApiError } from '../../core/api/api-error';
import { LOGO_MAX_BYTES, SettingsApi } from '../../core/api/settings-api';
import { Notifier } from '../../shared/notifier.service';

/** The agency logo (PNG or JPG, up to 512 KB): shown on the public pages of the agency's forms (ADR-052). */
@Component({
  selector: 'app-agency-logo',
  imports: [MatButtonModule],
  styles: `
    .row {
      display: flex;
      gap: 16px;
      align-items: center;
      flex-wrap: wrap;
    }
    img {
      max-height: 64px;
      max-width: 200px;
      border: 1px solid var(--ah-outline);
      border-radius: 8px;
      padding: 4px;
      background: #fff;
    }
    .none {
      color: var(--ah-muted);
    }
  `,
  template: `
    <div class="panel" style="margin-bottom: 16px">
      <h2 style="margin: 0 0 4px">Logo</h2>
      <p class="meta">Herkese açık form sayfalarında başlığın üstünde görünür. PNG ya da JPG, en fazla 512 KB.</p>
      <div class="row">
        @if (url(); as src) {
          <img [src]="src" alt="Ajans logosu" />
        } @else {
          <span class="none">Henüz logo yüklenmedi.</span>
        }
        <input #picker type="file" accept=".png,.jpg,.jpeg" hidden (change)="pick($event)" />
        <button mat-stroked-button type="button" (click)="picker.click()" [disabled]="busy()">{{ url() ? 'Değiştir' : 'Logo yükle' }}</button>
        @if (url()) {
          <button mat-button type="button" (click)="remove()" [disabled]="busy()">Kaldır</button>
        }
      </div>
    </div>
  `,
})
export class AgencyLogo implements OnInit {
  private readonly api = inject(SettingsApi);
  private readonly notifier = inject(Notifier);

  protected readonly url = signal<string | null>(null);
  protected readonly busy = signal(false);

  ngOnInit(): void {
    this.refresh();
  }

  protected pick(event: Event): void {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    input.value = '';
    if (!file) {
      return;
    }
    if (file.size > LOGO_MAX_BYTES) {
      this.notifier.error('Logo en fazla 512 KB olabilir.');
      return;
    }
    this.busy.set(true);
    this.api.uploadLogo(file).subscribe({
      next: () => {
        this.busy.set(false);
        this.notifier.success('Logo kaydedildi.');
        this.refresh();
      },
      error: (e: unknown) => {
        this.busy.set(false);
        this.notifier.error(toApiError(e, { 400: 'Logo PNG ya da JPG olmalı (en fazla 512 KB).', 413: 'Logo en fazla 512 KB olabilir.' }));
      },
    });
  }

  protected remove(): void {
    this.busy.set(true);
    this.api.deleteLogo().subscribe({
      next: () => {
        this.busy.set(false);
        this.release();
        this.notifier.success('Logo kaldırıldı.');
      },
      error: (e: unknown) => {
        this.busy.set(false);
        this.notifier.error(toApiError(e));
      },
    });
  }

  private refresh(): void {
    this.api.logo().subscribe({
      next: (blob) => {
        this.release();
        this.url.set(URL.createObjectURL(blob));
      },
      error: () => this.release(),
    });
  }

  private release(): void {
    const old = this.url();
    if (old) {
      URL.revokeObjectURL(old);
    }
    this.url.set(null);
  }
}
