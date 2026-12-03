import { DatePipe } from '@angular/common';
import { Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatDialog } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { Router, RouterLink } from '@angular/router';
import { filter, switchMap } from 'rxjs';
import { toApiError } from '../../core/api/api-error';
import {
  FORM_FIELD_TYPES,
  FormDetail,
  FormField,
  FormFieldType,
  FormInput,
  FormsApi,
  LeadMapping,
  Submission,
  fieldTypeLabels,
  keyFromLabel,
  iframeSnippet,
  linkSnippet,
  publicFormUrl,
  uniqueKey,
} from '../../core/api/customization-api';
import { confirm } from '../../shared/confirm-dialog';
import { Notifier } from '../../shared/notifier.service';

/** Keys the server reserves for Akış Stüdyosu fields of the "Form gönderildi" trigger. */
const RESERVED = ['formId', 'formName', 'submissionId', 'leadId', 'workflowName', 'runDate', 'approvedBy', 'approvalComment', 'createdTaskTitle', 'emailRecipientCount', 'createdTaskDue', 'crmFollowUpCreated', 'hp'];

interface EditableField extends FormField {
  /** Not saved yet: the key still follows the label. */
  fresh: boolean;
  optionsText: string;
}

/** Form oluşturucu (Owner/Admin): questions, CRM lead mapping, publishing, link and received submissions. */
@Component({
  selector: 'app-form-editor-page',
  imports: [DatePipe, MatButtonModule, MatCheckboxModule, MatFormFieldModule, MatInputModule, MatSelectModule, RouterLink],
  styles: `
    .grid {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(220px, 1fr));
      gap: 0 12px;
      align-items: start;
    }
    .wide {
      grid-column: 1 / -1;
    }
    .question {
      border: 1px solid var(--ah-outline);
      border-radius: 12px;
      padding: 12px 14px 0;
      margin-bottom: 10px;
      background: var(--ah-bg);
    }
    .question-head {
      display: flex;
      gap: 6px;
      align-items: center;
      margin-bottom: 6px;
    }
    .question-head strong {
      flex: 1 1 auto;
    }
    .meta {
      color: var(--ah-muted);
      font: var(--mat-sys-body-small);
    }
    .errors {
      border: 1px solid var(--ah-bad);
      border-radius: 12px;
      padding: 8px 16px;
      color: var(--ah-bad);
      margin-bottom: 12px;
    }
    pre {
      background: var(--ah-bg);
      border: 1px solid var(--ah-outline);
      border-radius: 8px;
      padding: 8px 10px;
      font: 12px/1.5 ui-monospace, Consolas, monospace;
      white-space: pre-wrap;
      word-break: break-all;
    }
    .bar {
      display: flex;
      flex-wrap: wrap;
      gap: 8px;
      align-items: center;
    }
    .answers {
      list-style: none;
      padding: 0;
      margin: 0;
      display: grid;
      gap: 8px;
    }
    .answers li {
      border: 1px solid var(--ah-outline);
      border-radius: 10px;
      padding: 8px 12px;
    }
    dl {
      display: grid;
      grid-template-columns: max-content 1fr;
      gap: 2px 12px;
      margin: 4px 0 0;
      font: var(--mat-sys-body-small);
    }
    dt {
      color: var(--ah-muted);
    }
    dd {
      margin: 0;
      white-space: pre-line;
      word-break: break-word;
    }
  `,
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <a routerLink="/forms" class="muted">← Formlar</a>
          <h1>{{ detail() ? name() || 'Form' : 'Yeni form' }}</h1>
        </div>
      </header>

      @if (errorList().length > 0) {
        <div class="errors" role="alert">
          @for (m of errorList(); track $index) {
            <div>{{ m }}</div>
          }
        </div>
      }

      <div class="panel">
        <div class="grid">
          <mat-form-field appearance="outline">
            <mat-label>Form adı</mat-label>
            <input matInput maxlength="100" [value]="name()" (input)="name.set($any($event.target).value)" />
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>Gönderim sonrası mesaj (isteğe bağlı)</mat-label>
            <input matInput maxlength="300" [value]="successMessage()" (input)="successMessage.set($any($event.target).value)" placeholder="Teşekkürler, başvurunuz alındı." />
          </mat-form-field>
          <mat-form-field appearance="outline" class="wide">
            <mat-label>Açıklama (formun üstünde görünür)</mat-label>
            <textarea matInput rows="2" maxlength="1000" [value]="description()" (input)="description.set($any($event.target).value)"></textarea>
          </mat-form-field>
        </div>
      </div>

      <div class="panel">
        <h2>Sorular</h2>
        @for (f of fields(); track $index; let i = $index; let first = $first; let last = $last) {
          <div class="question">
            <div class="question-head">
              <strong>{{ i + 1 }}. {{ f.label || 'Yeni soru' }}</strong>
              <span class="meta"><code>{{ f.key }}</code></span>
              <button mat-button type="button" (click)="move(i, -1)" [disabled]="first" aria-label="Yukarı taşı">↑</button>
              <button mat-button type="button" (click)="move(i, 1)" [disabled]="last" aria-label="Aşağı taşı">↓</button>
              <button mat-button type="button" (click)="removeField(i)">Kaldır</button>
            </div>
            <div class="grid">
              <mat-form-field appearance="outline">
                <mat-label>Soru</mat-label>
                <input matInput maxlength="100" [value]="f.label" (input)="setLabel(i, $any($event.target).value)" />
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>Tür</mat-label>
                <mat-select [value]="f.type" (selectionChange)="patchField(i, { type: $event.value })">
                  @for (t of types; track t) {
                    <mat-option [value]="t">{{ typeLabels[t] }}</mat-option>
                  }
                </mat-select>
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>İpucu (isteğe bağlı)</mat-label>
                <input matInput maxlength="100" [value]="f.placeholder ?? ''" (input)="patchField(i, { placeholder: $any($event.target).value || null })" />
              </mat-form-field>
              <mat-checkbox [checked]="f.required" (change)="patchField(i, { required: $event.checked })" style="margin-top: 12px">Zorunlu</mat-checkbox>
              @if (f.type === 'Choice') {
                <mat-form-field appearance="outline" class="wide">
                  <mat-label>Seçenekler (her satıra bir tane)</mat-label>
                  <textarea matInput rows="3" [value]="f.optionsText" (input)="patchField(i, { optionsText: $any($event.target).value })"></textarea>
                </mat-form-field>
              }
            </div>
          </div>
        }
        <button mat-stroked-button type="button" (click)="addField()" [disabled]="fields().length >= 20">Soru ekle</button>
      </div>

      <div class="panel">
        <h2>CRM</h2>
        <mat-checkbox [checked]="createLead()" (change)="createLead.set($event.checked)">Her başvuruda CRM'e aday ekle (kaynak: Web sitesi)</mat-checkbox>
        @if (createLead()) {
          <div class="grid" style="margin-top: 12px">
            @for (m of mappingRows; track m.key) {
              <mat-form-field appearance="outline">
                <mat-label>{{ m.label }}</mat-label>
                <mat-select [value]="mapping()[m.key]" (selectionChange)="setMapping(m.key, $event.value)">
                  @if (m.key !== 'nameField') {
                    <mat-option [value]="null">— Yok —</mat-option>
                  }
                  @for (f of fieldsOfType(m.types); track f.key) {
                    <mat-option [value]="f.key">{{ f.label }}</mat-option>
                  }
                </mat-select>
              </mat-form-field>
            }
          </div>
          <p class="meta">Diğer cevaplar adayın notlarına yazılır.</p>
        }
      </div>

      <div class="panel bar">
        <mat-checkbox [checked]="isPublished()" (change)="isPublished.set($event.checked)">Yayında (bağlantıya sahip herkes doldurabilir)</mat-checkbox>
        <span style="flex: 1 1 auto"></span>
        <button mat-flat-button type="button" (click)="save()" [disabled]="busy()">Kaydet</button>
        @if (detail(); as d) {
          <button mat-button type="button" (click)="rotate()" [disabled]="busy()">Bağlantıyı yenile</button>
          <button mat-button type="button" (click)="remove()" [disabled]="busy()">Sil</button>
        }
      </div>

      @if (detail(); as d) {
        <div class="panel">
          <h2>Bağlantı</h2>
          @if (d.isPublished) {
            <p><a [href]="link(d)" target="_blank" rel="noopener">{{ link(d) }}</a></p>
            <p class="meta">Web sitenize sayfanın içine gömmek için (iframe):</p>
            <pre>{{ embed(d) }}</pre>
            <p class="meta">İkinci satır (script) isteğe bağlıdır: çerçeveyi formun yüksekliğine göre otomatik ayarlar.</p>
            <p class="meta">Ya da düğme / bağlantı olarak eklemek için:</p>
            <pre>{{ snippet(d) }}</pre>
            <p class="meta">
              Bağlantı tahmin edilemez bir anahtar içerir. Spam alırsanız "Bağlantıyı yenile" ile eskisini geçersiz kılın. Yalnızca bu form sayfası gömülebilir;
              panelin diğer sayfaları başka sitelerin içine açılamaz.
            </p>
          } @else {
            <p class="muted">Form kapalı; bağlantı çalışmaz. Yayına almak için "Yayında"yı işaretleyip kaydedin.</p>
          }
        </div>

        <div class="panel">
          <div class="bar">
            <h2 style="margin: 0">Başvurular ({{ d.submissionCount }})</h2>
            <span style="flex: 1 1 auto"></span>
            <button mat-button type="button" (click)="loadSubmissions()">Yenile</button>
          </div>
          @if (submissions().length === 0) {
            <p class="muted">Henüz başvuru yok.</p>
          }
          <ul class="answers" style="margin-top: 12px">
            @for (s of submissions(); track s.id) {
              <li>
                <span class="meta">{{ s.submittedAtUtc | date: 'dd.MM.yyyy HH:mm' }}</span>
                @if (s.leadId) {
                  · <a routerLink="/crm/leads">CRM adayı oluşturuldu</a>
                }
                <dl>
                  @for (a of s.answers; track $index) {
                    <dt>{{ a.label }}</dt>
                    <dd>
                      @if (a.fileId) {
                        <button mat-button type="button" (click)="download(d.id, s.id, a.fileId, a.value)" [attr.aria-label]="a.value + ' dosyasını indir'">⬇ {{ a.value }}</button>
                      } @else {
                        {{ a.value }}
                      }
                    </dd>
                  }
                </dl>
              </li>
            }
          </ul>
        </div>
      }
    </section>
  `,
})
export class FormEditorPage implements OnInit {
  private readonly api = inject(FormsApi);
  private readonly notifier = inject(Notifier);
  private readonly dialog = inject(MatDialog);
  private readonly router = inject(Router);

  /** Route parameter: a form id or "new". */
  readonly id = input<string>();

  protected readonly types = FORM_FIELD_TYPES;
  protected readonly typeLabels = fieldTypeLabels;
  protected readonly mappingRows: { key: keyof LeadMapping; label: string; types: FormFieldType[] }[] = [
    { key: 'nameField', label: 'Aday adı', types: ['Text'] },
    { key: 'emailField', label: 'E-posta', types: ['Email'] },
    { key: 'phoneField', label: 'Telefon', types: ['Phone'] },
    { key: 'companyField', label: 'Firma', types: ['Text'] },
  ];

  protected readonly detail = signal<FormDetail | null>(null);
  protected readonly name = signal('Müşteri talep formu');
  protected readonly description = signal('');
  protected readonly successMessage = signal('');
  protected readonly fields = signal<EditableField[]>([]);
  protected readonly createLead = signal(true);
  protected readonly mapping = signal<LeadMapping>({ nameField: null, emailField: null, phoneField: null, companyField: null });
  protected readonly isPublished = signal(true);
  protected readonly submissions = signal<Submission[]>([]);
  protected readonly busy = signal(false);
  protected readonly errors = signal<Record<string, string[]>>({});
  protected readonly errorList = computed(() => Object.values(this.errors()).flat());

  ngOnInit(): void {
    const id = this.id();
    if (id && id !== 'new') {
      this.api.get(id).subscribe({
        next: (form) => {
          this.apply(form);
          this.loadSubmissions();
        },
        error: (e: unknown) => this.notifier.error(toApiError(e)),
      });
    } else {
      // A useful start: name, e-mail, phone, request and consent.
      this.fields.set([
        field('Ad soyad', 'Text', true, []),
        field('E-posta', 'Email', true, []),
        field('Telefon', 'Phone', false, []),
        field('Talebiniz', 'LongText', true, []),
        field('KVKK aydınlatma metnini okudum, onaylıyorum', 'Checkbox', true, []),
      ]);
      this.mapping.set({ nameField: 'adSoyad', emailField: 'ePosta', phoneField: 'telefon', companyField: null });
    }
  }

  protected link(form: FormDetail): string {
    return publicFormUrl(window.location.origin, form.publicToken);
  }

  /** Downloads an attachment: fetched with the sign-in cookie, then saved under its own name. */
  protected download(formId: string, submissionId: string, fileId: string, name: string): void {
    this.api.downloadFile(formId, submissionId, fileId).subscribe({
      next: (blob) => {
        const url = URL.createObjectURL(blob);
        const link = document.createElement('a');
        link.href = url;
        link.download = name;
        link.click();
        URL.revokeObjectURL(url);
      },
      error: () => this.notifier.error('Dosya indirilemedi (süresi dolmuş ya da silinmiş olabilir).'),
    });
  }

  protected embed(form: FormDetail): string {
    return iframeSnippet(window.location.origin, form.publicToken, form.name);
  }

  protected snippet(form: FormDetail): string {
    return linkSnippet(window.location.origin, form.publicToken, form.name);
  }

  protected fieldsOfType(types: FormFieldType[]): EditableField[] {
    return this.fields().filter((f) => types.includes(f.type) && f.key);
  }

  protected addField(): void {
    this.fields.update((list) => [...list, field('', 'Text', false, list.map((f) => f.key))]);
  }

  protected setLabel(index: number, label: string): void {
    this.fields.update((list) =>
      list.map((f, i) =>
        i !== index
          ? f
          : {
              ...f,
              label,
              key: f.fresh ? uniqueKey(keyFromLabel(label), [...RESERVED, ...list.filter((_, j) => j !== index).map((x) => x.key)]) : f.key,
            },
      ),
    );
  }

  protected patchField(index: number, change: Partial<EditableField>): void {
    this.fields.update((list) => list.map((f, i) => (i === index ? { ...f, ...change } : f)));
  }

  protected move(index: number, delta: number): void {
    this.fields.update((list) => {
      const next = [...list];
      const target = index + delta;
      if (target >= 0 && target < next.length) {
        [next[index], next[target]] = [next[target], next[index]];
      }
      return next;
    });
  }

  protected removeField(index: number): void {
    const removed = this.fields()[index];
    this.fields.update((list) => list.filter((_, i) => i !== index));
    this.mapping.update((m) => {
      const next = { ...m };
      for (const key of Object.keys(next) as (keyof LeadMapping)[]) {
        if (next[key] === removed?.key) {
          next[key] = null;
        }
      }
      return next;
    });
  }

  protected setMapping(key: keyof LeadMapping, value: string | null): void {
    this.mapping.update((m) => ({ ...m, [key]: value }));
  }

  protected save(): void {
    const input: FormInput = {
      name: this.name().trim(),
      description: this.description().trim() || null,
      successMessage: this.successMessage().trim() || null,
      fields: this.fields().map((f) => ({
        key: f.key,
        label: f.label.trim(),
        type: f.type,
        required: f.required,
        options: f.type === 'Choice' ? f.optionsText.split('\n').map((o) => o.trim()).filter(Boolean) : null,
        placeholder: f.placeholder,
      })),
      createLead: this.createLead(),
      leadMapping: this.mapping(),
      isPublished: this.isPublished(),
    };
    const current = this.detail();
    this.busy.set(true);
    (current ? this.api.update(current.id, input) : this.api.create(input)).subscribe({
      next: (form) => {
        this.apply(form);
        this.notifier.success('Form kaydedildi.');
        if (!current) {
          void this.router.navigate(['/forms', form.id], { replaceUrl: true });
        }
      },
      error: (e: unknown) => this.fail(e),
    });
  }

  protected rotate(): void {
    const d = this.detail();
    if (!d) {
      return;
    }
    confirm(this.dialog, { title: 'Bağlantıyı yenile', message: 'Eski bağlantı hemen çalışmaz hale gelir. Sitenizdeki düğmeyi yeni bağlantıyla güncellemeniz gerekir.', confirmText: 'Yenile' })
      .pipe(
        filter(Boolean),
        switchMap(() => this.api.rotateLink(d.id)),
      )
      .subscribe({
        next: (form) => {
          this.apply(form);
          this.notifier.success('Yeni bağlantı oluşturuldu.');
        },
        error: (e: unknown) => this.fail(e),
      });
  }

  protected remove(): void {
    const d = this.detail();
    if (!d) {
      return;
    }
    confirm(this.dialog, { title: 'Formu sil', message: `"${d.name}" formu ve ${d.submissionCount} başvurusu silinecek. Oluşturulmuş CRM adayları kalır.`, confirmText: 'Sil' })
      .pipe(
        filter(Boolean),
        switchMap(() => this.api.delete(d.id)),
      )
      .subscribe({
        next: () => {
          this.notifier.success('Form silindi.');
          void this.router.navigate(['/forms']);
        },
        error: (e: unknown) => this.fail(e),
      });
  }

  protected loadSubmissions(): void {
    const d = this.detail();
    if (!d) {
      return;
    }
    this.api.submissions(d.id).subscribe({
      next: (page) => this.submissions.set(page.items),
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  private apply(form: FormDetail): void {
    this.detail.set(form);
    this.name.set(form.name);
    this.description.set(form.description ?? '');
    this.successMessage.set(form.successMessage ?? '');
    this.fields.set(form.fields.map((f) => ({ ...f, fresh: false, optionsText: (f.options ?? []).join('\n') })));
    this.createLead.set(form.createLead);
    this.mapping.set(form.leadMapping);
    this.isPublished.set(form.isPublished);
    this.errors.set({});
    this.busy.set(false);
  }

  private fail(error: unknown): void {
    const apiError = toApiError(error, { 400: 'Formda düzeltilmesi gereken yerler var.' });
    this.errors.set(apiError.fieldErrors);
    this.notifier.error(apiError);
    this.busy.set(false);
  }
}

function field(label: string, type: FormFieldType, required: boolean, taken: string[]): EditableField {
  return {
    key: label ? uniqueKey(keyFromLabel(label), [...RESERVED, ...taken]) : uniqueKey('soru', [...RESERVED, ...taken]),
    label,
    type,
    required,
    options: null,
    placeholder: null,
    fresh: true,
    optionsText: '',
  };
}
