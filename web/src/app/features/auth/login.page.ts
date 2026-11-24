import { Component, inject, input, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { Router, RouterLink } from '@angular/router';
import { toApiError } from '../../core/api/api-error';
import { AuthService } from '../../core/auth/auth.service';
import { controlError } from '../../shared/form-errors';

@Component({
  selector: 'app-login-page',
  imports: [ReactiveFormsModule, RouterLink, MatFormFieldModule, MatInputModule, MatButtonModule],
  styleUrl: './auth-card.scss',
  template: `
    <div class="card">
      <div class="brand"><img src="brand/icon-192.png" alt="" width="40" height="40" />Yaka Yazılım</div>

      @if (mfaToken()) {
        <h1>İki adımlı doğrulama</h1>
        <p class="muted">Doğrulayıcı uygulamanızdaki 6 haneli kodu girin. Telefonunuz yanınızda değilse kurtarma kodlarınızdan birini kullanabilirsiniz.</p>
        @if (error()) {
          <p class="form-error" role="alert">{{ error() }}</p>
        }
        <form [formGroup]="mfaForm" (ngSubmit)="submitMfa()" novalidate>
          <mat-form-field appearance="outline">
            <mat-label>Doğrulama kodu</mat-label>
            <input matInput formControlName="code" autocomplete="one-time-code" inputmode="text" required />
            <mat-hint>Örn. 123456 veya ABCDE-FGHIJ</mat-hint>
          </mat-form-field>
          <button mat-flat-button class="submit" type="submit" [disabled]="busy()">
            {{ busy() ? 'Doğrulanıyor…' : 'Doğrula ve giriş yap' }}
          </button>
        </form>
        <p class="alt muted"><a href="" (click)="$event.preventDefault(); cancelMfa()">Farklı hesapla giriş yap</a></p>
      } @else {
        <h1>Giriş yap</h1>

        @if (expired()) {
          <p class="notice" role="status">Oturumunuz sona erdi. Lütfen tekrar giriş yapın.</p>
        }
        @if (registered()) {
          <p class="notice" role="status">Ajansınız oluşturuldu. Şimdi giriş yapabilirsiniz.</p>
        }
        @if (joined()) {
          <p class="notice" role="status">Davet kabul edildi. Şimdi giriş yapabilirsiniz.</p>
        }
        @if (passwordChanged()) {
          <p class="notice" role="status">Parolanız değişti ve tüm oturumlar kapatıldı. Yeni parolanızla giriş yapın.</p>
        }
        @if (error()) {
          <p class="form-error" role="alert">{{ error() }}</p>
        }

        <form [formGroup]="form" (ngSubmit)="submit()" novalidate>
          <mat-form-field appearance="outline">
            <mat-label>E-posta</mat-label>
            <input matInput formControlName="email" type="email" autocomplete="username" required />
            <mat-error>{{ err('email') }}</mat-error>
          </mat-form-field>

          <mat-form-field appearance="outline">
            <mat-label>Parola</mat-label>
            <input matInput formControlName="password" type="password" autocomplete="current-password" required />
            <mat-error>{{ err('password') }}</mat-error>
          </mat-form-field>

          @if (needsAgency()) {
            <mat-form-field appearance="outline">
              <mat-label>Ajans kimliği</mat-label>
              <input matInput formControlName="agencyId" autocomplete="off" />
              <mat-hint>Birden fazla ajansa üyesiniz; giriş yapmak istediğiniz ajansın kimliğini girin.</mat-hint>
            </mat-form-field>
          }

          <button mat-flat-button class="submit" type="submit" [disabled]="busy()">
            {{ busy() ? 'Giriş yapılıyor…' : 'Giriş yap' }}
          </button>
        </form>

        <p class="alt muted">Ajansınız yok mu? <a routerLink="/register">Ajans kaydı oluşturun</a></p>
      }
    </div>
  `,
})
export class LoginPage {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);

  /** Bound from the query string (withComponentInputBinding). */
  readonly returnUrl = input<string>();
  readonly expired = input<string>();
  readonly registered = input<string>();
  readonly joined = input<string>();
  readonly passwordChanged = input<string>();
  readonly email = input<string>();

  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly needsAgency = signal(false);
  /** Set after a correct password on an account with two-factor authentication. Memory only. */
  protected readonly mfaToken = signal<string | null>(null);

  private readonly fb = inject(FormBuilder).nonNullable;
  protected readonly form = this.fb.group({
    email: ['', [Validators.required, Validators.maxLength(256)]],
    password: ['', [Validators.required, Validators.maxLength(128)]],
    agencyId: [''],
  });
  protected readonly mfaForm = this.fb.group({
    code: ['', [Validators.required, Validators.maxLength(32)]],
  });

  constructor() {
    queueMicrotask(() => {
      const email = this.email();
      if (email) {
        this.form.controls.email.setValue(email);
      }
    });
  }

  protected err(name: string): string | null {
    return controlError(this.form.get(name));
  }

  protected submit(): void {
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }

    const { email, password, agencyId } = this.form.getRawValue();
    this.busy.set(true);
    this.error.set(null);

    this.auth.login(email, password, agencyId).subscribe({
      next: (result) => {
        if ('mfaRequired' in result) {
          this.mfaToken.set(result.mfaToken);
          this.form.controls.password.reset('');
          this.busy.set(false);
          return;
        }
        void this.router.navigateByUrl(safeReturnUrl(this.returnUrl()));
      },
      error: (e: unknown) => {
        const apiError = toApiError(e, {
          401: 'E-posta veya parola hatalı ya da hesabınız geçici olarak kilitlendi.',
          403: 'Bu ajansa erişiminiz yok veya üyeliğiniz pasif.',
          422: 'Birden fazla ajansa üyesiniz. Lütfen ajans kimliğini girin.',
        });
        if (apiError.status === 422) {
          this.needsAgency.set(true);
        }
        this.error.set(apiError.message);
        this.busy.set(false);
      },
    });
  }

  protected submitMfa(): void {
    const token = this.mfaToken();
    if (!token || this.mfaForm.invalid) {
      this.mfaForm.markAllAsTouched();
      return;
    }

    this.busy.set(true);
    this.error.set(null);
    this.auth.completeMfa(token, this.mfaForm.getRawValue().code.trim()).subscribe({
      next: () => void this.router.navigateByUrl(safeReturnUrl(this.returnUrl())),
      error: (e: unknown) => {
        const apiError = toApiError(e, {
          401: 'Kod geçersiz, süresi dolmuş veya daha önce kullanılmış. Çok sayıda hatalı denemede hesap 15 dakika kilitlenir.',
        });
        this.error.set(apiError.message);
        this.mfaForm.reset();
        this.busy.set(false);
      },
    });
  }

  protected cancelMfa(): void {
    this.mfaToken.set(null);
    this.error.set(null);
    this.mfaForm.reset();
  }
}

/** Only same-app relative paths: prevents open redirects via ?returnUrl=https://evil.example. */
export function safeReturnUrl(value: string | undefined): string {
  return value && value.startsWith('/') && !value.startsWith('//') && !value.startsWith('/\\') ? value : '/';
}
