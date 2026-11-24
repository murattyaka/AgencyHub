import { AbstractControl, FormGroup } from '@angular/forms';
import { ApiError } from '../core/api/api-error';

/** Turkish message for the first client-side validation error of a control. */
export function controlError(control: AbstractControl | null): string | null {
  if (!control?.errors || !(control.touched || control.dirty)) {
    return null;
  }

  const errors = control.errors;
  if (errors['required']) return 'Bu alan zorunludur.';
  if (errors['email']) return 'Geçerli bir e-posta adresi girin.';
  if (errors['minlength']) return `En az ${errors['minlength'].requiredLength} karakter olmalıdır.`;
  if (errors['maxlength']) return `En fazla ${errors['maxlength'].requiredLength} karakter olabilir.`;
  if (errors['pattern']) return 'Geçersiz biçim.';
  if (errors['mismatch']) return 'Parolalar eşleşmiyor.';
  if (errors['server']) return errors['server'] as string;
  return 'Geçersiz değer.';
}

/** Puts server-side field errors (400 ProblemDetails) onto the matching form controls. */
export function applyServerErrors(form: FormGroup, error: ApiError): boolean {
  let applied = false;
  for (const [field, messages] of Object.entries(error.fieldErrors)) {
    const control = form.get(field);
    if (control && messages.length > 0) {
      control.setErrors({ server: messages[0] });
      control.markAsTouched();
      applied = true;
    }
  }
  return applied;
}
