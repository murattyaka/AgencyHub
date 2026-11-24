import { Component, inject, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { RouterLink } from '@angular/router';
import { toApiError } from '../../core/api/api-error';
import { FormDetail, FormsApi, publicFormUrl } from '../../core/api/customization-api';
import { Notifier } from '../../shared/notifier.service';
import { TimeAgoPipe } from '../../shared/time-ago';

/** Formlar (Owner/Admin): public forms such as a client request form (ADR-046). */
@Component({
  selector: 'app-forms-page',
  imports: [MatButtonModule, RouterLink, TimeAgoPipe],
  styles: `
    .list {
      display: grid;
      gap: 12px;
    }
    .item {
      display: grid;
      grid-template-columns: 1fr auto;
      gap: 8px 16px;
      align-items: center;
    }
    .item h2 {
      font: var(--mat-sys-title-medium);
      margin: 0;
    }
    .item h2 a {
      color: inherit;
      text-decoration: none;
    }
    .meta {
      display: flex;
      flex-wrap: wrap;
      gap: 4px 14px;
      color: var(--ah-muted);
      font: var(--mat-sys-body-small);
      margin-top: 4px;
    }
    .pill {
      font: var(--mat-sys-label-small);
      padding: 2px 8px;
      border-radius: 999px;
      background: color-mix(in srgb, var(--ah-idle) 18%, transparent);
    }
    .pill.on {
      background: color-mix(in srgb, var(--ah-good) 16%, transparent);
      color: var(--ah-good);
    }
  `,
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <h1>Formlar</h1>
          <div class="subtitle">Kod yazmadan herkese açık form oluşturun (ör. müşteri talep formu). Gelen başvurular burada listelenir, isterseniz CRM'e aday olarak düşer ve Akış Stüdyosu'nu tetikler.</div>
        </div>
        <a mat-flat-button routerLink="/forms/new">Yeni form</a>
      </header>

      @if (loaded() && forms().length === 0) {
        <div class="panel"><p class="muted" style="margin: 0">Henüz form yok.</p></div>
      }
      <div class="list">
        @for (f of forms(); track f.id) {
          <div class="panel item">
            <div>
              <h2><a [routerLink]="['/forms', f.id]">{{ f.name }}</a></h2>
              <div class="meta">
                <span class="pill" [class.on]="f.isPublished">{{ f.isPublished ? 'Yayında' : 'Kapalı' }}</span>
                <span>{{ f.fields.length }} soru</span>
                <span>{{ f.submissionCount }} başvuru</span>
                @if (f.lastSubmissionAtUtc) {
                  <span>Son: {{ f.lastSubmissionAtUtc | timeAgo }}</span>
                }
                @if (f.createLead) {
                  <span>CRM'e aday açar</span>
                }
              </div>
            </div>
            <div>
              @if (f.isPublished) {
                <a mat-button [href]="link(f)" target="_blank" rel="noopener">Formu aç</a>
              }
              <a mat-stroked-button [routerLink]="['/forms', f.id]">Düzenle</a>
            </div>
          </div>
        }
      </div>
    </section>
  `,
})
export class FormsPage {
  private readonly api = inject(FormsApi);
  private readonly notifier = inject(Notifier);

  protected readonly forms = signal<FormDetail[]>([]);
  protected readonly loaded = signal(false);

  constructor() {
    this.api.list().subscribe({
      next: (forms) => {
        this.forms.set(forms);
        this.loaded.set(true);
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  protected link(form: FormDetail): string {
    return publicFormUrl(window.location.origin, form.publicToken);
  }
}
