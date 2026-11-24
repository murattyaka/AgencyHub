import { HttpClient } from '@angular/common/http';
import { Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { InvitationPreview } from '../../core/api/api-models';
import { toApiError } from '../../core/api/api-error';
import { AuthService } from '../../core/auth/auth.service';
import { roleLabels } from '../../shared/labels';
import { applyServerErrors, controlError } from '../../shared/form-errors';

/**
 * Public page opened from the invitation e-mail. The token arrives in the URL fragment (#token=…), which
 * browsers never send to servers; it is removed from the address bar immediately and kept only in memory.
 */
@Component({
  selector: 'app-accept-invite-page',
  imports: [ReactiveFormsModule, RouterLink, MatFormFieldModule, MatInputModule, MatButtonModule],
  styleUrl: './auth-card.scss',
  template: `
    <div class="card">
      <div class="brand"><img src="brand/icon-192.png" alt="" width="40" height="40" />Yaka Yazılım</div>

      @if (accepted()) {
        <h1>Davet kabul edildi</h1>
        <p class="muted">Şu anda başka bir hesapla oturum açıksınız. Yeni üyelikle giriş yapmak için önce çıkış yapın.</p>
        <p class="alt muted"><a routerLink="/">Panele dön</a></p>
      } @else if (invalid()) {
        <h1>Davet geçersiz</h1>
        <p class="muted">Bu davet bağlantısı geçersiz, süresi dolmuş, iptal edilmiş ya da daha önce kullanılmış. Ajans yöneticinizden yeni bir davet isteyin.</p>
        <p class="alt muted"><a routerLink="/login">Giriş sayfasına dön</a></p>
      } @else if (preview(); as invite) {
        <h1>{{ invite.agencyName }} ekibine katılın</h1>
        <p class="muted">
          <strong>{{ invite.email }}</strong> adresine <strong>{{ roleLabel(invite.role) }}</strong> rolüyle davet gönderildi.
        </p>
        @if (error()) {
          <p class="form-error" role="alert">{{ error() }}</p>
        }

        <form [formGroup]="form" (ngSubmit)="accept()" novalidate>
          @if (invite.hasAccount) {
            <p class="notice">Bu e-posta ile zaten bir Yaka Yazılım hesabınız var. Katılmak için mevcut parolanızı girin.</p>
          } @else {
            <mat-form-field appearance="outline">
              <mat-label>Adınız soyadınız</mat-label>
              <input matInput formControlName="displayName" autocomplete="name" required />
              <mat-error>{{ err('displayName') }}</mat-error>
            </mat-form-field>
          }

          <mat-form-field appearance="outline">
            <mat-label>{{ invite.hasAccount ? 'Mevcut parolanız' : 'Parola' }}</mat-label>
            <input
              matInput
              formControlName="password"
              type="password"
              [attr.autocomplete]="invite.hasAccount ? 'current-password' : 'new-password'"
              required
            />
            @if (!invite.hasAccount) {
              <mat-hint>En az 12 karakter. Uzun bir parola cümlesi önerilir.</mat-hint>
            }
            <mat-error>{{ err('password') }}</mat-error>
          </mat-form-field>

          <button mat-flat-button class="submit" type="submit" [disabled]="busy()">
            {{ busy() ? 'Kaydediliyor…' : 'Daveti kabul et' }}
          </button>
        </form>
      } @else {
        <p class="muted">Davet kontrol ediliyor…</p>
      }
    </div>
  `,
})
export class AcceptInvitePage {
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);

  protected readonly preview = signal<InvitationPreview | null>(null);
  protected readonly invalid = signal(false);
  protected readonly accepted = signal(false);
  private readonly auth = inject(AuthService);
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly form = inject(FormBuilder).nonNullable.group({
    displayName: ['', [Validators.maxLength(100)]],
    password: ['', [Validators.required, Validators.maxLength(128)]],
  });

  private readonly token: string | null;

  constructor() {
    const fragment = inject(ActivatedRoute).snapshot.fragment ?? '';
    this.token = new URLSearchParams(fragment).get('token');
    // Remove the token from the address bar and browser history.
    history.replaceState(history.state, '', location.pathname);

    if (!this.token) {
      this.invalid.set(true);
      return;
    }

    this.http.post<InvitationPreview>('/api/v1/invitations/preview', { token: this.token }).subscribe({
      next: (preview) => {
        this.preview.set(preview);
        const name = this.form.controls.displayName;
        if (!preview.hasAccount) {
          name.addValidators(Validators.required);
          this.form.controls.password.addValidators(Validators.minLength(12));
        }
        name.updateValueAndValidity();
        this.form.controls.password.updateValueAndValidity();
      },
      error: () => this.invalid.set(true),
    });
  }

  protected roleLabel(role: string): string {
    return roleLabels[role as keyof typeof roleLabels] ?? role;
  }

  protected err(name: string): string | null {
    return controlError(this.form.get(name));
  }

  protected accept(): void {
    const invite = this.preview();
    if (!invite || this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }

    const { displayName, password } = this.form.getRawValue();
    this.busy.set(true);
    this.error.set(null);
    this.http
      .post('/api/v1/invitations/accept', { token: this.token, displayName: invite.hasAccount ? null : displayName, password })
      .subscribe({
        next: () => {
          if (this.auth.isAuthenticated()) {
            // The login page would redirect a signed-in user away; say clearly what happened instead.
            this.accepted.set(true);
            this.busy.set(false);
            return;
          }
          void this.router.navigate(['/login'], { queryParams: { joined: 1, email: invite.email } });
        },
        error: (e: unknown) => {
          const apiError = toApiError(e, {
            401: 'Parola hatalı ya da hesabınız geçici olarak kilitlendi.',
            404: 'Bu davet artık geçerli değil.',
            409: 'Bu ajansa zaten üyesiniz.',
          });
          applyServerErrors(this.form, apiError);
          this.error.set(apiError.message);
          this.busy.set(false);
        },
      });
  }
}
