import { Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatDialog } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { Router, RouterLink } from '@angular/router';
import { Observable, filter, forkJoin, of, switchMap } from 'rxjs';
import { toApiError } from '../../core/api/api-error';
import {
  ActionDefinition,
  AutomationApi,
  AutomationCatalog,
  ConditionGroup,
  DayOfWeek,
  FORM_EVENT,
  RunStatus,
  ScheduleDefinition,
  ScheduleFrequency,
  TestResult,
  TriggerField,
  TriggerKind,
  WebhookFieldDefinition,
  WebhookInfo,
  WorkflowDefinition,
  WorkflowDetail,
  WorkflowRun,
  changeTriggerKind,
  dayLabels,
  describeTrigger,
  emptyDefinition,
  errorsAt,
  flattenActions,
  formatDateTime,
  frequencyLabels,
  pruneForTrigger,
  runStatusLabels,
  stepStatusLabels,
  triggerKindLabels,
  visibleFields,
  webhookExample,
} from '../../core/api/automation-api';
import { Assignee, TasksApi } from '../../core/api/work-api';
import { confirm } from '../../shared/confirm-dialog';
import { Notifier } from '../../shared/notifier.service';
import { ConditionEditor } from './condition-editor';
import { StepList } from './step-list';
import { diffDefinitions } from './flow-diff';
import { FlowCanvas } from './flow-canvas';
import { MatButtonToggleModule } from '@angular/material/button-toggle';
import { zoneLabel } from '../../core/region';

const VIEW_KEY = 'ah.automation.view';
const HOURS = Array.from({ length: 24 }, (_, i) => i);
const MINUTES = Array.from({ length: 12 }, (_, i) => i * 5);
const DAYS_OF_MONTH = Array.from({ length: 28 }, (_, i) => i + 1);

