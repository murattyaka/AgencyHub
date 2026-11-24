import { Component, inject, input } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatDialog } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatPaginatorModule } from '@angular/material/paginator';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatSelectModule } from '@angular/material/select';
import { MatTableModule } from '@angular/material/table';
import { filter, switchMap } from 'rxjs';
import { Project, Website, WebsiteStatus } from '../../core/api/api-models';
import { toApiError } from '../../core/api/api-error';
import { ProjectsApi, WebsitesApi } from '../../core/api/resource-api';
import { AuthService } from '../../core/auth/auth.service';
import { confirm } from '../../shared/confirm-dialog';
import { entries, websiteStatusLabels } from '../../shared/labels';
import { LOOKUP_PAGE, Lookup } from '../../shared/lookups';
import { Notifier } from '../../shared/notifier.service';
import { PagedList } from '../../shared/paged-list';
import { WebsiteDialog, WebsiteDialogData } from './website-dialog';

interface WebsiteFilter {
  projectId: string | null;
  status: WebsiteStatus | null;
}

@Component({
  selector: 'app-websites-page',
  imports: [
    MatTableModule,
    MatPaginatorModule,
    MatFormFieldModule,
    MatInputModule,
    MatSelectModule,
    MatButtonModule,
    MatProgressBarModule,
  ],
  template: `
    <section class="page">
      <header class="page-header">
        <h1>Web siteleri</h1>
        @if (auth.canEdit()) {
          <button mat-flat-button type="button" (click)="openDialog(null)">Yeni web sitesi</button>
        }
      </header>

      <div class="toolbar-row">
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Ara (ad veya alan adı)</mat-label>
          <input matInput [value]="list.search()" (input)="list.setSearch($any($event.target).value)" maxlength="100" />
        </mat-form-field>
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Proje</mat-label>
          <mat-select [value]="list.filter().projectId" (valueChange)="list.setFilter({ projectId: $event, status: list.filter().status })">
            <mat-option [value]="null">Tümü</mat-option>
            @for (project of projects.items(); track project.id) {
              <mat-option [value]="project.id">{{ project.name }}</mat-option>
            }
          </mat-select>
        </mat-form-field>
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Durum</mat-label>
          <mat-select [value]="list.filter().status" (valueChange)="list.setFilter({ projectId: list.filter().projectId, status: $event })">
            <mat-option [value]="null">Tümü</mat-option>
            @for (option of statuses; track option.value) {
              <mat-option [value]="option.value">{{ option.label }}</mat-option>
            }
          </mat-select>
        </mat-form-field>
      </div>

      <div class="table-card">
        @if (list.loading()) {
          <mat-progress-bar mode="indeterminate" aria-label="Yükleniyor" />
        }
        <table mat-table [dataSource]="list.result()?.items ?? []">
          <ng-container matColumnDef="name">
            <th mat-header-cell *matHeaderCellDef>Site</th>
            <td mat-cell *matCellDef="let row">
              {{ row.name }}
              <div>
                <!-- URLs passed the server's http(s) policy; Angular sanitizes the href as well. -->
                <a [href]="row.url" target="_blank" rel="noopener noreferrer">{{ row.url }}</a>
              </div>
            </td>
          </ng-container>
          <ng-container matColumnDef="project">
            <th mat-header-cell *matHeaderCellDef>Proje</th>
            <td mat-cell *matCellDef="let row">{{ projects.nameOf(row.projectId) }}</td>
          </ng-container>
          <ng-container matColumnDef="status">
            <th mat-header-cell *matHeaderCellDef>Durum</th>
            <td mat-cell *matCellDef="let row">
              <span class="status-chip" [class.inactive]="row.status !== 'Active'">{{ statusLabel(row.status) }}</span>
            </td>
          </ng-container>
          <ng-container matColumnDef="actions">
            <th mat-header-cell *matHeaderCellDef><span class="cdk-visually-hidden">İşlemler</span></th>
            <td mat-cell *matCellDef="let row" class="actions-cell">
              @if (auth.canEdit()) {
                <button mat-button type="button" (click)="openDialog(row)">Düzenle</button>
              }
              @if (auth.canAdmin()) {
                <button mat-button type="button" (click)="remove(row)">Sil</button>
              }
            </td>
          </ng-container>

          <tr mat-header-row *matHeaderRowDef="columns"></tr>
          <tr mat-row *matRowDef="let row; columns: columns"></tr>
        </table>

        @if (list.result()?.totalCount === 0 && !list.loading()) {
          <p class="empty-state">Bu kriterlere uyan web sitesi yok.</p>
        }

        <mat-paginator
          [length]="list.result()?.totalCount ?? 0"
          [pageIndex]="list.pageIndex()"
          [pageSize]="list.pageSize()"
          [pageSizeOptions]="[10, 20, 50, 100]"
          (page)="list.page($event)"
        />
      </div>
    </section>
  `,
})
export class WebsitesPage {
  private readonly api = inject(WebsitesApi);
  private readonly projectsApi = inject(ProjectsApi);
  private readonly dialog = inject(MatDialog);
  private readonly notifier = inject(Notifier);
  protected readonly auth = inject(AuthService);

  /** Pre-selects a project when navigated from the projects page (?projectId=...). */
  readonly projectId = input<string>();

  protected readonly statuses = entries(websiteStatusLabels);
  protected readonly columns = ['name', 'project', 'status', 'actions'];
  protected readonly projects = new Lookup<Project>(() => this.projectsApi.list(LOOKUP_PAGE));
  protected readonly list = new PagedList<Website, WebsiteFilter>({ projectId: null, status: null }, (state) =>
    this.api.list({
      search: state.search,
      projectId: state.filter.projectId,
      status: state.filter.status,
      page: state.pageIndex + 1,
      pageSize: state.pageSize,
    }),
  );

  ngOnInit(): void {
    const projectId = this.projectId();
    if (projectId) {
      this.list.setFilter({ projectId, status: null });
    }
  }

  protected statusLabel(status: WebsiteStatus): string {
    return websiteStatusLabels[status];
  }

  protected openDialog(website: Website | null): void {
    const data: WebsiteDialogData = { website, projects: this.projects.items(), defaultProjectId: this.list.filter().projectId };
    this.dialog
      .open(WebsiteDialog, { data, width: '560px', maxWidth: '95vw' })
      .afterClosed()
      .pipe(filter(Boolean))
      .subscribe((saved: Website) => {
        this.notifier.success(website ? `"${saved.name}" güncellendi.` : `"${saved.name}" eklendi.`);
        this.list.reload();
      });
  }

  protected remove(website: Website): void {
    confirm(this.dialog, {
      title: 'Web sitesini sil',
      message: `"${website.name}" (${website.url}) kalıcı olarak silinecek. Bu işlem geri alınamaz.`,
      confirmText: 'Sil',
    })
      .pipe(
        filter(Boolean),
        switchMap(() => this.api.delete(website.id)),
      )
      .subscribe({
        next: () => {
          this.notifier.success(`"${website.name}" silindi.`);
          this.list.reload();
        },
        error: (e: unknown) => this.notifier.error(toApiError(e)),
      });
  }
}
