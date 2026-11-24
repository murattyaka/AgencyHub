import { Component, OnInit, inject, input, output, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { toApiError } from '../../core/api/api-error';
import { SavedView, SavedViewPage, SavedViewsApi } from '../../core/api/customization-api';
import { AuthService } from '../../core/auth/auth.service';
import { Notifier } from '../../shared/notifier.service';

/**
 * "Görünümler" for a list page (ADR-046): pick a saved filter set, save the current filters under a name, delete.
 * Personal by default; Owner/Admin can share a view with the whole agency.
 */
@Component({
  selector: 'app-saved-views',
  imports: [MatButtonModule, MatCheckboxModule, MatFormFieldModule, MatInputModule, MatSelectModule],
  styles: `
    :host {
      display: flex;
      flex-wrap: wrap;
      gap: 8px;
      align-items: center;
    }
    mat-form-field {
      min-width: 200px;
    }
  `,
  template: `
    <mat-form-field appearance="outline" subscriptSizing="dynamic">
      <mat-label>Görünüm</mat-label>
      <mat-select [value]="selected()?.id ?? null" (selectionChange)="choose($event.value)">
        <mat-option [value]="null">— Varsayılan —</mat-option>
        @for (v of views(); track v.id) {
          <mat-option [value]="v.id">{{ v.name }}{{ v.isShared ? ' (ekip)' : '' }}</mat-option>
        }
      </mat-select>
    </mat-form-field>
    @if (naming()) {
      <mat-form-field appearance="outline" subscriptSizing="dynamic">
        <mat-label>Görünüm adı</mat-label>
        <input matInput maxlength="60" [value]="name()" (input)="name.set($any($event.target).value)" (keydown.enter)="save()" />
      </mat-form-field>
      @if (auth.canAdmin()) {
        <mat-checkbox [checked]="shared()" (change)="shared.set($event.checked)">Ekiple paylaş</mat-checkbox>
      }
      <button mat-flat-button type="button" (click)="save()" [disabled]="!name().trim() || busy()">Kaydet</button>
      <button mat-button type="button" (click)="naming.set(false)">Vazgeç</button>
    } @else {
      <button mat-button type="button" (click)="naming.set(true)">Filtreleri kaydet</button>
      @if (selected()?.canDelete) {
        <button mat-button type="button" (click)="remove()" [disabled]="busy()">Görünümü sil</button>
      }
    }
  `,
})
export class SavedViews<T extends object> implements OnInit {
  private readonly api = inject(SavedViewsApi);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);

  readonly page = input.required<SavedViewPage>();
  /** The page's current filters (saved as they are). */
  readonly state = input.required<T>();
  readonly apply = output<T | null>();

  protected readonly views = signal<SavedView<T>[]>([]);
  protected readonly selected = signal<SavedView<T> | null>(null);
  protected readonly naming = signal(false);
  protected readonly name = signal('');
  protected readonly shared = signal(false);
  protected readonly busy = signal(false);

  ngOnInit(): void {
    this.load();
  }

  protected choose(id: string | null): void {
    const view = this.views().find((v) => v.id === id) ?? null;
    this.selected.set(view);
    this.apply.emit(view ? view.state : null);
  }

  protected save(): void {
    this.busy.set(true);
    this.api.create<T>(this.page(), this.name().trim(), this.state(), this.shared()).subscribe({
      next: (view) => {
        this.busy.set(false);
        this.naming.set(false);
        this.name.set('');
        this.shared.set(false);
        this.notifier.success('Görünüm kaydedildi.');
        this.load(view.id);
      },
      error: (e: unknown) => {
        this.busy.set(false);
        this.notifier.error(toApiError(e));
      },
    });
  }

  protected remove(): void {
    const view = this.selected();
    if (!view) {
      return;
    }
    this.busy.set(true);
    this.api.delete(view.id).subscribe({
      next: () => {
        this.busy.set(false);
        this.selected.set(null);
        this.notifier.success('Görünüm silindi.');
        this.load();
      },
      error: (e: unknown) => {
        this.busy.set(false);
        this.notifier.error(toApiError(e));
      },
    });
  }

  private load(selectId: string | null = null): void {
    this.api.list<T>(this.page()).subscribe({
      next: (views) => {
        this.views.set(views);
        if (selectId) {
          this.selected.set(views.find((v) => v.id === selectId) ?? null);
        }
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }
}