/** Akış Stüdyosu editor: trigger → conditions → actions, dry run, publishing and run history (Owner/Admin). */
@Component({
  selector: 'app-workflow-editor-page',
  imports: [MatButtonModule, MatButtonToggleModule, MatFormFieldModule, MatInputModule, MatSelectModule, RouterLink, ConditionEditor, StepList, FlowCanvas],
  styles: `
    .steps {
      display: grid;
      gap: 16px;
    }
    .step-title {
      display: flex;
      align-items: baseline;
      gap: 10px;
      margin: 0 0 4px;
      font: var(--mat-sys-title-medium);
    }
    .step-no {
      display: inline-grid;
      place-items: center;
      width: 26px;
      height: 26px;
      border-radius: 50%;
      background: var(--ah-primary);
      color: var(--mat-sys-on-primary);
      font: var(--mat-sys-label-large);
      flex: none;
    }
    .help {
      color: var(--ah-muted);
      font: var(--mat-sys-body-small);
      margin: 0 0 12px;
    }
    .row {
      display: flex;
      flex-wrap: wrap;
      gap: 0 12px;
      align-items: flex-start;
    }
    .row mat-form-field {
      flex: 1 1 200px;
    }
    .row .narrow {
      flex: 0 1 130px;
    }
    .wide {
      width: 100%;
    }
    .rule {
      display: grid;
      grid-template-columns: minmax(160px, 1fr) minmax(140px, 0.8fr) minmax(160px, 1fr) auto;
      gap: 0 12px;
      align-items: start;
    }
    .action {
      border: 1px solid var(--ah-outline);
      border-radius: 12px;
      padding: 14px 16px 4px;
      margin-bottom: 12px;
      background: var(--ah-bg);
    }
    .action-head {
      display: flex;
      align-items: center;
      gap: 8px;
      margin-bottom: 8px;
    }
    .action-head strong {
      flex: 1 1 auto;
    }
    .chips {
      display: flex;
      flex-wrap: wrap;
      gap: 6px;
      margin: -8px 0 14px;
      align-items: center;
      font: var(--mat-sys-body-small);
      color: var(--ah-muted);
    }
    .chip {
      border: 1px solid var(--ah-outline);
      border-radius: 999px;
      padding: 2px 10px;
      background: transparent;
      color: var(--ah-on-surface);
      font: var(--mat-sys-label-small);
      cursor: pointer;
    }
    .chip:hover {
      background: var(--ah-card-hover);
    }
    .bar {
      display: flex;
      flex-wrap: wrap;
      gap: 8px;
      align-items: center;
    }
    .bar .spacer {
      flex: 1 1 auto;
    }
    .pill {
      font: var(--mat-sys-label-small);
      padding: 2px 8px;
      border-radius: 999px;
      background: color-mix(in srgb, var(--ah-idle) 18%, transparent);
      color: var(--ah-muted);
      white-space: nowrap;
    }
    .pill.on,
    .pill.Succeeded {
      background: color-mix(in srgb, var(--ah-good) 16%, transparent);
      color: var(--ah-good);
    }
    .pill.warn,
    .pill.RateLimited,
    .pill.Skipped {
      background: color-mix(in srgb, var(--ah-warn) 16%, transparent);
      color: var(--ah-warn);
    }
    .pill.Failed {
      background: color-mix(in srgb, var(--ah-bad) 14%, transparent);
      color: var(--ah-bad);
    }
    .errors {
      border: 1px solid var(--ah-bad);
      border-radius: 12px;
      padding: 10px 16px;
      color: var(--ah-bad);
    }
    .errors ul {
      margin: 4px 0 0;
      padding-left: 18px;
    }
    .field-error {
      color: var(--ah-bad);
      font: var(--mat-sys-body-small);
      margin: -14px 0 12px;
    }
    .results {
      display: grid;
      gap: 8px;
      margin: 0;
      padding: 0;
      list-style: none;
    }
    .results li {
      border: 1px solid var(--ah-outline);
      border-radius: 10px;
      padding: 8px 12px;
    }
    dl {
      display: grid;
      grid-template-columns: max-content 1fr;
      gap: 2px 12px;
      margin: 6px 0 0;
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
    .run-head {
      display: flex;
      flex-wrap: wrap;
      gap: 6px 12px;
      align-items: center;
      cursor: pointer;
      background: none;
      border: 0;
      padding: 0;
      color: inherit;
      font: inherit;
      text-align: left;
      width: 100%;
    }
    .example {
      background: var(--ah-bg);
      border: 1px solid var(--ah-outline);
      border-radius: 8px;
      padding: 10px 12px;
      font: 12px/1.5 ui-monospace, Consolas, monospace;
      white-space: pre-wrap;
      word-break: break-all;
      margin: 8px 0 0;
    }
    code {
      word-break: break-all;
    }
    .sample {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(220px, 1fr));
      gap: 0 12px;
    }
    @media (max-width: 760px) {
      .rule {
        grid-template-columns: 1fr;
      }
    }
  `,
  template: `
    <section class="page">
      <header class="page-header">
        <div>
          <a routerLink="/automation" class="muted">← Akış Stüdyosu</a>
          <h1>{{ isNew() ? 'Yeni akış' : name() || 'Akış' }}</h1>
          <div class="subtitle bar">
            @if (detail(); as d) {
              @if (d.publishedVersion === 0) {
                <span class="pill">Taslak · henüz yayınlanmadı</span>
              } @else if (d.isEnabled) {
                <span class="pill on">Yayında · sürüm {{ d.publishedVersion }}</span>
              } @else {
                <span class="pill">Kapalı · sürüm {{ d.publishedVersion }}</span>
              }
              @if (d.publishedVersion > 0 && (d.hasUnpublishedChanges || dirty())) {
                <span class="pill warn">Yayınlanmamış değişiklik var</span>
              }
              @if (d.nextRunAtUtc) {
                <span>Sıradaki çalışma: {{ dateTime(d.nextRunAtUtc) }}</span>
              }
            } @else {
              <span>Taslak kaydedilene kadar hiçbir şey çalışmaz.</span>
            }
          </div>
        </div>
      </header>

      @if (changes().length > 0) {
        <details class="panel">
          <summary>Yayındaki sürümden farklar ({{ changes().length }}, kayıtlı taslağa göre)</summary>
          <ul>
            @for (c of changes(); track $index) {
              <li>{{ c.kind === 'added' ? '＋' : c.kind === 'removed' ? '－' : '～' }} {{ c.text }}</li>
            }
          </ul>
        </details>
      }

      @if (catalog(); as cat) {
        @if (allErrors().length > 0) {
          <div class="errors" role="alert">
            <strong>Akışta düzeltilmesi gereken yerler var:</strong>
            <ul>
              @for (m of allErrors(); track $index) {
                <li>{{ m }}</li>
              }
            </ul>
          </div>
        }

        <div class="steps">
          <div class="panel">
            <div class="row">
              <mat-form-field appearance="outline">
                <mat-label>Akışın adı</mat-label>
                <input matInput [value]="name()" (input)="setName($any($event.target).value)" maxlength="100" required />
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>Açıklama (isteğe bağlı)</mat-label>
                <input matInput [value]="description()" (input)="setDescription($any($event.target).value)" maxlength="500" />
              </mat-form-field>
            </div>
          </div>

          <!-- 1. Trigger -->
          <div class="panel">
            <h2 class="step-title"><span class="step-no">1</span> Ne zaman çalışsın?</h2>
            <p class="help">Tetikleyici, akışı başlatan şeydir.</p>
            <div class="row">
              <mat-form-field appearance="outline">
                <mat-label>Tetikleyici türü</mat-label>
                <mat-select [value]="def().trigger.kind" (selectionChange)="setTriggerKind($event.value)">
                  @for (k of triggerKinds; track k) {
                    <mat-option [value]="k">{{ kindLabels[k] }}</mat-option>
                  }
                </mat-select>
              </mat-form-field>

              @if (def().trigger.kind === 'Event') {
                <mat-form-field appearance="outline">
                  <mat-label>Olay</mat-label>
                  <mat-select [value]="def().trigger.eventType" (selectionChange)="setEventType($event.value)">
                    @for (e of cat.events; track e.type) {
                      <mat-option [value]="e.type">{{ e.label }}</mat-option>
                    }
                  </mat-select>
                </mat-form-field>
              }
            </div>
            @if (def().trigger.kind === 'Event' && def().trigger.eventType === formEvent) {
              <div class="row">
                <mat-form-field appearance="outline">
                  <mat-label>Form</mat-label>
                  <mat-select [value]="def().trigger.formId ?? null" (selectionChange)="setFormId($event.value)">
                    @for (f of cat.forms ?? []; track f.id) {
                      <mat-option [value]="f.id">{{ f.name }}</mat-option>
                    }
                  </mat-select>
                  @if ((cat.forms ?? []).length === 0) {
                    <mat-hint>Önce Formlar sayfasından bir form oluşturun.</mat-hint>
                  }
                </mat-form-field>
              </div>
              @if (err('trigger.formId'); as e) {
                <div class="field-error">{{ e }}</div>
              }
            }
            @if (def().trigger.kind === 'Event' && selectedEvent(); as ev) {
              <p class="help">{{ ev.description }}</p>
            }
            @if (err('trigger.eventType'); as e) {
              <div class="field-error">{{ e }}</div>
            }

            @if (def().trigger.kind === 'Schedule' && def().trigger.schedule; as s) {
              <div class="row">
                <mat-form-field appearance="outline">
                  <mat-label>Sıklık</mat-label>
                  <mat-select [value]="s.frequency" (selectionChange)="setFrequency($event.value)">
                    @for (f of frequencies; track f) {
                      <mat-option [value]="f">{{ frequencyLabels[f] }}</mat-option>
                    }
                  </mat-select>
                </mat-form-field>
                @if (s.frequency === 'Weekly') {
                  <mat-form-field appearance="outline">
                    <mat-label>Gün</mat-label>
                    <mat-select [value]="s.dayOfWeek" (selectionChange)="setSchedule({ dayOfWeek: $event.value })">
                      @for (d of days; track d) {
                        <mat-option [value]="d">{{ dayLabels[d] }}</mat-option>
                      }
                    </mat-select>
                  </mat-form-field>
                }
                @if (s.frequency === 'Monthly') {
                  <mat-form-field appearance="outline" class="narrow">
                    <mat-label>Ayın günü</mat-label>
                    <mat-select [value]="s.dayOfMonth" (selectionChange)="setSchedule({ dayOfMonth: $event.value })">
                      @for (d of daysOfMonth; track d) {
                        <mat-option [value]="d">{{ d }}</mat-option>
                      }
                    </mat-select>
                  </mat-form-field>
                }
                <mat-form-field appearance="outline" class="narrow">
                  <mat-label>Saat</mat-label>
                  <mat-select [value]="s.hour" (selectionChange)="setSchedule({ hour: $event.value })">
                    @for (h of hours; track h) {
                      <mat-option [value]="h">{{ pad(h) }}</mat-option>
                    }
                  </mat-select>
                </mat-form-field>
                <mat-form-field appearance="outline" class="narrow">
                  <mat-label>Dakika</mat-label>
                  <mat-select [value]="s.minute" (selectionChange)="setSchedule({ minute: $event.value })">
                    @for (m of minutes; track m) {
                      <mat-option [value]="m">{{ pad(m) }}</mat-option>
                    }
                  </mat-select>
                </mat-form-field>
              </div>
              <p class="help">{{ summary() }} ({{ zone() }}).</p>
            }

            @if (def().trigger.kind === 'Manual') {
              <p class="help">Akış yalnızca bu sayfadaki "Şimdi çalıştır" düğmesiyle başlar.</p>
            }

            @if (def().trigger.kind === 'Webhook') {
              <p class="help">
                Başka bir sistem (ör. web sitenizin formu, Zapier, Make) bu akışı bir HTTPS isteğiyle başlatır. Göndereceği alanları
                aşağıda tanımlayın; koşullarda ve metinlerde bu alanları kullanabilirsiniz. Tanımlanmayan alanlar yok sayılır.
              </p>
              @for (f of webhookFields(); track $index; let i = $index) {
                <div class="row">
                  <mat-form-field appearance="outline">
                    <mat-label>Alan adı (JSON)</mat-label>
                    <input matInput [value]="f.key" (input)="setWebhookField(i, { key: $any($event.target).value })" maxlength="40" placeholder="orderNo" />
                  </mat-form-field>
                  <mat-form-field appearance="outline">
                    <mat-label>Görünen ad</mat-label>
                    <input matInput [value]="f.label" (input)="setWebhookField(i, { label: $any($event.target).value })" maxlength="60" placeholder="Sipariş no" />
                  </mat-form-field>
                  <mat-form-field appearance="outline" class="narrow">
                    <mat-label>Tür</mat-label>
                    <mat-select [value]="f.type" (selectionChange)="setWebhookField(i, { type: $event.value })">
                      <mat-option value="Text">Metin</mat-option>
                      <mat-option value="Number">Sayı</mat-option>
                    </mat-select>
                  </mat-form-field>
                  <button mat-button type="button" (click)="removeWebhookField(i)">Kaldır</button>
                </div>
                @for (part of ['key', 'label', 'type']; track part) {
                  @if (err('trigger.webhookFields[' + i + '].' + part); as e) {
                    <div class="field-error">{{ e }}</div>
                  }
                }
              }
              @if (err('trigger.webhookFields'); as e) {
                <div class="field-error" style="margin-top: 0">{{ e }}</div>
              }
              <button mat-stroked-button type="button" (click)="addWebhookField()" [disabled]="webhookFields().length >= 20">Alan ekle</button>
            }
          </div>

          @if (detail() && (def().trigger.kind === 'Webhook' || usesOutgoingWebhook())) {
            <div class="panel">
              <h2 class="step-title">Webhook bağlantısı</h2>
              @if (webhook(); as w) {
                @if (def().trigger.kind === 'Webhook') {
                  <p class="help">Dış sistem bu adrese POST etmeli ve anahtarı başlıkta göndermelidir. Akış yayında ve açık olmalıdır.</p>
                  <dl>
                    <dt>Adres</dt>
                    <dd><code>{{ origin }}{{ w.path }}</code></dd>
                    <dt>Başlık</dt>
                    <dd><code>{{ w.tokenHeader }}</code></dd>
                    <dt>Tetikleme anahtarı</dt>
                    <dd>
                      <code>{{ showSecrets() ? (w.triggerToken ?? 'okunamadı — anahtarları yenileyin') : '••••••••••••' }}</code>
                    </dd>
                  </dl>
                  @if (showSecrets()) {
                    <pre class="example">{{ example(w) }}</pre>
                  }
                }
                @if (usesOutgoingWebhook()) {
                  <p class="help" style="margin-top: 12px">
                    Giden webhook istekleri <code>X-Yaka-Signature</code> başlığında <code>sha256=HMAC(anahtar, zaman damgası + "." + gövde)</code> imzası ve
                    <code>X-Yaka-Timestamp</code> taşır. Karşı sistem bu imza anahtarıyla doğrulamalıdır.
                  </p>
                  <dl>
                    <dt>İmza anahtarı</dt>
                    <dd><code>{{ showSecrets() ? (w.signingSecret ?? 'okunamadı — anahtarları yenileyin') : '••••••••••••' }}</code></dd>
                  </dl>
                }
                <div class="bar" style="margin-top: 12px">
                  <button mat-stroked-button type="button" (click)="showSecrets.set(!showSecrets())">{{ showSecrets() ? 'Anahtarları gizle' : 'Anahtarları göster' }}</button>
                  <button mat-button type="button" (click)="rotateWebhook()" [disabled]="busy()">Anahtarları yenile</button>
                </div>
              } @else {
                <button mat-stroked-button type="button" (click)="loadWebhook()">Bağlantı bilgilerini göster</button>
              }
            </div>
          }

          <!-- 2. Conditions -->
          <div class="panel">
            <h2 class="step-title"><span class="step-no">2</span> Hangi durumda? <span class="muted">(isteğe bağlı)</span></h2>
            <p class="help">Koşul eklemezseniz akış her tetiklendiğinde çalışır.</p>
            <app-condition-editor
              [group]="def().conditions"
              [fields]="fields()"
              [catalog]="cat"
              prefix="conditions"
              [errors]="fieldErrors()"
              (groupChange)="setConditions($event)"
            />
          </div>

          <!-- 3. Steps -->
          <div class="panel">
            <div class="bar">
              <h2 class="step-title" style="margin: 0"><span class="step-no">3</span> Ne yapılsın?</h2>
              <span class="spacer"></span>
              <mat-button-toggle-group [value]="view()" (change)="setView($event.value)" hideSingleSelectionIndicator aria-label="Görünüm">
                <mat-button-toggle value="canvas">Tuval</mat-button-toggle>
                <mat-button-toggle value="list">Liste</mat-button-toggle>
              </mat-button-toggle-group>
            </div>
            <p class="help" style="margin-top: 8px">
              Adımlar sırayla çalışır; biri hata verirse sonrakiler çalışmaz. "Akış kontrolü" adımlarıyla bekleyebilir, onay isteyebilir ya da
              bir soruya göre iki yoldan birini seçebilirsiniz. Metinlere olay bilgisini eklemek için alan düğmelerini kullanın.
              <span class="muted">({{ stepCount() }}/30 adım)</span>
            </p>
            @if (view() === 'canvas' && err('actions'); as e) {
              <div class="field-error" style="margin-top: 0">{{ e }}</div>
            }
            @if (view() === 'canvas') {
              <app-flow-canvas
                [actions]="def().actions"
                [trigger]="def().trigger"
                [ruleCount]="def().conditions?.rules?.length ?? 0"
                [catalog]="cat"
                [fields]="fields()"
                [members]="members()"
                [errors]="fieldErrors()"
                (actionsChange)="setActions($event)"
              />
            } @else {
              <app-step-list
                [actions]="def().actions"
                [catalog]="cat"
                [trigger]="def().trigger"
                [fields]="fields()"
                [members]="members()"
                [errors]="fieldErrors()"
                prefix="actions"
                (actionsChange)="setActions($event)"
              />
            }
          </div>
          <!-- Commands -->
          <div class="panel bar">
            <button mat-stroked-button type="button" (click)="save()" [disabled]="busy()">Taslağı kaydet</button>
            <button mat-stroked-button type="button" (click)="runTest()" [disabled]="busy()">Test et</button>
            <button mat-flat-button type="button" (click)="publish()" [disabled]="busy()">Yayınla</button>
            <span class="spacer"></span>
            @if (detail(); as d) {
              @if (d.publishedVersion > 0) {
                <button mat-button type="button" (click)="runNow()" [disabled]="busy()">Şimdi çalıştır</button>
                <button mat-button type="button" (click)="toggle()" [disabled]="busy()">{{ d.isEnabled ? 'Kapat' : 'Aç' }}</button>
              }
              <button mat-button type="button" (click)="remove()" [disabled]="busy()">Sil</button>
            }
          </div>

          @if (testResult(); as t) {
            <div class="panel">
              <h2>Test sonucu <span class="muted">(hiçbir şey gönderilmedi veya oluşturulmadı)</span></h2>
              <div class="sample">
                @for (f of fields(); track f.key) {
                  @if (f.type === 'Choice') {
                    <mat-form-field appearance="outline">
                      <mat-label>{{ f.label }}</mat-label>
                      <mat-select [value]="testData()[f.key] ?? null" (selectionChange)="setTestValue(f.key, $event.value ?? '')">
                        <mat-option [value]="null">— Boş —</mat-option>
                        @for (o of f.options ?? []; track o.value) {
                          <mat-option [value]="o.value">{{ o.label }}</mat-option>
                        }
                      </mat-select>
                    </mat-form-field>
                  } @else {
                    <mat-form-field appearance="outline">
                      <mat-label>{{ f.label }}</mat-label>
                      <input matInput [value]="testData()[f.key] ?? ''" (input)="setTestValue(f.key, $any($event.target).value)" />
                    </mat-form-field>
                  }
                }
              </div>
              <p class="help">Örnek değerleri değiştirip "Test et" ile yeniden deneyebilirsiniz.</p>
              @if (!t.valid) {
                <p class="field-error" style="margin: 0 0 8px">Taslakta hata var; yayınlamadan önce düzeltin.</p>
              }
              @if (t.conditions.length > 0) {
                <p>
                  Koşullar:
                  <span class="pill" [class.on]="t.conditionsMatched" [class.Failed]="!t.conditionsMatched">{{ t.conditionsMatched ? 'sağlandı — eylemler çalışırdı' : 'sağlanmadı — eylemler çalışmazdı' }}</span>
                </p>
                <ul class="results">
                  @for (c of t.conditions; track $index) {
                    <li>
                      <span class="pill" [class.on]="c.passed" [class.Failed]="!c.passed">{{ c.passed ? 'uyuyor' : 'uymuyor' }}</span>
                      {{ c.fieldLabel }} {{ operatorLabel(c.operator) }} {{ display(c.field, c.expected) }} <span class="muted">(örnek değer: {{ display(c.field, c.actual) || 'boş' }})</span>
                    </li>
                  }
                </ul>
              }
              <h3>Eylemler bu şekilde çalışırdı</h3>
              <ul class="results">
                @for (a of t.actions; track a.index) {
                  <li [style.margin-left.px]="a.depth * 24">
                    <strong>{{ a.path ?? a.index + 1 }}. {{ a.label }}</strong>
                    <dl>
                      @for (v of a.values; track $index) {
                        <dt>{{ v.label }}</dt>
                        <dd>{{ v.value || '—' }}</dd>
                      }
                    </dl>
                    @if (a.warning) {
                      <div class="help" style="margin: 6px 0 0">{{ a.warning }}</div>
                    }
                  </li>
                }
              </ul>
            </div>
          }

          @if (!isNew()) {
            <div class="panel">
              <div class="bar">
                <h2 style="margin: 0">Çalışma geçmişi</h2>
                <span class="spacer"></span>
                <button mat-button type="button" (click)="loadRuns()">Yenile</button>
              </div>
              @if (runs().length === 0) {
                <p class="muted">Henüz çalışmadı. Yayınlanan akış tetiklendiğinde burada görünür (Worker en geç yarım dakika içinde işler).</p>
              }
              <ul class="results" style="margin-top: 12px">
                @for (r of runs(); track r.id) {
                  <li>
                    <button type="button" class="run-head" (click)="toggleRun(r.id)" [attr.aria-expanded]="openRun() === r.id">
                      <span class="pill" [class]="r.status">{{ statusLabel(r.status) }}</span>
                      <strong>{{ r.trigger }}</strong>
                      <span class="muted">{{ dateTime(r.startedAtUtc) }} · sürüm {{ r.version }}</span>
                      @if (r.message) {
                        <span>{{ r.message }}</span>
                      }
                      @if (r.resumeAtUtc && r.status === 'Waiting') {
                        <span class="muted">Devam: {{ dateTime(r.resumeAtUtc) }}</span>
                      }
                    </button>
                    @if (r.status === 'AwaitingApproval') {
                      <a routerLink="/approvals" class="help">Karar "Onaylarım" sayfasından verilir →</a>
                    }
                    @if (openRun() === r.id) {
                      @if (r.steps.length > 0) {
                        <dl>
                          @for (s of r.steps; track s.index) {
                            <dt [style.padding-left.px]="s.depth * 16">{{ s.path ?? s.index + 1 }}. {{ s.label }}</dt>
                            <dd><span class="pill" [class]="s.status">{{ stepLabel(s.status) }}</span> {{ s.message }}</dd>
                          }
                        </dl>
                      }
                      @if (r.data.length > 0) {
                        <dl>
                          @for (v of r.data; track $index) {
                            <dt>{{ v.label }}</dt>
                            <dd>{{ v.value }}</dd>
                          }
                        </dl>
                      }
                    }
                  </li>
                }
              </ul>
            </div>
          }
        </div>
      }
    </section>
  `,
})
export class WorkflowEditorPage implements OnInit {
  private readonly api = inject(AutomationApi);
  private readonly tasks = inject(TasksApi);
  private readonly notifier = inject(Notifier);
  private readonly dialog = inject(MatDialog);
  private readonly router = inject(Router);

