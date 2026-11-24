import { Component, OnInit, inject, input, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { Title } from '@angular/platform-browser';
import { toApiError } from '../../core/api/api-error';
import { PublicForm, PublicFormsApi } from '../../core/api/customization-api';
import { PRODUCT_NAME } from '../../core/brand';

/**
 * Public form (no sign-in): /f/:token. Visitors only see the form's own questions. A hidden "hp" field catches
 * simple bots; the server also limits requests per visitor and per form.
 */
@Component({
  selector: 'app-public-form-page',
  imports: [MatButtonModule, MatCheckboxModule, MatFormFieldModule, MatInputModule, MatSelectModule],
  styles: `
    :host {
      display: block;
      min-height: 100vh;
      background: var(--ah-bg);
      padding: 32px 16px;
    }
    .card {
      max-width: 640px;
      margin: 0 auto;
      background: var(--ah-surface, var(--mat-sys-surface));
      border: 1px solid var(--ah-outline);
      border-radius: 16px;
      padding: 24px;
    }
    h1 {
      font: var(--mat-sys-headline-small);
      margin: 0 0 8px;
    }
    .description {
      white-space: pre-line;
      color: var(--ah-muted);
      margin: 0 0 20px;
    }
    mat-form-field {
      width: 100%;
    }
    .check {
      display: block;
      margin: 0 0 16px;
    }
    .error {
      color: var(--ah-bad);
      font: var(--mat-sys-body-small);
      margin: -12px 0 12px;
    }
    .hp {
      position: absolute;
      left: -10000px;
      width: 1px;
      height: 1px;
      overflow: hidden;
    }
    .done {
      font: var(--mat-sys-title-medium);
    }
    footer {
      text-align: center;
      color: var(--ah-muted);
      font: var(--mat-sys-body-small);
      margin-top: 16px;
    }
  `,
  template: `
    <div class="card">
      @if (notFound()) {
        <h1>Form bulunamadı</h1>
        <p class="description">Bu form kapatılmış ya da bağlantı değişmiş olabilir.</p>
      } @else if (sent(); as message) {
        <h1>{{ form()?.name }}</h1>
        <p class="done" role="status">{{ message }}</p>
      } @else if (form(); as f) {
        <h1>{{ f.name }}</h1>
        @if (f.description) {
          <p class="description">{{ f.description }}</p>
        }
        <form (submit)="$event.preventDefault(); submit()" novalidate>
          @for (q of f.fields; track q.key) {
            @switch (q.type) {
              @case ('Checkbox') {
                <mat-checkbox class="check" [checked]="values()[q.key] === true" (change)="set(q.key, $event.checked)">
                  {{ q.label }}{{ q.required ? ' *' : '' }}
                </mat-checkbox>
              }
              @case ('Choice') {
                <mat-form-field appearance="outline">
                  <mat-label>{{ q.label }}</mat-label>
                  <mat-select [value]="values()[q.key] ?? null" (selectionChange)="set(q.key, $event.value)" [required]="q.required">
                    @for (o of q.options; track o) {
                      <mat-option [value]="o">{{ o }}</mat-option>
                    }
                  </mat-select>
                </mat-form-field>
              }
              @case ('LongText') {
                <mat-form-field appearance="outline">
                  <mat-label>{{ q.label }}</mat-label>
                  <textarea matInput rows="4" maxlength="4000" [placeholder]="q.placeholder ?? ''" [required]="q.required" (input)="set(q.key, $any($event.target).value)"></textarea>
                </mat-form-field>
              }
              @default {
                <mat-form-field appearance="outline">
                  <mat-label>{{ q.label }}</mat-label>
                  <input
                    matInput
                    [type]="inputType(q.type)"
                    [attr.inputmode]="q.type === 'Phone' ? 'tel' : null"
                    [attr.autocomplete]="q.type === 'Email' ? 'email' : q.type === 'Phone' ? 'tel' : null"
                    maxlength="200"
                    [placeholder]="q.placeholder ?? ''"
                    [required]="q.required"
                    (input)="set(q.key, $any($event.target).value)"
                  />
                </mat-form-field>
              }
            }
            @if (errors()['values.' + q.key]; as e) {
              <div class="error">{{ e.join(' ') }}</div>
            }
          }
          <div class="hp" aria-hidden="true">
            <label>Web siteniz <input tabindex="-1" autocomplete="off" [value]="hp()" (input)="hp.set($any($event.target).value)" /></label>
          </div>
          @if (generalError()) {
            <div class="error" style="margin: 0 0 12px" role="alert">{{ generalError() }}</div>
          }
          <button mat-flat-button type="submit" [disabled]="busy()">Gönder</button>
        </form>
      } @else {
        <p class="description">Yükleniyor…</p>
      }
    </div>
    <footer>{{ productName }} ile oluşturuldu</footer>
  `,
})
export class PublicFormPage implements OnInit {
  private readonly api = inject(PublicFormsApi);
  private readonly title = inject(Title);

  /** Route parameter. */
  readonly token = input.required<string>();

  protected readonly productName = PRODUCT_NAME;
  protected readonly form = signal<PublicForm | null>(null);
  protected readonly notFound = signal(false);
  protected readonly values = signal<Record<string, string | boolean | null>>({});
  protected readonly hp = signal('');
  protected readonly busy = signal(false);
  protected readonly errors = signal<Record<string, string[]>>({});
  protected readonly generalError = signal<string | null>(null);
  protected readonly sent = signal<string | null>(null);

  ngOnInit(): void {
    this.api.get(this.token()).subscribe({
      next: (form) => {
        this.form.set(form);
        this.title.setTitle(form.name);
      },
      error: () => this.notFound.set(true),
    });
  }

  protected inputType(type: string): string {
    switch (type) {
      case 'Email':
        return 'email';
      case 'Phone':
        return 'tel';
      case 'Number':
        return 'number';
      case 'Date':
        return 'date';
      default:
        return 'text';
    }
  }

  protected set(key: string, value: string | boolean | null): void {
    this.values.update((v) => ({ ...v, [key]: value === '' ? null : value }));
  }

  protected submit(): void {
    this.busy.set(true);
    this.generalError.set(null);
    this.api.submit(this.token(), this.values(), this.hp()).subscribe({
      next: (result) => {
        this.busy.set(false);
        this.sent.set(result.message);
      },
      error: (e: unknown) => {
        const apiError = toApiError(e, {
          400: 'Lütfen işaretli alanları kontrol edin.',
          404: 'Bu form artık kapalı.',
          429: 'Şu anda çok fazla başvuru var; lütfen biraz sonra tekrar deneyin.',
        });
        this.errors.set(apiError.fieldErrors);
        this.generalError.set(apiError.message);
        this.busy.set(false);
      },
    });
  }
}
