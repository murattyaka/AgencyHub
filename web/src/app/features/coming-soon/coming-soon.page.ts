import { Component, input } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { RouterLink } from '@angular/router';
import { PlannedModule } from '../../layout/navigation';
import { Icon, IconName } from '../../shared/icon';

/** Roadmap page for modules that are not built yet. Shows what will come, never placeholder data. */
@Component({
  selector: 'app-coming-soon-page',
  imports: [RouterLink, MatButtonModule, Icon],
  styles: `
    .hero {
      display: flex;
      gap: 20px;
      align-items: flex-start;
      flex-wrap: wrap;
    }
    .badge {
      display: grid;
      place-items: center;
      width: 56px;
      height: 56px;
      border-radius: 16px;
      background: color-mix(in srgb, var(--ah-primary) 18%, transparent);
      color: var(--ah-primary);
      --icon-size: 28px;
    }
    .hero-text {
      flex: 1 1 320px;
      display: flex;
      flex-direction: column;
      gap: 8px;
    }
    h1 {
      font: var(--mat-sys-headline-small);
    }
    .summary {
      font: var(--mat-sys-body-large);
      color: var(--ah-muted);
      margin: 0;
    }
    ul {
      list-style: none;
      margin: 0;
      padding: 0;
      display: grid;
      gap: 10px;
    }
    li {
      display: flex;
      gap: 10px;
      align-items: flex-start;
      --icon-size: 18px;
    }
    li app-icon {
      color: var(--ah-good);
      margin-top: 1px;
    }
    .note {
      border-left: 3px solid var(--ah-warn);
      padding: 10px 14px;
      background: color-mix(in srgb, var(--ah-warn) 10%, transparent);
      border-radius: 0 10px 10px 0;
      margin: 0;
    }
  `,
  template: `
    <section class="page">
      @if (module(); as m) {
        <div class="panel hero">
          <div class="badge"><app-icon [name]="icon()" /></div>
          <div class="hero-text">
            <span class="status-chip soon">Yakında · {{ m.release }}</span>
            <h1>{{ m.title }}</h1>
            <p class="summary">{{ m.summary }}</p>
          </div>
        </div>

        <div class="panel">
          <h2>Bu modülde neler olacak?</h2>
          <ul>
            @for (feature of m.features; track feature) {
              <li><app-icon name="check" /><span>{{ feature }}</span></li>
            }
          </ul>
        </div>

        @if (m.note) {
          <p class="note">{{ m.note }}</p>
        }

        <div>
          <a mat-stroked-button routerLink="/websites">Web sitelerinizi tanımlayın</a>
        </div>
      }
    </section>
  `,
})
export class ComingSoonPage {
  /** Bound from route data (withComponentInputBinding). */
  readonly module = input<PlannedModule>();
  readonly icon = input<IconName>('overview');
}