  /** Route parameter: a workflow id, or "new". */
  readonly id = input<string>();
  /** Query parameter: start a new workflow from a catalog template. */
  readonly template = input<string | undefined>(undefined);

  protected readonly triggerKinds: TriggerKind[] = ['Event', 'Schedule', 'Manual', 'Webhook'];
  protected readonly formEvent = FORM_EVENT;
  protected readonly zone = () => zoneLabel();
  protected readonly origin = typeof window === 'undefined' ? '' : window.location.origin;
  protected readonly kindLabels = triggerKindLabels;
  protected readonly frequencies: ScheduleFrequency[] = ['Daily', 'Weekly', 'Monthly'];
  protected readonly frequencyLabels = frequencyLabels;
  protected readonly days: DayOfWeek[] = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday'];
  protected readonly dayLabels = dayLabels;
  protected readonly hours = HOURS;
  protected readonly minutes = MINUTES;
  protected readonly daysOfMonth = DAYS_OF_MONTH;
  protected readonly dateTime = formatDateTime;

  protected readonly catalog = signal<AutomationCatalog | null>(null);
  protected readonly members = signal<Assignee[]>([]);
  protected readonly detail = signal<WorkflowDetail | null>(null);
  protected readonly name = signal('');
  protected readonly description = signal('');
  protected readonly def = signal<WorkflowDefinition>(emptyDefinition());
  protected readonly dirty = signal(false);
  /** Differences between the published version and the saved draft. */
  protected readonly changes = computed(() => {
    const d = this.detail();
    const cat = this.catalog();
    return d?.published && d.hasUnpublishedChanges
      ? diffDefinitions(d.published, d.draft, (t) => cat?.actions.find((a) => a.type === t)?.label ?? t)
      : [];
  });
  protected readonly fieldErrors = signal<Record<string, string[]>>({});
  protected readonly testResult = signal<TestResult | null>(null);
  protected readonly testData = signal<Record<string, string>>({});
  protected readonly runs = signal<WorkflowRun[]>([]);
  protected readonly openRun = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly webhook = signal<WebhookInfo | null>(null);
  /** Canvas (default) or list editor; remembered per browser. */
  protected readonly view = signal<'canvas' | 'list'>(readView());
  protected readonly showSecrets = signal(false);

