import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';

export type ScoreLevel = 'good' | 'warn' | 'bad' | 'idle';

/** Thresholds follow Lighthouse: ≥90 good, 50–89 needs improvement, <50 poor. */
export function scoreLevel(score: number | null): ScoreLevel {
  if (score === null || Number.isNaN(score)) return 'idle';
  if (score >= 90) return 'good';
  if (score >= 50) return 'warn';
  return 'bad';
}

export function clampScore(score: number | null): number | null {
  return score === null || Number.isNaN(score) ? null : Math.min(100, Math.max(0, Math.round(score)));
}

const RADIUS = 42;
const CIRCUMFERENCE = 2 * Math.PI * RADIUS;

/**
 * Circular 0–100 score. `null` means "not analysed yet": an empty grey ring with a dash —
 * the dashboard never shows invented numbers.
 */
@Component({
  selector: 'app-score-gauge',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: `
    :host {
      display: inline-flex;
      flex-direction: column;
      align-items: center;
      gap: 6px;
      --gauge-size: 112px;
    }
    .ring {
      position: relative;
      width: var(--gauge-size);
      height: var(--gauge-size);
    }
    svg {
      width: 100%;
      height: 100%;
      transform: rotate(-90deg);
    }
    circle {
      fill: none;
      stroke-width: 9;
    }
    .track {
      stroke: color-mix(in srgb, var(--ah-idle) 35%, transparent);
    }
    .value {
      stroke-linecap: round;
      transition: stroke-dashoffset 600ms ease;
    }
    .good { stroke: var(--ah-good); color: var(--ah-good); }
    .warn { stroke: var(--ah-warn); color: var(--ah-warn); }
    .bad { stroke: var(--ah-bad); color: var(--ah-bad); }
    .idle { stroke: var(--ah-idle); color: var(--ah-muted); }
    .center {
      position: absolute;
      inset: 0;
      display: flex;
      align-items: baseline;
      justify-content: center;
      padding-top: calc(var(--gauge-size) * 0.33);
      box-sizing: border-box;
      font: var(--mat-sys-headline-medium);
      font-weight: 600;
      color: var(--ah-on-surface);
    }
    .center small {
      font: var(--mat-sys-label-small);
      color: var(--ah-muted);
      margin-left: 2px;
    }
    .caption {
      font: var(--mat-sys-label-large);
    }
  `,
  template: `
    <div class="ring" role="img" [attr.aria-label]="ariaLabel()">
      <svg viewBox="0 0 100 100">
        <circle class="track" cx="50" cy="50" [attr.r]="radius" />
        @if (value() !== null) {
          <circle
            class="value"
            [class]="'value ' + level()"
            cx="50"
            cy="50"
            [attr.r]="radius"
            [attr.stroke-dasharray]="circumference"
            [attr.stroke-dashoffset]="offset()"
          />
        }
      </svg>
      <div class="center">
        {{ value() ?? '—' }}@if (value() !== null) {<small>/100</small>}
      </div>
    </div>
    @if (caption()) {
      <span class="caption" [class]="'caption ' + level()">{{ caption() }}</span>
    }
  `,
})
export class ScoreGauge {
  readonly score = input<number | null>(null);
  readonly label = input('Skor');

  protected readonly radius = RADIUS;
  protected readonly circumference = CIRCUMFERENCE;
  protected readonly value = computed(() => clampScore(this.score()));
  protected readonly level = computed(() => scoreLevel(this.value()));
  protected readonly offset = computed(() => CIRCUMFERENCE * (1 - (this.value() ?? 0) / 100));
  protected readonly caption = computed(() => {
    switch (this.level()) {
      case 'good':
        return 'İyi';
      case 'warn':
        return 'Geliştirilmeli';
      case 'bad':
        return 'Zayıf';
      default:
        return 'Analiz bekleniyor';
    }
  });
  protected readonly ariaLabel = computed(() =>
    this.value() === null ? `${this.label()}: henüz analiz yapılmadı` : `${this.label()}: ${this.value()} / 100, ${this.caption()}`,
  );
}
