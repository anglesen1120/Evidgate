import { Component, provideZonelessChangeDetection } from '@angular/core';
import { type ComponentFixture, TestBed } from '@angular/core/testing';
import { type MockInstance, afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ClearOfResultBarDirective } from './manual-run-bar-clearance.directive';

@Component({
  imports: [ClearOfResultBarDirective],
  template: `
    <div appClearOfResultBar>
      <button type="button" data-retry>{{ label }}</button>
      <div data-bar></div>
    </div>
  `,
})
class HostComponent {
  protected readonly label = 'Retry';
}

describe('ClearOfResultBarDirective', () => {
  let fixture: ComponentFixture<HostComponent>;
  let frames: FrameRequestCallback[];
  let scrollBy: MockInstance<Window['scrollBy']>;
  let retry: HTMLButtonElement;
  let bar: HTMLElement;

  beforeEach((): void => {
    frames = [];
    vi.stubGlobal('requestAnimationFrame', (callback: FrameRequestCallback) => {
      frames.push(callback);
      return frames.length;
    });
    TestBed.configureTestingModule({
      providers: [provideZonelessChangeDetection()],
      imports: [HostComponent],
    });
    fixture = TestBed.createComponent(HostComponent);
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    const retryEl = root.querySelector<HTMLButtonElement>('[data-retry]');
    const barEl = root.querySelector<HTMLElement>('[data-bar]');
    if (retryEl === null || barEl === null) throw new Error('host template is missing controls');
    retry = retryEl;
    bar = barEl;
    bar.style.position = 'sticky';
    vi.spyOn(bar, 'getBoundingClientRect').mockReturnValue(new DOMRect(0, 500, 100, 40));
    vi.spyOn(retry, 'getBoundingClientRect').mockReturnValue(new DOMRect(0, 520, 100, 40));
    retry.style.scrollMarginTop = '16px';
    scrollBy = vi.spyOn(window, 'scrollBy').mockImplementation(() => undefined);
  });

  afterEach((): void => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
    TestBed.resetTestingModule();
  });

  function flushFrames(): void {
    let frame = frames.shift();
    while (frame !== undefined) {
      frame(0);
      frame = frames.shift();
    }
  }

  it('reveals a Retry focused by script after a mouse press was released', (): void => {
    const nativeMatches = retry.matches.bind(retry);
    vi.spyOn(retry, 'matches').mockImplementation((selector: string) =>
      selector === ':focus-visible' ? false : nativeMatches(selector),
    );
    bar.dispatchEvent(new Event('pointerdown', { bubbles: true }));
    bar.dispatchEvent(new Event('pointerup', { bubbles: true }));

    retry.focus();
    flushFrames();

    expect(scrollBy).toHaveBeenCalledWith({ top: 68, behavior: 'instant' });
  });

  it('waits for the pointer release before moving a focused Retry', (): void => {
    retry.dispatchEvent(new Event('pointerdown', { bubbles: true }));
    retry.focus();
    flushFrames();
    expect(scrollBy).not.toHaveBeenCalled();

    retry.dispatchEvent(new Event('pointerup', { bubbles: true }));
    flushFrames();
    expect(scrollBy).toHaveBeenCalledWith({ top: 68, behavior: 'instant' });
  });

  it.each(['pointerup', 'pointercancel'])(
    'reveals a later focus after a %s outside the column',
    (end): void => {
      bar.dispatchEvent(new Event('pointerdown', { bubbles: true }));
      document.body.dispatchEvent(new Event(end, { bubbles: true }));

      retry.focus();
      flushFrames();

      expect(scrollBy).toHaveBeenCalledWith({ top: 68, behavior: 'instant' });
    },
  );

  it('does not move the page on a release whose press began outside the column', (): void => {
    retry.focus();
    flushFrames();
    scrollBy.mockClear();

    document.body.dispatchEvent(new Event('pointerup', { bubbles: true }));
    flushFrames();

    expect(scrollBy).not.toHaveBeenCalled();
  });
});
