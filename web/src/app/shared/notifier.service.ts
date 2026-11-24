import { Injectable, inject } from '@angular/core';
import { MatSnackBar } from '@angular/material/snack-bar';
import { ApiError } from '../core/api/api-error';

@Injectable({ providedIn: 'root' })
export class Notifier {
  private readonly snackBar = inject(MatSnackBar);

  success(message: string): void {
    this.snackBar.open(message, 'Tamam', { duration: 3000 });
  }

  error(error: ApiError | string): void {
    const message = typeof error === 'string' ? error : withTrace(error);
    this.snackBar.open(message, 'Kapat', { duration: 8000, politeness: 'assertive' });
  }
}

function withTrace(error: ApiError): string {
  return error.status >= 500 && error.traceId ? `${error.message} (Hata kodu: ${error.traceId})` : error.message;
}
