import { Component, DestroyRef, ElementRef, effect, inject, input, viewChild } from '@angular/core';
import { LineChart } from 'echarts/charts';
import { GridComponent, LegendComponent, TooltipComponent } from 'echarts/components';
import * as echarts from 'echarts/core';
import { CanvasRenderer } from 'echarts/renderers';
import { ScorePoint } from '../core/api/api-models';
import { ThemeService } from '../core/theme/theme.service';
import { resolveColor } from './response-time-chart';

echarts.use([LineChart, GridComponent, TooltipComponent, LegendComponent, CanvasRenderer]);

/** Lighthouse performance score (0–100) over time, mobile and desktop. */
@Component({
  selector: 'app-score-history-chart',
  styles: `
    :host { display: block; }
    .chart { width: 100%; height: var(--chart-height, 220px); }
  `,
  template: `<div #host class="chart" role="img" [attr.aria-label]="label()"></div>`,
})
export class ScoreHistoryChart {
  readonly points = input.required<ScorePoint[]>();
  readonly label = input('Performans skoru geçmişi');

  private readonly host = viewChild.required<ElementRef<HTMLDivElement>>('host');
  private readonly theme = inject(ThemeService);
  private chart: echarts.ECharts | null = null;

  constructor() {
    const destroyRef = inject(DestroyRef);
    let resizeObserver: ResizeObserver | null = null;

    effect(() => {
      const points = this.points();
      this.theme.mode();
      const element = this.host().nativeElement;
      if (!this.chart) {
        this.chart = echarts.init(element, null, { renderer: 'canvas' });
        resizeObserver = new ResizeObserver(() => this.chart?.resize());
        resizeObserver.observe(element);
      }

      const primary = resolveColor(element, '--mat-sys-primary', '#7cacf8');
      const secondary = resolveColor(element, '--ah-good', '#3ecf8e');
      const muted = resolveColor(element, '--mat-sys-on-surface-variant', '#9aa6bd');
      const grid = resolveColor(element, '--mat-sys-outline-variant', '#1f3054');
      const series = (name: string, strategy: ScorePoint['strategy'], color: string) => ({
        name,
        type: 'line',
        showSymbol: true,
        symbolSize: 6,
        lineStyle: { width: 2, color },
        itemStyle: { color },
        data: points.filter((p) => p.strategy === strategy).map((p) => [p.at, p.score]),
      });

      this.chart.setOption(
        {
          animation: false,
          grid: { left: 40, right: 16, top: 28, bottom: 32 },
          tooltip: { trigger: 'axis' },
          legend: { top: 0, right: 0, textStyle: { color: muted } },
          xAxis: { type: 'time', axisLabel: { color: muted, hideOverlap: true }, axisLine: { lineStyle: { color: grid } } },
          yAxis: { type: 'value', min: 0, max: 100, axisLabel: { color: muted }, splitLine: { lineStyle: { color: grid } } },
          series: [series('Mobil', 'Mobile', primary), series('Masaüstü', 'Desktop', secondary)],
        },
        { notMerge: true },
      );
    });

    destroyRef.onDestroy(() => {
      resizeObserver?.disconnect();
      this.chart?.dispose();
    });
  }
}
