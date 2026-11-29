import { Component, computed, inject, signal } from '@angular/core';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatButtonModule } from '@angular/material/button';
import { Router, RouterLink } from '@angular/router';
import { MAX_FLOW_FILE_BYTES, flowFileName, parseFlowFile, toFlowFile } from './flow-transfer';
import { forkJoin } from 'rxjs';
import { toApiError } from '../../core/api/api-error';
import {
  AutomationApi,
  AutomationCatalog,
  RunStatus,
  WorkflowListItem,
  WorkflowTemplate,
  filterTemplates,
  formatDateTime,
  runStatusLabels,
  templatePreview,
} from '../../core/api/automation-api';
import { Icon } from '../../shared/icon';
import { Notifier } from '../../shared/notifier.service';
import { TimeAgoPipe } from '../../shared/time-ago';

/** Akış Stüdyosu: list of the agency's workflows and the ready-made templates (Owner/Admin). */
@Component({
  selector: 'app-automation-page',
  imports: [MatButtonModule, MatFormFieldModule, MatInputModule, RouterLink, Icon, TimeAgoPipe],
  styles: `
    .flows {
      display: grid;
      gap: 12px;
    }
    .flow {
      display: grid;
      grid-template-columns: 1fr auto;
      gap: 8px 16px;
      align-items: center;
    }
    .flow h2 {
      font: var(--mat-sys-title-medium);
      margin: 0;
    }
    .flow h2 a {
      color: inherit;
      text-decoration: none;
    }
    .flow h2 a:hover {
      text-decoration: underline;
    }
    .meta {
      display: flex;
      flex-wrap: wrap;
      gap: 6px 14px;
      align-items: center;
      color: var(--ah-muted);
      font: var(--mat-sys-body-small);
      margin-top: 4px;
    }
    .buttons {
      display: flex;
      gap: 4px;
      flex-wrap: wrap;
      justify-content: flex-end;
    }
    .pill {
      font: var(--mat-sys-label-small);
      padding: 2px 8px;
      border-radius: 999px;
      background: color-mix(in srgb, var(--ah-idle) 18%, transparent);
      color: var(--ah-muted);
    }
    .pill.on {
      background: color-mix(in srgb, var(--ah-good) 16%, transparent);
      color: var(--ah-good);
    }
    .pill.warn {
      background: color-mix(in srgb, var(--ah-warn) 16%, transparent);
      color: var(--ah-warn);
    }
    .pill.bad {
      background: color-mix(in srgb, var(--ah-bad) 14%, transparent);
      color: var(--ah-bad);
    }
    .templates {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(240px, 1fr));
      gap: 12px;
    }
    .template {
      display: flex;
      flex-direction: column;
      gap: 6px;
      text-align: left;
      cursor: pointer;
      color: inherit;
      font: inherit;
      text-decoration: none;
    }
    .template:hover {
      background: var(--ah-card-hover);
    }
    .template strong {
      font: var(--mat-sys-title-small);
    }
    .gallery-bar {
      display: flex;
      flex-wrap: wrap;
      gap: 8px;
      align-items: center;
      margin-bottom: 12px;
    }
    .cat {
      border: 1px solid var(--ah-outline);
      border-radius: 999px;
      padding: 4px 12px;
      background: transparent;
      color: inherit;
      font: var(--mat-sys-label-medium);
      cursor: pointer;
    }
    .cat.active {
      background: color-mix(in srgb, var(--ah-primary) 18%, transparent);
      border-color: var(--ah-primary);
    }
    .preview {
      display: flex;
      flex-wrap: wrap;
      gap: 4px;
      align-items: center;
      font: var(--mat-sys-body-small);
      color: var(--ah-muted);
      margin-top: 4px;
    }
    .preview .node {
      border: 1px solid var(--ah-outline);
      border-radius: 8px;
      padding: 1px 6px;
      color: var(--ah-on-surface);
    }
    .preview .node.start {
      border-color: var(--ah-good);
    }
    .tag {
      font: var(--mat-sys-label-small);
      color: var(--ah-muted);
    }
    .how {
      margin: 0;
      padding-left: 18px;
      color: var(--ah-muted);
      font: var(--mat-sys-body-small);
      display: grid;
      gap: 4px;
    }
    @media (max-width: 700px) {
      .flow {
        grid-template-columns: 1fr;
      }
      .buttons {
        justify-content: flex-start;
      }
    }
  `,
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <h1>Akış Stüdyosu</h1>
          <div class="subtitle">Kod yazmadan iş akışı kurun: bir şey olduğunda (tetikleyici), şartlar uyuyorsa (koşullar), şunları yap (eylemler).</div>
        </div>
        <div class="buttons">
          <input #importFile type="file" accept=".json,application/json" hidden (change)="importFlow($event)" />
          <button mat-stroked-button type="button" (click)="importFile.click()" [disabled]="busy()">İçe aktar</button>
          <a mat-flat-button routerLink="/automation/new">Yeni akış</a>
        </div>
      </header>

      @if (loaded() && flows().length === 0) {
        <div class="panel">
          <h2>Nasıl çalışır?</h2>
          <ol class="how">
            <li>Bir tetikleyici seçin: örneğin "Site erişilemiyor", "Teklif kabul edildi" ya da "Her pazartesi 09:00".</li>
            <li>İsterseniz koşul ekleyin: "Tutar 10.000'den büyükse" gibi.</li>
            <li>Eylemleri sıralayın: görev aç, ekibe e-posta gönder, Teams/Telegram'a yaz, CRM takibi ekle.</li>
            <li>Test edin, sonra yayınlayın. Yayınlanan sürüm değişmez; düzenlemeler yeniden yayınlanana kadar taslakta kalır.</li>
          </ol>
        </div>
      }

      @if (flows().length > 0) {
        <div class="flows">
          @for (f of flows(); track f.id) {
            <div class="panel flow">
              <div>
                <h2>
                  <a [routerLink]="['/automation', f.id]">{{ f.name }}</a>
                </h2>
                <div class="meta">
                  <span>{{ f.triggerSummary }}</span>
                  <span>{{ f.actionCount }} eylem</span>
                  @if (f.publishedVersion === 0) {
                    <span class="pill">Taslak · yayınlanmadı</span>
                  } @else if (f.isEnabled) {
                    <span class="pill on">Yayında · s{{ f.publishedVersion }}</span>
                  } @else {
                    <span class="pill">Kapalı · s{{ f.publishedVersion }}</span>
                  }
                  @if (f.publishedVersion > 0 && f.hasUnpublishedChanges) {
                    <span class="pill warn">Yayınlanmamış değişiklik</span>
                  }
                  @if (f.lastRunStatus; as status) {
                    <span>Son çalışma: <span class="pill" [class.on]="status === 'Succeeded'" [class.bad]="status === 'Failed'" [class.warn]="status === 'RateLimited'">{{ statusLabel(status) }}</span>
                      {{ f.lastRunAtUtc | timeAgo }}</span>
                  }
                  @if (f.nextRunAtUtc) {
                    <span>Sıradaki: {{ dateTime(f.nextRunAtUtc) }}</span>
                  }
                  <span>Son 7 gün: {{ f.runsLast7Days }} çalışma@if (f.failuresLast7Days > 0) {, <span class="pill bad">{{ f.failuresLast7Days }} hata</span>}</span>
                </div>
                @if (f.description) {
                  <div class="meta">{{ f.description }}</div>
                }
              </div>
              <div class="buttons">
                @if (f.publishedVersion > 0) {
                  <button mat-button type="button" (click)="toggle(f)" [disabled]="busy()">{{ f.isEnabled ? 'Kapat' : 'Aç' }}</button>
                }
                <button mat-button type="button" (click)="exportFlow(f)" [disabled]="busy()">Dışa aktar</button>
                <a mat-stroked-button [routerLink]="['/automation', f.id]">Düzenle</a>
              </div>
            </div>
          }
        </div>
      }

      @if (templates().length > 0) {
        <div class="panel">
          <h2>Şablon galerisi</h2>
          <p class="muted">Bir şablonla başlayın; açılan taslağı tuvalde dilediğiniz gibi değiştirip yayınlayabilirsiniz.</p>
          <div class="gallery-bar">
            <button type="button" class="cat" [class.active]="category() === ''" (click)="category.set('')">Tümü ({{ templates().length }})</button>
            @for (c of categories(); track c) {
              <button type="button" class="cat" [class.active]="category() === c" (click)="category.set(c)">{{ c }}</button>
            }
            <span style="flex: 1 1 auto"></span>
            <mat-form-field appearance="outline" subscriptSizing="dynamic">
              <mat-label>Şablon ara</mat-label>
              <input matInput maxlength="60" [value]="search()" (input)="search.set($any($event.target).value)" />
            </mat-form-field>
          </div>
          <div class="templates">
            @for (t of shownTemplates(); track t.key) {
              <a class="panel template" [routerLink]="['/automation/new']" [queryParams]="{ template: t.key }">
                <span class="tag"><app-icon name="flow" /> {{ t.category }}</span>
                <strong>{{ t.name }}</strong>
                <span class="muted">{{ t.description }}</span>
                @if (preview(t); as p) {
                  <span class="preview">
                    <span class="node start">{{ p.trigger }}</span>
                    @for (s of p.steps; track $index) {
                      <span>→</span><span class="node">{{ s }}</span>
                    }
                  </span>
                }
              </a>
            } @empty {
              <p class="muted">Aramaya uyan şablon yok.</p>
            }
          </div>
        </div>
      }
    </section>
  `,
})
export class AutomationPage {
  private readonly api = inject(AutomationApi);
  private readonly notifier = inject(Notifier);
  private readonly router = inject(Router);

  protected readonly flows = signal<WorkflowListItem[]>([]);
  protected readonly templates = signal<WorkflowTemplate[]>([]);
  private readonly catalog = signal<AutomationCatalog | null>(null);
  protected readonly category = signal('');
  protected readonly search = signal('');
  protected readonly categories = computed(() => [...new Set(this.templates().map((t) => t.category))].sort((a, b) => a.localeCompare(b, 'tr')));
  protected readonly shownTemplates = computed(() => filterTemplates(this.templates(), this.category(), this.search()));
  protected readonly loaded = signal(false);
  protected readonly busy = signal(false);

  constructor() {
    forkJoin({ flows: this.api.list(), catalog: this.api.catalog() }).subscribe({
      next: ({ flows, catalog }) => {
        this.flows.set(flows);
        this.templates.set(catalog.templates);
        this.catalog.set(catalog);
        this.loaded.set(true);
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  protected readonly dateTime = formatDateTime;

  protected preview(template: WorkflowTemplate): { trigger: string; steps: string[] } | null {
    const catalog = this.catalog();
    return catalog ? templatePreview(template, catalog) : null;
  }

  protected statusLabel(status: RunStatus): string {
    return runStatusLabels[status];
  }

  protected toggle(flow: WorkflowListItem): void {
    this.busy.set(true);
    this.api.setEnabled(flow.id, !flow.isEnabled).subscribe({
      next: () => {
        this.notifier.success(flow.isEnabled ? 'Akış kapatıldı.' : 'Akış açıldı.');
        this.busy.set(false);
        this.reload();
      },
      error: (e: unknown) => {
        this.notifier.error(toApiError(e));
        this.busy.set(false);
      },
    });
  }

  /** Downloads the draft of a flow as a JSON file. */
  protected exportFlow(flow: WorkflowListItem): void {
    this.busy.set(true);
    this.api.get(flow.id).subscribe({
      next: (detail) => {
        const blob = new Blob([JSON.stringify(toFlowFile(detail), null, 2)], { type: 'application/json' });
        const url = URL.createObjectURL(blob);
        const link = document.createElement('a');
        link.href = url;
        link.download = flowFileName(detail.name);
        link.click();
        URL.revokeObjectURL(url);
        this.busy.set(false);
      },
      error: (e: unknown) => {
        this.notifier.error(toApiError(e));
        this.busy.set(false);
      },
    });
  }

  /** Creates an unpublished draft from an exported file; the server validates the definition. */
  protected async importFlow(event: Event): Promise<void> {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    input.value = '';
    if (!file) {
      return;
    }
    if (file.size > MAX_FLOW_FILE_BYTES) {
      this.notifier.error('Dosya çok büyük.');
      return;
    }
    const parsed = parseFlowFile(await file.text());
    if (!parsed.ok) {
      this.notifier.error(parsed.error);
      return;
    }
    this.busy.set(true);
    this.api.create(parsed.input).subscribe({
      next: (created) => {
        this.busy.set(false);
        this.notifier.success('Akış taslak olarak içe aktarıldı.');
        void this.router.navigate(['/automation', created.id]);
      },
      error: (e: unknown) => {
        this.notifier.error(toApiError(e));
        this.busy.set(false);
      },
    });
  }

  private reload(): void {
    this.api.list().subscribe({
      next: (flows) => this.flows.set(flows),
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }
}
