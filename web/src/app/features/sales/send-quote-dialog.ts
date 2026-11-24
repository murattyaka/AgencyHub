import { Component, inject } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MAT_DIALOG_DATA, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { controlError } from '../../shared/form-errors';

export interface SendQuoteDialogData {
  displayNumber: string;
  recipientEmail: string | null;
}

export interface SendQuoteChoice {
  sendEmail: boolean;
  to: string | null;
  message: string | null;
}

@Component({
  selector: 'app-send-quote-dialog',
  imports: [ReactiveFormsModule, MatDialogModule, MatFormFieldModule, MatInputModule, MatCheckboxModule, MatButtonModule],
  template: `
    <h2 mat-dialog-title>{{ data.displayNumber }} – gönder</h2>
    <form [formGroup]="form" (ngSubmit)="submit()" novalidate>
      <mat-dialog-content class="form-grid">
        <mat-checkbox formControlName="sendEmail">E-postayla gönder</mat-checkbox>
        @if (form.controls.sendEmail.value) {
          <mat-form-field appearance="outline">
            <mat-label>Alıcı e-posta</mat-label>
            <input matInput type="email" formControlName="to" maxlength="256" required />
            <mat-error>{{ err('to') }}</mat-error>
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Mesaj (opsiyonel)</mat-label>
            <textarea matInput formControlName="message" rows="4" maxlength="2000"></textarea>
          </mat-form-field>
        } @else {
          <p class="muted">Teklif yalnızca "gönderildi" olarak işaretlenir (ör. elden veya başka kanaldan iletildiyse).</p>
        }
        <p class="muted">Gönderilen teklif artık düzenlenemez; değişiklik için revizyon oluşturulur.</p>
      </mat-dialog-content>
      <mat-dialog-actions align="end">
        <button mat-button type="button" mat-dialog-close>Vazgeç</button>
        <button mat-flat-button type="submit">{{ form.controls.sendEmail.value ? 'Gönder' : 'Gönderildi olarak işaretle' }}</button>
      </mat-dialog-actions>
    </form>
  `,
})
export class SendQuoteDialog {
  protected readonly data = inject<SendQuoteDialogData>(MAT_DIALOG_DATA);
  private readonly ref = inject<MatDialogRef<SendQuoteDialog, SendQuoteChoice>>(MatDialogRef);
  protected readonly form = inject(FormBuilder).nonNullable.group({
    sendEmail: [!!this.data.recipientEmail],
    to: [this.data.recipientEmail ?? '', [Validators.email, Validators.maxLength(256)]],
    message: ['', Validators.maxLength(2000)],
  });

  protected err(name: string): string | null {
    return controlError(this.form.get(name));
  }

  protected submit(): void {
    const v = this.form.getRawValue();
    if (v.sendEmail && (!v.to.trim() || this.form.controls.to.invalid)) {
      this.form.controls.to.setErrors({ required: true });
      this.form.controls.to.markAsTouched();
      return;
    }
    this.ref.close({ sendEmail: v.sendEmail, to: v.sendEmail ? v.to.trim() : null, message: v.message.trim() || null });
  }
}
