import { TestBed } from '@angular/core/testing';
import { ScoreGauge, clampScore, scoreLevel } from './score-gauge';

describe('score gauge', () => {
  it.each([
    [null, 'idle'],
    [Number.NaN, 'idle'],
    [0, 'bad'],
    [49, 'bad'],
    [50, 'warn'],
    [89, 'warn'],
    [90, 'good'],
    [100, 'good'],
  ] as const)('scoreLevel(%s) = %s', (score, level) => {
    expect(scoreLevel(score)).toBe(level);
  });

  it('clamps and rounds scores into 0–100', () => {
    expect(clampScore(-5)).toBe(0);
    expect(clampScore(150)).toBe(100);
    expect(clampScore(88.6)).toBe(89);
    expect(clampScore(null)).toBeNull();
  });

  it('shows a dash and "Analiz bekleniyor" instead of a number when there is no score', () => {
    const fixture = TestBed.createComponent(ScoreGauge);
    fixture.componentRef.setInput('label', 'Genel sağlık');
    fixture.detectChanges();

    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(text).toContain('—');
    expect(text).toContain('Analiz bekleniyor');
    expect((fixture.nativeElement as HTMLElement).querySelector('[role="img"]')?.getAttribute('aria-label')).toBe(
      'Genel sağlık: henüz analiz yapılmadı',
    );
  });

  it('renders the value with its level', () => {
    const fixture = TestBed.createComponent(ScoreGauge);
    fixture.componentRef.setInput('score', 92);
    fixture.detectChanges();

    const element = fixture.nativeElement as HTMLElement;
    expect(element.textContent).toContain('92');
    expect(element.textContent).toContain('İyi');
    expect(element.querySelector('circle.value.good')).not.toBeNull();
  });
});
