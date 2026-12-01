import { Component, DestroyRef, ElementRef, OnInit, computed, effect, inject, input, signal, viewChild } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { Title } from '@angular/platform-browser';
import { toApiError } from '../../core/api/api-error';
import { PublicForm, PublicFormsApi, UPLOAD_ACCEPT, UPLOAD_MAX_BYTES, publicLogoUrl } from '../../core/api/customization-api';
import { PRODUCT_NAME } from '../../core/brand';

interface Grecaptcha {
  render(element: HTMLElement, options: Record<string, unknown>): number;
  reset(widgetId?: number): void;
}

const RECAPTCHA_SCRIPT = 'https://www.google.com/recaptcha/api.js?render=explicit';

/** Loads Google's reCAPTCHA script once; resolves with the API when it is ready. */
function loadRecaptcha(): Promise<Grecaptcha> {
  const w = window as unknown as { grecaptcha?: Grecaptcha & { ready?: (cb: () => void) => void } };
  return new Promise((resolve, reject) => {
    const ready = () => (w.grecaptcha?.ready ? w.grecaptcha.ready(() => resolve(w.grecaptcha!)) : resolve(w.grecaptcha!));
    if (w.grecaptcha) {
      ready();
      return;
    }
    const script = document.createElement('script');
    script.src = RECAPTCHA_SCRIPT;
    script.async = true;
    script.onload = ready;
    script.onerror = () => reject(new Error('reCAPTCHA could not be loaded'));
    document.head.appendChild(script);
  });
}

/**
 * Public form (no sign-in): /f/:token. Visitors only see the form's own questions. A hidden "hp" field catches
 * simple bots; the server also limits requests per visitor and per form, and asks for a Google reCAPTCHA when the
 * platform has keys. With ?embed=1 the page is meant for an iframe: no page background or footer, and it tells the
 * parent window its height (ADR-052).
 */
@Component({
  selector: 'app-public-form-page',
  imports: [MatButtonModule, MatCheckboxModule, MatFormFieldModule, MatInputModule, MatSelectModule],
  host: { '[class.embedded]': 'embedded()' },
  styles: `
    :host {
      display: block;
      min-height: 100vh;
      background: var(--ah-bg);
      padding: 32px 16px;
    }
    :host(.embedded) {
      min-height: 0;
      background: transparent;
      padding: 8px;
    }
    :host(.embedded) .card {
      border: 0;
      padding: 8px;
      background: transparent;
    }
    .captcha {
      margin: 0 0 16px;
      min-height: 78px;
    }
    .logo {
      display: block;
      max-height: 64px;
      max-width: 200px;
      margin: 0 0 12px;
    }
    .file {
      display: grid;
      gap: 4px;
      margin: 0 0 16px;
    }
    .hint {
      color: var(--ah-muted);
      font: var(--mat-sys-body-small);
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
        @if (f.hasLogo) {
          <img class="logo" [src]="logoUrl" alt="" />
        }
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
              @case ('File') {
                <div class="file">
                  <label [for]="'f-' + q.key">{{ q.label }}{{ q.required ? ' *' : '' }}</label>
                  <input [id]="'f-' + q.key" type="file" [accept]="accept" (change)="pick(q.key, $event)" [disabled]="uploading()[q.key]" />
                  @if (uploading()[q.key]) {
                    <span class="hint">Yükleniyor…</span>
                  } @else if (fileNames()[q.key]; as fileName) {
                    <span class="hint" role="status">✓ {{ fileName }}</span>
                  } @else {
                    <span class="hint">PDF, resim, Word ya da Excel · en fazla 5 MB</span>
                  }
                </div>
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
          @if (f.captchaSiteKey) {
            <div class="captcha" #captcha></div>
          }
          @if (generalError()) {
            <div class="error" style="margin: 0 0 12px" role="alert">{{ generalError() }}</div>
          }
          <button mat-flat-button type="submit" [disabled]="busy()">Gönder</button>
        </form>
      } @else {
        <p class="description">Yükleniyor…</p>
      }
    </div>
    @if (!embedded()) {
      <footer>{{ productName }} ile oluşturuldu</footer>
    }
  `,
})
export class PublicFormPage implements OnInit {
  private readonly api = inject(PublicFormsApi);
  private readonly title = inject(Title);
  private readonly destroyRef = inject(DestroyRef);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  /** Route parameter. */
  readonly token = input.required<string>();
  /** Query parameter: "1" when the page is shown inside an iframe. */
  readonly embed = input<string | undefined>(undefined);
  protected readonly embedded = computed(() => this.embed() === '1');

