import { Component, DestroyRef, ElementRef, effect, inject, input, viewChild } from '@angular/core';
import { LineChart, ScatterChart } from 'echarts/charts';
import { GridComponent, LegendComponent, TooltipComponent } from 'echarts/components';
import * as echarts from 'echarts/core';
import { CanvasRenderer } from 'echarts/renderers';
import { CheckPoint } from '../core/api/api-models';
import { ThemeService } from '../core/theme/theme.service';

// Tree-shaken ECharts: only what this chart needs ends up in the (lazy) bundle.
echarts.use([LineChart, ScatterChart, GridComponent, TooltipComponent, LegendComponent, CanvasRenderer]);

/**
 * Theme tokens are `light-dark(...)` expressions, which canvas libraries cannot parse.
 * Let the browser resolve the custom property to a concrete rgb() colour first.
 */
export function resolveColor(host: HTMLElement, variable: string, fallback: string): string {
  const probe = document.createElement('span');
  probe.style.color = `var(${variable}, ${fallback})`;
  probe.style.display = 'none';
  host.appendChild(probe);
  const resolved = getComputedStyle(probe).color;
  probe.remove();
  return resolved || fallback;
}

/** Response time over time; checks that failed are drawn as red markers on the time axis. */
@Component({
  selector: 'app-response-time-chart',
  styles: `
    :host {
      display: block;
    }
    .chart {
      width: 100%;
      height: var(--chart-height, 240px);
    }
  `,
  template: `<div #host class="chart" role="img" [attr.aria-label]="label()"></div>`,
})
export class ResponseTimeChart {
  readonly points = input.required<CheckPoint[]>();
  readonly label = input('Yanıt süresi grafiği');

  private readonly host = viewChild.required<ElementRef<HTMLDivElement>>('host');
  private readonly theme = inject(ThemeService);
  private chart: echarts.ECharts | null = null;

  constructor() {
    const destroyRef = inject(DestroyRef);
    let resizeObserver: ResizeObserver | null = null;

    effect(() => {
      const points = this.points();
      this.theme.mode(); // re-render with the right colours when the theme changes
      const element = this.host().nativeElement;

      if (!this.chart) {
        this.chart = echarts.init(element, null, { renderer: 'canvas' });
        resizeObserver = new ResizeObserver(() => this.chart?.resize());
        resizeObserver.observe(element);
      }

      this.chart.setOption(this.buildOption(points, element), { notMerge: true });
    });

    destroyRef.onDestroy(() => {
      resizeObserver?.disconnect();
      this.chart?.dispose();
    });
  }

  private buildOption(points: CheckPoint[], element: HTMLElement): echarts.EChartsCoreOption {
    const primary = resolveColor(element, '--mat-sys-primary', '#7cacf8');
    const bad = resolveColor(element, '--ah-bad', '#ff5d5d');
    const muted = resolveColor(element, '--mat-sys-on-surface-variant', '#9aa6bd');
    const grid = resolveColor(element, '--mat-sys-outline-variant', '#1f3054');

    return {
      animation: false,
      grid: { left: 48, right: 16, top: 24, bottom: 32 },
      tooltip: {
        trigger: 'axis',
        valueFormatter: (value: unknown) => (typeof value === 'number' ? `${value} ms` : '—'),
      },
      legend: { show: true, top: 0, right: 0, textStyle: { color: muted }, data: ['Yanıt süresi', 'Başarısız kontrol'] },
      xAxis: {
        type: 'time',
        axisLabel: { color: muted, hideOverlap: true },
        axisLine: { lineStyle: { color: grid } },
      },
      yAxis: {
        type: 'value',
        name: 'ms',
        nameTextStyle: { color: muted },
        axisLabel: { color: muted },
        splitLine: { lineStyle: { color: grid } },
      },
      series: [
        {
          name: 'Yanıt süresi',
          type: 'line',
          showSymbol: false,
          connectNulls: false,
          smooth: true,
          lineStyle: { width: 2, color: primary },
          itemStyle: { color: primary },
          areaStyle: { color: primary, opacity: 0.12 },
          data: points.map((p) => [p.at, p.responseTimeMs]),
        },
        {
          name: 'Başarısız kontrol',
          type: 'scatter',
          symbolSize: 8,
          itemStyle: { color: bad },
          tooltip: { valueFormatter: () => 'başarısız' },
          data: points.filter((p) => p.upRatio < 1).map((p) => [p.at, 0]),
        },
      ],
    };
  }
}