  protected readonly isNew = computed(() => !this.detail());
  protected readonly fields = computed(() => {
    const cat = this.catalog();
    return cat ? visibleFields(this.def().trigger, cat) : [];
  });
  protected readonly selectedEvent = computed(() => this.catalog()?.events.find((e) => e.type === this.def().trigger.eventType) ?? null);
  protected readonly webhookFields = computed(() => this.def().trigger.webhookFields ?? []);
  protected readonly stepCount = computed(() => flattenActions(this.def().actions).length);
  protected readonly usesOutgoingWebhook = computed(() => flattenActions(this.def().actions).some((a) => a.type === 'webhook.send'));
  protected readonly summary = computed(() => describeTrigger(this.def().trigger, this.catalog()));
  protected readonly allErrors = computed(() => Object.values(this.fieldErrors()).flat());

  ngOnInit(): void {
    const id = this.id();
    const existing = id && id !== 'new' ? id : null;
    forkJoin({
      catalog: this.api.catalog(),
      members: this.tasks.assignees(),
      detail: existing ? this.api.get(existing) : of(null),
    }).subscribe({
      next: ({ catalog, members, detail }) => {
        this.catalog.set(catalog);
        this.members.set(members);
        if (detail) {
          this.apply(detail);
          this.loadRuns();
        } else {
          this.startNew(catalog);
        }
      },
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  // ---- Editing ------------------------------------------------------------------------------------

  protected setName(value: string): void {
    this.name.set(value);
    this.dirty.set(true);
  }

  protected setDescription(value: string): void {
    this.description.set(value);
    this.dirty.set(true);
  }

  protected setTriggerKind(kind: TriggerKind): void {
    this.edit((d, cat) => changeTriggerKind(d, kind, cat));
  }

  protected setEventType(eventType: string): void {
    this.edit((d, cat) => pruneForTrigger({ ...d, trigger: { kind: 'Event', eventType, schedule: null } }, cat));
  }

  protected setFormId(formId: string): void {
    // Answers of another form no longer exist: drop conditions and steps that relied on them.
    this.edit((d, cat) => pruneForTrigger({ ...d, trigger: { ...d.trigger, formId } }, cat));
  }

  protected setFrequency(frequency: ScheduleFrequency): void {
    this.setSchedule({
      frequency,
      dayOfWeek: frequency === 'Weekly' ? (this.def().trigger.schedule?.dayOfWeek ?? 'Monday') : null,
      dayOfMonth: frequency === 'Monthly' ? (this.def().trigger.schedule?.dayOfMonth ?? 1) : null,
    });
  }

  protected setSchedule(patch: Partial<ScheduleDefinition>): void {
    this.edit((d) => {
      const schedule = d.trigger.schedule;
      return schedule ? { ...d, trigger: { ...d.trigger, schedule: { ...schedule, ...patch } } } : d;
    });
  }

  protected setView(view: 'canvas' | 'list'): void {
    this.view.set(view);
    try {
      localStorage.setItem(VIEW_KEY, view);
    } catch {
      // storage unavailable (private mode): the choice lasts for this page only
    }
  }

  protected setConditions(conditions: ConditionGroup | null): void {
    this.edit((d) => ({ ...d, conditions }));
  }

  protected setActions(actions: ActionDefinition[]): void {
    this.edit((d) => ({ ...d, actions }));
  }

  protected addWebhookField(): void {
    this.setWebhookFields([...this.webhookFields(), { key: '', label: '', type: 'Text' }]);
  }

  protected setWebhookField(index: number, patch: Partial<WebhookFieldDefinition>): void {
    this.setWebhookFields(this.webhookFields().map((f, i) => (i === index ? { ...f, ...patch } : f)));
  }

  protected removeWebhookField(index: number): void {
    this.setWebhookFields(this.webhookFields().filter((_, i) => i !== index));
  }

  private setWebhookFields(webhookFields: WebhookFieldDefinition[]): void {
    // Conditions / placeholders on removed or renamed fields are dropped by pruneForTrigger.
    this.edit((d, cat) => pruneForTrigger({ ...d, trigger: { ...d.trigger, webhookFields } }, cat));
  }

  protected loadWebhook(): void {
    const d = this.detail();
    if (!d) {
      return;
    }
    this.api.webhook(d.id).subscribe({
      next: (info) => this.webhook.set(info),
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  protected rotateWebhook(): void {
    const d = this.detail();
    if (!d) {
      return;
    }
    confirm(this.dialog, {
      title: 'Anahtarları yenile',
      message: 'Eski tetikleme anahtarı ve imza anahtarı hemen geçersiz olur. Bu akışı kullanan dış sistemlerde yeni anahtarları girmeniz gerekir.',
      confirmText: 'Yenile',
    })
      .pipe(
        filter(Boolean),
        switchMap(() => this.api.rotateWebhook(d.id)),
      )
      .subscribe({
        next: (info) => {
          this.webhook.set(info);
          this.showSecrets.set(true);
          this.notifier.success('Yeni anahtarlar oluşturuldu.');
        },
        error: (e: unknown) => this.fail(e),
      });
  }

  protected example(info: WebhookInfo): string {
    return webhookExample(info, this.origin, this.webhookFields());
  }
  // ---- Lookups for the template -------------------------------------------------------------------

  protected field(key: string | undefined): TriggerField | undefined {
    return this.fields().find((f) => f.key === key);
  }

  /** Choice values are shown with their Turkish label (e.g. "Website" → "Web sitesi"). */
  protected display(fieldKey: string, value: string | null): string {
    if (value === null || value === '') {
      return '';
    }
    return this.field(fieldKey)?.options?.find((o) => o.value === value)?.label ?? value;
  }

  protected operatorLabel(operator: string): string {
    return this.catalog()?.operators.find((o) => o.operator === operator)?.label ?? operator;
  }

  protected err(path: string): string | null {
    const messages = errorsAt(this.fieldErrors(), path);
    return messages.length ? messages.join(' ') : null;
  }

  protected pad(value: number): string {
    return String(value).padStart(2, '0');
  }

  protected statusLabel(status: RunStatus): string {
    return runStatusLabels[status];
  }

  protected stepLabel(status: keyof typeof stepStatusLabels): string {
    return stepStatusLabels[status];
  }

  // ---- Commands -----------------------------------------------------------------------------------

  protected save(): void {
    this.persist().subscribe({
      next: () => {
        this.busy.set(false);
        this.notifier.success('Taslak kaydedildi. Yayınlayana kadar çalışmaz.');
      },
      error: (e: unknown) => this.fail(e),
    });
  }

  protected publish(): void {
    this.persist()
      .pipe(switchMap((d) => this.api.publish(d.id)))
      .subscribe({
        next: (d) => {
          this.apply(d);
          this.notifier.success(`Yayınlandı: sürüm ${d.publishedVersion}. Akış artık çalışıyor.`);
        },
        error: (e: unknown) => this.fail(e),
      });
  }

  protected runTest(): void {
    const data = Object.keys(this.testData()).length ? this.testData() : this.sampleData();
    this.persist()
      .pipe(switchMap((d) => this.api.test(d.id, data)))
      .subscribe({
        next: (result) => {
          this.busy.set(false);
          this.testResult.set(result);
          const next: Record<string, string> = {};
          for (const [key, value] of Object.entries(result.data)) {
            if (value !== null && key !== 'workflowName') {
              next[key] = value;
            }
          }
          this.testData.set(next);
        },
        error: (e: unknown) => this.fail(e),
      });
  }

  protected setTestValue(key: string, value: string): void {
    this.testData.update((d) => ({ ...d, [key]: value }));
  }

  protected runNow(): void {
    const d = this.detail();
    if (!d) {
      return;
    }
    this.busy.set(true);
    this.api.run(d.id).subscribe({
      next: () => {
        this.busy.set(false);
        this.notifier.success('Çalıştırma sıraya alındı; birkaç saniye içinde geçmişte görünür.');
        setTimeout(() => this.loadRuns(), 4000);
      },
      error: (e: unknown) => this.fail(e),
    });
  }

  protected toggle(): void {
    const d = this.detail();
    if (!d) {
      return;
    }
    this.busy.set(true);
    this.api.setEnabled(d.id, !d.isEnabled).subscribe({
      next: (updated) => {
        this.detail.set(updated);
        this.busy.set(false);
        this.notifier.success(updated.isEnabled ? 'Akış açıldı.' : 'Akış kapatıldı; tetiklenmez.');
      },
      error: (e: unknown) => this.fail(e),
    });
  }

  protected remove(): void {
    const d = this.detail();
    if (!d) {
      return;
    }
    confirm(this.dialog, { title: 'Akışı sil', message: `"${d.name}" akışı, sürümleri ve çalışma geçmişiyle birlikte silinecek.`, confirmText: 'Sil' })
      .pipe(
        filter(Boolean),
        switchMap(() => this.api.delete(d.id)),
      )
      .subscribe({
        next: () => {
          this.notifier.success('Akış silindi.');
          this.router.navigate(['/automation']);
        },
        error: (e: unknown) => this.fail(e),
      });
  }

  protected loadRuns(): void {
    const d = this.detail();
    if (!d) {
      return;
    }
    this.api.runs(d.id).subscribe({
      next: (page) => this.runs.set(page.items),
      error: (e: unknown) => this.notifier.error(toApiError(e)),
    });
  }

  protected toggleRun(id: string): void {
    this.openRun.update((current) => (current === id ? null : id));
  }

  // ---- Internals ----------------------------------------------------------------------------------

  private edit(change: (d: WorkflowDefinition, catalog: AutomationCatalog) => WorkflowDefinition): void {
    const cat = this.catalog();
    if (!cat) {
      return;
    }
    this.def.set(change(this.def(), cat));
    this.dirty.set(true);
  }

  /** Saves the draft when needed (always for a new workflow) and returns the current server state. */
  private persist(): Observable<WorkflowDetail> {
    this.busy.set(true);
    const current = this.detail();
    if (current && !this.dirty()) {
      return of(current);
    }

    const input = { name: this.name().trim(), description: this.description().trim() || null, definition: this.def() };
    const request = current ? this.api.update(current.id, input) : this.api.create(input);
    return request.pipe(
      switchMap((saved) => {
        const isCreate = !current;
        this.apply(saved);
        this.busy.set(true); // the caller's next step (publish / test) is still running
        if (isCreate) {
          this.router.navigate(['/automation', saved.id], { replaceUrl: true });
        }
        return of(saved);
      }),
    );
  }

  private apply(detail: WorkflowDetail): void {
    this.detail.set(detail);
    this.name.set(detail.name);
    this.description.set(detail.description ?? '');
    this.def.set(detail.draft);
    this.dirty.set(false);
    this.fieldErrors.set({});
    this.busy.set(false);
  }

  private startNew(catalog: AutomationCatalog): void {
    const template = catalog.templates.find((t) => t.key === this.template());
    if (template) {
      this.name.set(template.name);
      this.description.set(template.description);
      this.def.set(structuredClone(template.definition));
    } else {
      this.def.set(emptyDefinition());
    }
    this.dirty.set(true);
  }

  private sampleData(): Record<string, string> {
    const data: Record<string, string> = {};
    for (const f of this.fields()) {
      if (f.sample !== null && f.key !== 'workflowName') {
        data[f.key] = f.sample;
      }
    }
    return data;
  }

  private fail(error: unknown): void {
    const apiError = toApiError(error, { 400: 'Akışta düzeltilmesi gereken yerler var.' });
    this.fieldErrors.set(apiError.fieldErrors);
    this.notifier.error(apiError);
    this.busy.set(false);
  }
}

function readView(): 'canvas' | 'list' {
  try {
    return localStorage.getItem(VIEW_KEY) === 'list' ? 'list' : 'canvas';
  } catch {
    return 'canvas';
  }
}
