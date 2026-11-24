import { HttpClient } from '@angular/common/http';
import { Component, inject, signal } from '@angular/core';
import { AbstractControl, FormBuilder, ReactiveFormsModule, ValidationErrors, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { Observable } from 'rxjs';
import { MfaSetup, MfaStatus, RecoveryCodes } from '../../core/api/api-models';
import { toApiError } from '../../core/api/api-error';
import { AuthService } from '../../core/auth/auth.service';
import { applyServerErrors, controlError } from '../../shared/form-errors';
import { Notifier } from '../../shared/notifier.service';

function newPasswordsMatch(group: AbstractControl): ValidationErrors | null {
  const password = group.get('newPassword');
  const confirm = group.get('confirmPassword');
  if (password && confirm && confirm.value && password.value !== confirm.value) {
    confirm.setErrors({ ...(confirm.errors ?? {}), mismatch: true });
  } else if (confirm?.hasError('mismatch')) {
    const { mismatch: _removed, ...rest } = confirm.errors ?? {};
    confirm.setErrors(Object.keys(rest).length > 0 ? rest : null);
  }
  return null;
}

/** Self-service account security: profile, password, two-factor authentication. Available to every role. */
@Component({
  selector: 'app-account-page',
  imports: [ReactiveFormsModule, MatFormFieldModule, MatInputModule, MatButtonModule],
  styles: `
    .grid {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(320px, 1fr));
      gap: 16px;
      align-items: start;
    }
    .card {
      background: var(--ah-surface, transparent);
      border: 1px solid var(--ah-border, rgba(127, 127, 127, 0.25));
      border-radius: 12px;
      padding: 20px;
    }
    .card h2 {
      font-size: 1.05rem;
      margin: 0 0 12px;
    }
    form {
      display: flex;
      flex-direction: column;
      gap: 4px;
    }
    .secret {
      font-family: ui-monospace, Consolas, monospace;
      font-size: 1.05rem;
      letter-spacing: 0.08em;
      word-break: break-all;
      padding: 10px 12px;
      border-radius: 8px;
      background: var(--ah-surface-2, rgba(127, 127, 127, 0.1));
      user-select: all;
    }
    .codes {
      display: grid;
      grid-template-columns: repeat(2, max-content);
      gap: 6px 24px;
      font-family: ui-monospace, Consolas, monospace;
      font-size: 1rem;
      padding: 12px 16px;
      border-radius: 8px;
      background: var(--ah-surface-2, rgba(127, 127, 127, 0.1));
      margin: 8px 0;
    }
    .warning {
      color: var(--ah-warning, #9a6700);
    }
    .row {
      display: flex;
      gap: 8px;
      flex-wrap: wrap;
      margin-top: 8px;
    }
    ol {
      padding-left: 20px;
      margin: 0 0 12px;
    }
    ol li {
      margin-bottom: 6px;
    }
  `,
  template: `
    <section class="page">
      <header class="page-header"><h1>Hesabım</h1></header>

      <div class="grid">
        <div class="card">
          <h2>Profil</h2>
          <form [formGroup]="profileForm" (ngSubmit)="saveProfile()" novalidate>
            <mat-form-field appearance="outline">
              <mat-label>E-posta</mat-label>
              <input matInput [value]="auth.user()?.email ?? ''" disabled />
            </mat-form-field>
            <mat-form-field appearance="outline">
              <mat-label>Adınız soyadınız</mat-label>
              <input matInput formControlName="displayName" autocomplete="name" required />
              <mat-error>{{ err(profileForm, 'displayName') }}</mat-error>
            </mat-form-field>
            <div><button mat-flat-button type="submit" [disabled]="busy() || profileForm.pristine">Kaydet</button></div>
          </form>
        </div>

        <div class="card">
          <h2>Parola</h2>
          <form [formGroup]="passwordForm" (ngSubmit)="changePassword()" novalidate>
            <mat-form-field appearance="outline">
              <mat-label>Mevcut parola</mat-label>
              <input matInput formControlName="currentPassword" type="password" autocomplete="current-password" required />
              <mat-error>{{ err(passwordForm, 'currentPassword') }}</mat-error>
            </mat-form-field>
            <mat-form-field appearance="outline">
              <mat-label>Yeni parola</mat-label>
              <input matInput formControlName="newPassword" type="password" autocomplete="new-password" required />
              <mat-hint>En az 12 karakter.</mat-hint>
              <mat-error>{{ err(passwordForm, 'newPassword') }}</mat-error>
            </mat-form-field>
            <mat-form-field appearance="outline">
              <mat-label>Yeni parola (tekrar)</mat-label>
              <input matInput formControlName="confirmPassword" type="password" autocomplete="new-password" required />
              <mat-error>{{ err(passwordForm, 'confirmPassword') }}</mat-error>
            </mat-form-field>
            <p class="muted">Parola değişince tüm cihazlardaki oturumlarınız kapatılır.</p>
            <div><button mat-flat-button type="submit" [disabled]="busy()">Parolayı değiştir</button></div>
          </form>
        </div>

        <div class="card">
          <h2>İki adımlı doğrulama (MFA)</h2>

          @if (recoveryCodes(); as codes) {
            <p><strong>Kurtarma kodlarınız</strong> — yalnızca şimdi gösteriliyor.</p>
            <p class="muted">Telefonunuzu kaybederseniz bu kodlardan biriyle giriş yapabilirsiniz. Her kod bir kez kullanılır. Güvenli bir yere (ör. parola yöneticisi) kaydedin.</p>
            <div class="codes" aria-label="Kurtarma kodları">
              @for (code of codes; track code) {
                <span>{{ code }}</span>
              }
            </div>
            <div class="row">
              <button mat-stroked-button type="button" (click)="copyCodes(codes)">Kopyala</button>
              <button mat-flat-button type="button" (click)="recoveryCodes.set(null)">Kaydettim</button>
            </div>
          } @else if (status(); as s) {
            @if (s.enabled) {
              <p>Durum: <strong>Açık</strong>. Girişte parolanızdan sonra doğrulayıcı uygulamadaki kod istenir.</p>
              <p [class.warning]="s.recoveryCodesRemaining <= 3" class="muted">Kalan kurtarma kodu: {{ s.recoveryCodesRemaining }}</p>

              <form [formGroup]="manageForm" novalidate>
                <mat-form-field appearance="outline">
                  <mat-label>Doğrulama kodu veya kurtarma kodu</mat-label>
                  <input matInput formControlName="code" autocomplete="one-time-code" />
                </mat-form-field>
                <mat-form-field appearance="outline">
                  <mat-label>Parola (yalnızca kapatmak için)</mat-label>
                  <input matInput formControlName="password" type="password" autocomplete="current-password" />
                </mat-form-field>
                <div class="row">
                  <button mat-stroked-button type="button" [disabled]="busy()" (click)="regenerateCodes()">Yeni kurtarma kodları</button>
                  <button mat-button type="button" [disabled]="busy()" (click)="disableMfa()">MFA'yı kapat</button>
                </div>
              </form>
            } @else if (setup(); as pending) {
              <ol>
                <li>Telefonunuza bir doğrulayıcı uygulama kurun (Microsoft Authenticator, Google Authenticator, 1Password…).</li>
                <li>Uygulamada <em>“Hesap ekle → Anahtarı elle gir”</em> seçeneğine aşağıdaki anahtarı yazın. Telefonda bu sayfayı açtıysanız <a [href]="pending.otpauthUri">bağlantıya dokunarak</a> doğrudan ekleyebilirsiniz.</li>
                <li>Uygulamanın gösterdiği 6 haneli kodu girin.</li>
              </ol>
              <div class="secret" aria-label="Gizli anahtar">{{ groupSecret(pending.secret) }}</div>
              <p class="muted">Hesap adı: Yaka Yazılım ({{ auth.user()?.email }}), tür: zamana dayalı (TOTP).</p>
              <form [formGroup]="enableForm" (ngSubmit)="enableMfa()" novalidate>
                <mat-form-field appearance="outline">
                  <mat-label>6 haneli kod</mat-label>
                  <input matInput formControlName="code" autocomplete="one-time-code" inputmode="numeric" maxlength="7" required />
                  <mat-error>{{ err(enableForm, 'code') }}</mat-error>
                </mat-form-field>
                <div class="row">
                  <button mat-flat-button type="submit" [disabled]="busy()">Doğrula ve aç</button>
                  <button mat-button type="button" (click)="setup.set(null)">Vazgeç</button>
                </div>
              </form>
            } @else {
              <p>Durum: <strong>Kapalı</strong>.</p>
              <p class="muted">Parolanız ele geçirilse bile hesabınıza girilemesin diye telefonunuzdaki bir doğrulayıcı uygulamayla ikinci adım ekleyin.</p>
              <button mat-flat-button type="button" [disabled]="busy()" (click)="beginSetup()">MFA'yı aç</button>
            }
          } @else {
            <p class="muted">Yükleniyor…</p>
          }
        </div>
      </div>
    </section>
  `,
})
export class AccountPage {
  private readonly http = inject(HttpClient);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);
  private readonly fb = inject(FormBuilder).nonNullable;

  protected readonly busy = signal(false);
  protected readonly status = signal<MfaStatus | null>(null);
  protected readonly setup = signal<MfaSetup | null>(null);
  protected readonly recoveryCodes = signal<string[] | null>(null);

  protected readonly profileForm = this.fb.group({
    displayName: [this.auth.user()?.displayName ?? '', [Validators.required, Validators.maxLength(100)]],
  });
  protected readonly passwordForm = this.fb.group(
    {
      currentPassword: ['', [Validators.required, Validators.maxLength(128)]],
      newPassword: ['', [Validators.required, Validators.minLength(12), Validators.maxLength(128)]],
      confirmPassword: ['', [Validators.required]],
    },
    { validators: newPasswordsMatch },
  );
  protected readonly enableForm = this.fb.group({ code: ['', [Validators.required, Validators.pattern(/^\d{3} ?\d{3}$/)]] });
  protected readonly manageForm = this.fb.group({ code: [''], password: [''] });

  constructor() {
    this.loadStatus();
  }

  protected err(form: { get(name: string): AbstractControl | null }, name: string): string | null {
    return controlError(form.get(name));
  }

  protected groupSecret(secret: string): string {
    return secret.replace(/(.{4})/g, '$1 ').trim();
  }

  protected saveProfile(): void {
    if (this.profileForm.invalid) {
      this.profileForm.markAllAsTouched();
      return;
    }
    this.run(this.http.put('/api/v1/account/profile', this.profileForm.getRawValue()), () => {
      this.notifier.success('Profiliniz güncellendi.');
      this.profileForm.markAsPristine();
      this.auth.reloadCurrentUser();
    });
  }

  protected changePassword(): void {
    if (this.passwordForm.invalid) {
      this.passwordForm.markAllAsTouched();
      return;
    }
    const { currentPassword, newPassword } = this.passwordForm.getRawValue();
    this.busy.set(true);
    this.http.post('/api/v1/account/password', { currentPassword, newPassword }).subscribe({
      next: () => this.auth.endSessionLocally('passwordChanged'),
      error: (e: unknown) => {
        const apiError = toApiError(e);
        applyServerErrors(this.passwordForm, apiError);
        this.notifier.error(apiError);
        this.busy.set(false);
      },
    });
  }

  protected beginSetup(): void {
    this.run(this.http.post<MfaSetup>('/api/v1/account/mfa/setup', {}), (setup) => {
      this.enableForm.reset();
      this.setup.set(setup);
    });
  }

  protected enableMfa(): void {
    if (this.enableForm.invalid) {
      this.enableForm.markAllAsTouched();
      return;
    }
    const code = this.enableForm.getRawValue().code.replace(' ', '');
    this.run(this.http.post<RecoveryCodes>('/api/v1/account/mfa/enable', { code }), (result) => {
      this.setup.set(null);
      this.recoveryCodes.set(result.recoveryCodes);
      this.notifier.success('İki adımlı doğrulama açıldı.');
      this.loadStatus();
    });
  }

  protected regenerateCodes(): void {
    const { code } = this.manageForm.getRawValue();
    if (!code.trim()) {
      this.notifier.error('Önce doğrulama kodunu girin.');
      return;
    }
    this.run(this.http.post<RecoveryCodes>('/api/v1/account/mfa/recovery-codes', { code: code.trim() }), (result) => {
      this.manageForm.reset();
      this.recoveryCodes.set(result.recoveryCodes);
      this.loadStatus();
    });
  }

  protected disableMfa(): void {
    const { code, password } = this.manageForm.getRawValue();
    if (!code.trim() || !password) {
      this.notifier.error('Kapatmak için doğrulama kodu ve parola gerekli.');
      return;
    }
    this.run(this.http.post('/api/v1/account/mfa/disable', { code: code.trim(), password }), () => {
      this.manageForm.reset();
      this.notifier.success('İki adımlı doğrulama kapatıldı.');
      this.loadStatus();
    });
  }

  protected copyCodes(codes: string[]): void {
    void navigator.clipboard?.writeText(codes.join('\n')).then(() => this.notifier.success('Kodlar panoya kopyalandı.'));
  }

  private loadStatus(): void {
    this.http.get<MfaStatus>('/api/v1/account/mfa').subscribe({
      next: (status) => this.status.set(status),
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  private run<T>(request: Observable<T>, onSuccess: (value: T) => void): void {
    this.busy.set(true);
    request.subscribe({
      next: (value) => {
        this.busy.set(false);
        onSuccess(value);
      },
      error: (e: unknown) => {
        this.notifier.error(toApiError(e, { 429: 'Çok fazla deneme yaptınız. Bir dakika sonra tekrar deneyin.' }));
        this.busy.set(false);
      },
    });
  }
}
