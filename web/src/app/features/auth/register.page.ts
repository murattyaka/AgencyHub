import { Component, inject, signal } from '@angular/core';
import { AbstractControl, FormBuilder, ReactiveFormsModule, ValidationErrors, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { Router, RouterLink } from '@angular/router';
import { toApiError } from '../../core/api/api-error';
import { AuthService } from '../../core/auth/auth.service';
import { applyServerErrors, controlError } from '../../shared/form-errors';

function passwordsMatch(group: AbstractControl): ValidationErrors | null {
  const password = group.get('ownerPassword');
  const confirm = group.get('confirmPassword');
  if (password && confirm && confirm.value && password.value !== confirm.value) {
    confirm.setErrors({ ...(confirm.errors ?? {}), mismatch: true });
  } else if (confirm?.hasError('mismatch')) {
    const { mismatch: _removed, ...rest } = confirm.errors ?? {};
    confirm.setErrors(Object.keys(rest).length > 0 ? rest : null);
  }
  return null;
}

@Component({
  selector: 'app-register-page',
  imports: [ReactiveFormsModule, RouterLink, MatFormFieldModule, MatInputModule, MatButtonModule],
  styleUrl: './auth-card.scss',
  template: `
    <div class="card">
      <div class="brand"><img src="brand/icon-192.png" alt="" width="40" height="40" />Yaka Yazılım</div>
      <h1>Ajans kaydı</h1>

      @if (error()) {
        <p class="form-error" role="alert">{{ error() }}</p>
      }

      <form [formGroup]="form" (ngSubmit)="submit()" novalidate>
        <mat-form-field appearance="outline">
          <mat-label>Ajans adı</mat-label>
          <input matInput formControlName="agencyName" autocomplete="organization" required />
          <mat-error>{{ err('agencyName') }}</mat-error>
        </mat-form-field>

        <mat-form-field appearance="outline">
          <mat-label>Adınız soyadınız</mat-label>
          <input matInput formControlName="ownerDisplayName" autocomplete="name" required />
          <mat-error>{{ err('ownerDisplayName') }}</mat-error>
        </mat-form-field>

        <mat-form-field appearance="outline">
          <mat-label>E-posta</mat-label>
          <input matInput formControlName="ownerEmail" type="email" autocomplete="email" required />
          <mat-error>{{ err('ownerEmail') }}</mat-error>
        </mat-form-field>

        <mat-form-field appearance="outline">
          <mat-label>Parola</mat-label>
          <input matInput formControlName="ownerPassword" type="password" autocomplete="new-password" required />
          <mat-hint>En az 12 karakter. Uzun bir parola cümlesi önerilir.</mat-hint>
          <mat-error>{{ err('ownerPassword') }}</mat-error>
        </mat-form-field>

        <mat-form-field appearance="outline">
          <mat-label>Parola (tekrar)</mat-label>
          <input matInput formControlName="confirmPassword" type="password" autocomplete="new-password" required />
          <mat-error>{{ err('confirmPassword') }}</mat-error>
        </mat-form-field>

        <button mat-flat-button class="submit" type="submit" [disabled]="busy()">
          {{ busy() ? 'Oluşturuluyor…' : 'Ajansı oluştur' }}
        </button>
      </form>

      <p class="alt muted">Zaten hesabınız var mı? <a routerLink="/login">Giriş yapın</a></p>
    </div>
  `,
})
export class RegisterPage {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);

  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);

  protected readonly form = inject(FormBuilder).nonNullable.group(
    {
      agencyName: ['', [Validators.required, Validators.minLength(2), Validators.maxLength(100)]],
      ownerDisplayName: ['', [Validators.required, Validators.maxLength(100)]],
      ownerEmail: ['', [Validators.required, Validators.email, Validators.maxLength(256)]],
      ownerPassword: ['', [Validators.required, Validators.minLength(12), Validators.maxLength(128)]],
      confirmPassword: ['', [Validators.required]],
    },
    { validators: passwordsMatch },
  );

  protected err(name: string): string | null {
    return controlError(this.form.get(name));
  }

  protected submit(): void {
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }

    const { agencyName, ownerDisplayName, ownerEmail, ownerPassword } = this.form.getRawValue();
    this.busy.set(true);
    this.error.set(null);

    this.auth.register({ agencyName, ownerDisplayName, ownerEmail, ownerPassword }).subscribe({
      next: () => {
        // Sign in directly; fall back to the login page if that fails for any reason.
        this.auth.login(ownerEmail, ownerPassword).subscribe({
          next: () => void this.router.navigateByUrl('/'),
          error: () => void this.router.navigate(['/login'], { queryParams: { registered: 1 } }),
        });
      },
      error: (e: unknown) => {
        const apiError = toApiError(e, {
          404: 'Yeni ajans kaydı şu anda kapalı. Lütfen platform yöneticisiyle iletişime geçin.',
          409: 'Bu e-posta adresiyle kayıtlı bir kullanıcı zaten var.',
        });
        applyServerErrors(this.form, apiError);
        this.error.set(apiError.message);
        this.busy.set(false);
      },
    });
  }
}