  private readonly captchaHost = viewChild<ElementRef<HTMLElement>>('captcha');
  private readonly captchaToken = signal<string | null>(null);
  private widgetId: number | null = null;
  private grecaptcha: Grecaptcha | null = null;

  constructor() {
    // Draw the CAPTCHA once its container exists (the form is loaded and asks for it).
    effect(() => {
      const element = this.captchaHost()?.nativeElement;
      const siteKey = this.form()?.captchaSiteKey;
      if (!element || !siteKey || this.widgetId !== null) {
        return;
      }
      loadRecaptcha().then(
        (api) => {
          this.grecaptcha = api;
          this.widgetId = api.render(element, {
            sitekey: siteKey,
            callback: (token: string) => this.captchaToken.set(token),
            'expired-callback': () => this.captchaToken.set(null),
            'error-callback': () => this.captchaToken.set(null),
          });
        },
        () => this.generalError.set('Doğrulama bileşeni yüklenemedi; sayfayı yenileyip tekrar deneyin.'),
      );
    });

    // Inside an iframe, tell the parent page how tall the form is so it can resize the frame.
    effect(() => {
      if (!this.embedded() || typeof ResizeObserver === 'undefined' || window.parent === window) {
        return;
      }
      const post = () => window.parent.postMessage({ type: 'ah-form-height', height: Math.ceil(this.host.nativeElement.scrollHeight) }, '*');
      const observer = new ResizeObserver(post);
      observer.observe(this.host.nativeElement);
      this.destroyRef.onDestroy(() => observer.disconnect());
      post();
    });
  }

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

  protected readonly accept = UPLOAD_ACCEPT;
  protected readonly uploading = signal<Record<string, boolean>>({});
  protected readonly fileNames = signal<Record<string, string>>({});
  protected get logoUrl(): string {
    return publicLogoUrl(this.token());
  }

  /** Uploads the chosen file at once; the answer is the returned id (the server checks the content, not the name). */
  protected pick(key: string, event: Event): void {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    this.setError(key, null);
    if (!file) {
      this.set(key, null);
      this.fileNames.update((n) => ({ ...n, [key]: '' }));
      return;
    }
    if (file.size > UPLOAD_MAX_BYTES) {
      this.setError(key, 'Dosya en fazla 5 MB olabilir.');
      input.value = '';
      return;
    }
    this.uploading.update((u) => ({ ...u, [key]: true }));
    this.api.upload(this.token(), file).subscribe({
      next: (result) => {
        this.uploading.update((u) => ({ ...u, [key]: false }));
        this.set(key, result.fileId.replaceAll('-', ''));
        this.fileNames.update((n) => ({ ...n, [key]: result.name }));
      },
      error: (e: unknown) => {
        this.uploading.update((u) => ({ ...u, [key]: false }));
        input.value = '';
        this.set(key, null);
        this.fileNames.update((n) => ({ ...n, [key]: '' }));
        this.setError(key, toApiError(e, { 400: 'Yalnızca PDF, PNG, JPG, DOCX ve XLSX dosyaları kabul edilir (en fazla 5 MB).', 429: 'Şu anda çok fazla dosya yükleniyor; biraz sonra tekrar deneyin.' }).message);
      },
    });
  }

  private setError(key: string, message: string | null): void {
    this.errors.update((all) => {
      const next = { ...all };
      if (message) {
        next['values.' + key] = [message];
      } else {
        delete next['values.' + key];
      }
      return next;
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
    if (this.form()?.captchaSiteKey && !this.captchaToken()) {
      this.generalError.set('Lütfen "Ben robot değilim" kutusunu işaretleyin.');
      return;
    }
    this.busy.set(true);
    this.generalError.set(null);
    this.api.submit(this.token(), this.values(), this.hp(), this.captchaToken()).subscribe({
      next: (result) => {
        this.busy.set(false);
        this.sent.set(result.message);
      },
      error: (e: unknown) => {
        const apiError = toApiError(e, {
          400: 'Lütfen işaretli alanları kontrol edin.',
          404: 'Bu form artık kapalı.',
          429: 'Şu anda çok fazla başvuru var; lütfen biraz sonra tekrar deneyin.',
          503: 'Doğrulama servisine şu anda ulaşılamıyor; lütfen biraz sonra tekrar deneyin.',
        });
        this.errors.set(apiError.fieldErrors);
        this.generalError.set(apiError.message);
        this.busy.set(false);
        // A CAPTCHA answer works once: ask again after a failed attempt.
        this.captchaToken.set(null);
        if (this.widgetId !== null) {
          this.grecaptcha?.reset(this.widgetId);
        }
      },
    });
  }
}
