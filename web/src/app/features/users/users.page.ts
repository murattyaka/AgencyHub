import { DatePipe } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatDialog } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatSelectModule } from '@angular/material/select';
import { MatTableModule } from '@angular/material/table';
import { filter, forkJoin, switchMap } from 'rxjs';
import { AgencyRole, Invitation, Member } from '../../core/api/api-models';
import { toApiError } from '../../core/api/api-error';
import { AuthService } from '../../core/auth/auth.service';
import { confirm } from '../../shared/confirm-dialog';
import { applyServerErrors, controlError } from '../../shared/form-errors';
import { entries, roleLabels } from '../../shared/labels';
import { Notifier } from '../../shared/notifier.service';

@Component({
  selector: 'app-users-page',
  imports: [
    DatePipe,
    ReactiveFormsModule,
    MatTableModule,
    MatFormFieldModule,
    MatInputModule,
    MatSelectModule,
    MatButtonModule,
    MatProgressBarModule,
  ],
  styles: `
    .invite {
      display: flex;
      flex-wrap: wrap;
      gap: 12px;
      align-items: flex-start;
      margin-bottom: 8px;
    }
    .invite .email {
      flex: 1 1 280px;
    }
    .invite .role {
      flex: 0 1 180px;
    }
    .invite button {
      margin-top: 10px;
    }
    h2 {
      font-size: 1.05rem;
      margin: 24px 0 8px;
    }
    .role-select {
      width: 150px;
    }
    .badge {
      font-size: 0.75rem;
      padding: 2px 8px;
      border-radius: 999px;
      background: var(--ah-surface-2, rgba(127, 127, 127, 0.12));
      white-space: nowrap;
    }
    .badge.ok {
      color: var(--ah-success, #1a7f37);
    }
    .hint {
      margin: 0 0 16px;
    }
  `,
  template: `
    <section class="page">
      <header class="page-header"><h1>Kullanıcılar ve yetkiler</h1></header>
      <p class="muted hint">
        Ekibinizi e-posta ile davet edin. <strong>Sahip</strong> ve <strong>Yönetici</strong> her şeyi yönetir, <strong>Üye</strong> kayıt ekleyip
        düzenler, <strong>İzleyici</strong> yalnızca görüntüler. Rol değişikliği ve pasifleştirme kişinin bu ajanstaki oturumlarını hemen kapatır.
      </p>

      <form class="invite" [formGroup]="inviteForm" (ngSubmit)="invite()" novalidate>
        <mat-form-field appearance="outline" class="email">
          <mat-label>E-posta</mat-label>
          <input matInput formControlName="email" type="email" autocomplete="off" required />
          <mat-error>{{ err('email') }}</mat-error>
        </mat-form-field>
        <mat-form-field appearance="outline" class="role">
          <mat-label>Rol</mat-label>
          <mat-select formControlName="role">
            @for (option of assignableRoles(); track option.value) {
              <mat-option [value]="option.value">{{ option.label }}</mat-option>
            }
          </mat-select>
        </mat-form-field>
        <button mat-flat-button type="submit" [disabled]="busy()">Davet gönder</button>
      </form>

      <div class="table-card">
        @if (loading()) {
          <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" />
        }
        <table mat-table [dataSource]="members()">
          <ng-container matColumnDef="name">
            <th mat-header-cell *matHeaderCellDef>Kullanıcı</th>
            <td mat-cell *matCellDef="let row">
              {{ row.displayName }}@if (row.isCurrentUser) { <span class="muted"> (siz)</span>}
              <div class="muted">{{ row.email }}</div>
            </td>
          </ng-container>
          <ng-container matColumnDef="role">
            <th mat-header-cell *matHeaderCellDef>Rol</th>
            <td mat-cell *matCellDef="let row">
              @if (canChange(row)) {
                <mat-form-field appearance="outline" subscriptSizing="dynamic" class="role-select">
                  <mat-select [value]="row.role" (valueChange)="changeRole(row, $event)" [attr.aria-label]="row.displayName + ' rolü'">
                    @for (option of assignableRoles(); track option.value) {
                      <mat-option [value]="option.value">{{ option.label }}</mat-option>
                    }
                  </mat-select>
                </mat-form-field>
              } @else {
                {{ roleLabel(row.role) }}
              }
            </td>
          </ng-container>
          <ng-container matColumnDef="mfa">
            <th mat-header-cell *matHeaderCellDef>İki adımlı doğrulama</th>
            <td mat-cell *matCellDef="let row">
              <span class="badge" [class.ok]="row.mfaEnabled">{{ row.mfaEnabled ? 'Açık' : 'Kapalı' }}</span>
            </td>
          </ng-container>
          <ng-container matColumnDef="status">
            <th mat-header-cell *matHeaderCellDef>Durum</th>
            <td mat-cell *matCellDef="let row">
              <span class="status-chip" [class.inactive]="!row.isActive">{{ row.isActive ? 'Aktif' : 'Pasif' }}</span>
            </td>
          </ng-container>
          <ng-container matColumnDef="joined">
            <th mat-header-cell *matHeaderCellDef>Katılım</th>
            <td mat-cell *matCellDef="let row">{{ row.joinedAtUtc | date: 'mediumDate' }}</td>
          </ng-container>
          <ng-container matColumnDef="actions">
            <th mat-header-cell *matHeaderCellDef><span class="cdk-visually-hidden">İşlemler</span></th>
            <td mat-cell *matCellDef="let row" class="actions-cell">
              @if (canChange(row)) {
                <button mat-button type="button" (click)="toggleActive(row)">{{ row.isActive ? 'Pasifleştir' : 'Etkinleştir' }}</button>
              }
            </td>
          </ng-container>

          <tr mat-header-row *matHeaderRowDef="memberColumns"></tr>
          <tr mat-row *matRowDef="let row; columns: memberColumns"></tr>
        </table>
      </div>

      <h2>Bekleyen davetler</h2>
      <div class="table-card">
        <table mat-table [dataSource]="invitations()">
          <ng-container matColumnDef="email">
            <th mat-header-cell *matHeaderCellDef>E-posta</th>
            <td mat-cell *matCellDef="let row">{{ row.email }}</td>
          </ng-container>
          <ng-container matColumnDef="role">
            <th mat-header-cell *matHeaderCellDef>Rol</th>
            <td mat-cell *matCellDef="let row">{{ roleLabel(row.role) }}</td>
          </ng-container>
          <ng-container matColumnDef="expires">
            <th mat-header-cell *matHeaderCellDef>Geçerlilik</th>
            <td mat-cell *matCellDef="let row">{{ row.expiresAtUtc | date: 'medium' }} tarihine kadar</td>
          </ng-container>
          <ng-container matColumnDef="actions">
            <th mat-header-cell *matHeaderCellDef><span class="cdk-visually-hidden">İşlemler</span></th>
            <td mat-cell *matCellDef="let row" class="actions-cell">
              <button mat-button type="button" (click)="resend(row)">Yeniden gönder</button>
              <button mat-button type="button" (click)="revoke(row)">İptal et</button>
            </td>
          </ng-container>
          <tr mat-header-row *matHeaderRowDef="invitationColumns"></tr>
          <tr mat-row *matRowDef="let row; columns: invitationColumns"></tr>
        </table>
        @if (invitations().length === 0 && !loading()) {
          <p class="empty-state">Bekleyen davet yok.</p>
        }
      </div>
    </section>
  `,
})
export class UsersPage {
  private readonly http = inject(HttpClient);
  private readonly dialog = inject(MatDialog);
  private readonly notifier = inject(Notifier);
  private readonly auth = inject(AuthService);

