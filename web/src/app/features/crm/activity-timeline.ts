import { DatePipe } from '@angular/common';
import { Component, input, output } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { RouterLink } from '@angular/router';
import { Activity, activityTypeLabels } from '../../core/api/crm-api';

/** Activity list used on the activities page and on the client 360° card. */
@Component({
  selector: 'app-activity-timeline',
  imports: [DatePipe, RouterLink, MatButtonModule],
  styleUrl: './crm.scss',
  template: `
    <ul class="timeline">
      @for (a of items(); track a.id) {
        <li [class.done]="!!a.completedAtUtc" [class.late]="a.isOverdue">
          <div class="grow">
            <div class="subject">{{ typeLabels[a.type] }} · {{ a.subject }}</div>
            @if (a.body) {
              <div class="body">{{ a.body }}</div>
            }
            <div class="meta">
              @if (a.completedAtUtc) {
                <span>✓ {{ a.completedAtUtc | date: 'dd.MM.yyyy HH:mm' }}</span>
              } @else if (a.dueAtUtc) {
                <span [class.overdue]="a.isOverdue">Plan: {{ a.dueAtUtc | date: 'dd.MM.yyyy HH:mm' }}{{ a.isOverdue ? ' (gecikti)' : '' }}</span>
              } @else {
                <span>{{ a.createdAtUtc | date: 'dd.MM.yyyy HH:mm' }}</span>
              }
              @if (a.ownerName) {
                <span>{{ a.ownerName }}</span>
              }
              @if (showLinks()) {
                @if (a.clientId) {
                  <a [routerLink]="['/clients', a.clientId]">{{ a.clientName ?? 'Müşteri' }}</a>
                } @else if (a.leadName) {
                  <span>Aday: {{ a.leadName }}</span>
                }
              }
              @if (a.opportunityTitle) {
                <span>Fırsat: {{ a.opportunityTitle }}</span>
              }
              @if (a.contactName) {
                <span>Kişi: {{ a.contactName }}</span>
              }
            </div>
          </div>
          @if (canEdit()) {
            @if (!a.completedAtUtc && a.dueAtUtc) {
              <button mat-stroked-button type="button" (click)="complete.emit(a)">Tamamla</button>
            }
            <button mat-button type="button" (click)="edit.emit(a)">Düzenle</button>
          }
        </li>
      } @empty {
        <li class="muted" style="border: 0">{{ emptyText() }}</li>
      }
    </ul>
  `,
})
export class ActivityTimeline {
  readonly items = input.required<Activity[]>();
  readonly canEdit = input(false);
  readonly showLinks = input(true);
  readonly emptyText = input('Aktivite yok.');
  readonly complete = output<Activity>();
  readonly edit = output<Activity>();

  protected readonly typeLabels = activityTypeLabels;
}
