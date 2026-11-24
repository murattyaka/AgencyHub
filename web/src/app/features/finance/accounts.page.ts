import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatDialog } from '@angular/material/dialog';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { RouterLink } from '@angular/router';
import { filter, switchMap } from 'rxjs';
import { toApiError } from '../../core/api/api-error';
import { Account, AccountTransaction, FinanceApi, accountTypeLabels, formatAmount, paymentKindLabels } from '../../core/api/finance-api';
import { AuthService } from '../../core/auth/auth.service';
import { confirm } from '../../shared/confirm-dialog';
import { Notifier } from '../../shared/notifier.service';
import { AccountDialog, PaymentDialog, PaymentDialogData } from './finance-dialogs';
import { FinanceNav } from './finance-nav';

@Component({
  selector: 'app-accounts-page',
  imports: [DatePipe, RouterLink, MatButtonModule, MatCheckboxModule, MatProgressBarModule, FinanceNav],
  styleUrls: ['../crm/crm.scss', './finance.scss'],
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <h1>Kasa ve banka</h1>
          <div class="subtitle">Bakiye = açılış bakiyesi + girişler − çıkışlar. Her hesabın tek para birimi vardır.</div>
        </div>
        <div class="actions">
          @if (auth.canEdit()) {
            <button mat-stroked-button type="button" (click)="transfer()">Virman</button>
          }
          @if (auth.canAdmin()) {
            <button mat-flat-button type="button" (click)="edit(null)">Yeni hesap</button>
          }
        </div>
      </header>
      <app-finance-nav />
      <mat-checkbox [checked]="includeInactive()" (change)="includeInactive.set($event.checked); reload()">Pasif hesapları göster</mat-checkbox>
      @if (loading()) {
        <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" />
      }

      <section class="card">
        <table class="list">
          <thead>
            <tr><th>Hesap</th><th>Tür</th><th>IBAN</th><th class="r">Bakiye</th><th></th></tr>
          </thead>
          <tbody>
            @for (a of accounts(); track a.id) {
              <tr [class.muted]="!a.isActive">
                <td><button mat-button type="button" (click)="select(a)">{{ a.name }}</button>{{ a.isActive ? '' : ' (pasif)' }}</td>
                <td>{{ typeLabels[a.type] }} · {{ a.currency }}</td>
                <td>{{ a.iban ?? '' }}</td>
                <td class="r" [class.neg]="a.balance < 0"><strong>{{ fmt(a.balance, a.currency) }}</strong></td>
                <td style="white-space: nowrap">
                  @if (auth.canAdmin()) {
                    <button mat-button type="button" (click)="edit(a)">Düzenle</button>
                    @if (!a.hasTransactions) {
                      <button mat-button type="button" (click)="remove(a)">Sil</button>
                    }
                  }
                </td>
              </tr>
            } @empty {
              <tr><td colspan="5" class="muted">Henüz hesap yok.</td></tr>
            }
          </tbody>
        </table>
      </section>

      @if (selected(); as a) {
        <section class="card">
          <h2>{{ a.name }} hareketleri</h2>
          <div class="scroll">
            <table class="list">
              <thead>
                <tr><th>Tarih</th><th>İşlem</th><th>Karşı taraf</th><th class="r">Giriş</th><th class="r">Çıkış</th><th class="r">Bakiye</th></tr>
              </thead>
              <tbody>
                <tr class="muted"><td></td><td>Açılış bakiyesi</td><td></td><td></td><td></td><td class="r">{{ fmt(a.openingBalance, a.currency) }}</td></tr>
                @for (t of transactions(); track t.paymentId) {
                  <tr>
                    <td>{{ t.date | date: 'dd.MM.yyyy' }}</td>
                    <td><a [routerLink]="['/finance/payments', t.paymentId]">{{ t.number ?? kindLabels[t.kind] }}</a>@if (t.description) {<div class="muted">{{ t.description }}</div>}</td>
                    <td>{{ t.counterparty }}</td>
                    <td class="r">{{ t.in ? fmt(t.in, a.currency) : '' }}</td>
                    <td class="r neg">{{ t.out ? fmt(t.out, a.currency) : '' }}</td>
                    <td class="r">{{ fmt(t.balance, a.currency) }}</td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        </section>
      }
    </section>
  `,
})
export class AccountsPage {
  private readonly api = inject(FinanceApi);
  private readonly dialog = inject(MatDialog);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);
  protected readonly typeLabels = accountTypeLabels;
  protected readonly kindLabels = paymentKindLabels;
  protected readonly accounts = signal<Account[]>([]);
  protected readonly selected = signal<Account | null>(null);
  protected readonly transactions = signal<AccountTransaction[]>([]);
  protected readonly includeInactive = signal(false);
  protected readonly loading = signal(false);

  constructor() {
    this.reload();
  }

  protected fmt(amount: number, currency: string): string {
    return formatAmount(amount, currency);
  }

  protected select(a: Account): void {
    this.selected.set(a);
    this.api.accountTransactions(a.id).subscribe({ next: (t) => this.transactions.set(t), error: (e: unknown) => this.notifier.error(toApiError(e)) });
  }

  protected edit(a: Account | null): void {
    this.dialog
      .open(AccountDialog, { data: a, width: '520px', maxWidth: '95vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe(() => this.reload());
  }

  protected transfer(): void {
    this.dialog
      .open(PaymentDialog, { data: { kind: 'Transfer' } satisfies PaymentDialogData, width: '600px', maxWidth: '95vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe(() => this.reload());
  }

  protected remove(a: Account): void {
    confirm(this.dialog, { title: 'Hesabı sil', message: `"${a.name}" silinecek.`, confirmText: 'Sil' })
      .pipe(
        filter(Boolean),
        switchMap(() => this.api.deleteAccount(a.id)),
      )
      .subscribe({
        next: () => this.reload(),
        error: (e: unknown) => this.notifier.error(toApiError(e, { 409: 'Hareketi olan hesap silinemez; pasif yapın.' })),
      });
  }

  protected reload(): void {
    this.loading.set(true);
    this.api.accounts(this.includeInactive()).subscribe({
      next: (a) => {
        this.accounts.set(a);
        this.loading.set(false);
        const current = this.selected();
        if (current) {
          const fresh = a.find((x) => x.id === current.id);
          if (fresh) this.select(fresh);
        }
      },
      error: (e: unknown) => {
        this.notifier.error(toApiError(e));
        this.loading.set(false);
      },
    });
  }
}