  protected readonly memberColumns = ['name', 'role', 'mfa', 'status', 'joined', 'actions'];
  protected readonly invitationColumns = ['email', 'role', 'expires', 'actions'];
  protected readonly members = signal<Member[]>([]);
  protected readonly invitations = signal<Invitation[]>([]);
  protected readonly loading = signal(true);
  protected readonly busy = signal(false);

  private readonly isOwner = computed(() => this.auth.role() === 'Owner');

  /** Admins cannot grant or manage the Owner role (the API enforces the same rule). */
  protected readonly assignableRoles = computed(() =>
    entries(roleLabels).filter((option) => this.isOwner() || option.value !== 'Owner'),
  );

  protected readonly inviteForm = inject(FormBuilder).nonNullable.group({
    email: ['', [Validators.required, Validators.email, Validators.maxLength(256)]],
    role: ['Member' as AgencyRole, Validators.required],
  });

  constructor() {
    this.load();
  }

  protected err(name: string): string | null {
    return controlError(this.inviteForm.get(name));
  }

  protected roleLabel(role: AgencyRole): string {
    return roleLabels[role];
  }

  protected canChange(member: Member): boolean {
    return !member.isCurrentUser && (this.isOwner() || member.role !== 'Owner');
  }

  protected invite(): void {
    if (this.inviteForm.invalid) {
      this.inviteForm.markAllAsTouched();
      return;
    }

    const request = this.inviteForm.getRawValue();
    this.busy.set(true);
    this.http.post<Invitation>('/api/v1/users/invitations', request).subscribe({
      next: (created) => {
        this.notifier.success(`${created.email} adresine davet gönderildi.`);
        this.inviteForm.reset({ email: '', role: 'Member' });
        this.busy.set(false);
        this.load();
      },
      error: (e: unknown) => {
        const apiError = toApiError(e, {
          403: 'Sahip rolüyle yalnızca bir ajans sahibi davet gönderebilir.',
          409: 'Bu kişi zaten ajansın üyesi.',
        });
        applyServerErrors(this.inviteForm, apiError);
        this.notifier.error(apiError);
        this.busy.set(false);
      },
    });
  }

  protected resend(invitation: Invitation): void {
    this.http.post<Invitation>('/api/v1/users/invitations', { email: invitation.email, role: invitation.role }).subscribe({
      next: () => {
        this.notifier.success('Davet yeniden gönderildi; önceki bağlantı artık geçersiz.');
        this.load();
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  protected revoke(invitation: Invitation): void {
    confirm(this.dialog, {
      title: 'Daveti iptal et',
      message: `${invitation.email} adresine gönderilen davet bağlantısı geçersiz olacak.`,
      confirmText: 'İptal et',
    })
      .pipe(
        filter(Boolean),
        switchMap(() => this.http.delete(`/api/v1/users/invitations/${invitation.id}`)),
      )
      .subscribe({
        next: () => {
          this.notifier.success('Davet iptal edildi.');
          this.load();
        },
        error: (e: unknown) => this.notifier.error(toApiError(e)),
      });
  }

  protected changeRole(member: Member, role: AgencyRole): void {
    this.http.put(`/api/v1/users/${member.userId}/role`, { role }).subscribe({
      next: () => {
        this.notifier.success(`${member.displayName} artık ${roleLabels[role]}.`);
        this.load();
      },
      error: (e: unknown) => {
        this.notifier.error(toApiError(e));
        this.load(); // put the select back to the stored value
      },
    });
  }

  protected toggleActive(member: Member): void {
    const deactivate = member.isActive;
    confirm(this.dialog, {
      title: deactivate ? 'Kullanıcıyı pasifleştir' : 'Kullanıcıyı etkinleştir',
      message: deactivate
        ? `${member.displayName} bu ajansa erişemeyecek ve açık oturumları kapatılacak. Diğer ajanslardaki üyelikleri etkilenmez.`
        : `${member.displayName} bu ajansa yeniden erişebilecek.`,
      confirmText: deactivate ? 'Pasifleştir' : 'Etkinleştir',
    })
      .pipe(
        filter(Boolean),
        switchMap(() => this.http.post(`/api/v1/users/${member.userId}/${deactivate ? 'deactivate' : 'activate'}`, {})),
      )
      .subscribe({
        next: () => {
          this.notifier.success(deactivate ? 'Kullanıcı pasifleştirildi.' : 'Kullanıcı etkinleştirildi.');
          this.load();
        },
        error: (e: unknown) => this.notifier.error(toApiError(e)),
      });
  }

  private load(): void {
    this.loading.set(true);
    forkJoin({
      members: this.http.get<Member[]>('/api/v1/users'),
      invitations: this.http.get<Invitation[]>('/api/v1/users/invitations'),
    }).subscribe({
      next: ({ members, invitations }) => {
        this.members.set(members);
        this.invitations.set(invitations);
        this.loading.set(false);
      },
      error: (e: unknown) => {
        this.notifier.error(toApiError(e));
        this.loading.set(false);
      },
    });
  }
}
