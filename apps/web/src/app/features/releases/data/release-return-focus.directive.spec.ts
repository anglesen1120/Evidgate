import { afterNextRender, Component, provideZonelessChangeDetection, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';

import {
  clearReleaseReturnFocus,
  ReleaseReturnFocusDirective,
} from './release-return-focus.directive';

@Component({
  selector: 'app-focus-host',
  imports: [ReleaseReturnFocusDirective],
  template: `
    <main tabindex="-1" i18n="@@s805.focus.main">main</main>
    @if (showFirst()) {
      <a id="first" i18n="@@s805.focus.first" [appReleaseReturnFocus]="firstKey()" href="#first"
        >first</a
      >
    }
    @if (showSecond()) {
      <a
        id="second"
        i18n="@@s805.focus.second"
        appReleaseReturnFocus="run:r1:web:run-1"
        i18n-appReleaseReturnFocus="@@s805.focus.key"
        href="#second"
        >second</a
      >
    }
  `,
})
class FocusHostComponent {
  readonly showFirst = signal(true);
  readonly showSecond = signal(true);
  readonly firstKey = signal('release:r1');
}

function settle(fixture: ComponentFixture<unknown>): Promise<void> {
  fixture.detectChanges();
  return new Promise((resolve) => setTimeout(resolve, 0));
}

describe('ReleaseReturnFocusDirective', () => {
  let fixture: ComponentFixture<FocusHostComponent>;
  let host: FocusHostComponent;
  let root: HTMLElement;

  beforeEach(async () => {
    clearReleaseReturnFocus();
    TestBed.configureTestingModule({
      providers: [provideZonelessChangeDetection()],
      imports: [FocusHostComponent],
    });
    fixture = TestBed.createComponent(FocusHostComponent);
    host = fixture.componentInstance;
    root = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
    await settle(fixture);
    document.body.focus();
  });

  afterEach(() => {
    fixture.destroy();
    clearReleaseReturnFocus();
  });

  const first = (): HTMLAnchorElement => {
    const link = root.querySelector<HTMLAnchorElement>('#first');
    if (link === null) throw new Error('first link is not rendered');
    return link;
  };

  function hideFirst(): Promise<void> {
    host.showFirst.set(false);
    return settle(fixture);
  }

  it('takes focus once on the host rendered again with the activated key', async () => {
    const link = first();
    link.focus();
    link.click();
    await hideFirst();
    expect(root.querySelector('#first')).toBeNull();
    expect(document.activeElement).not.toBe(link);

    host.showFirst.set(true);
    await settle(fixture);
    expect(document.activeElement).toBe(first());

    first().blur();
    await settle(fixture);
    expect(document.activeElement).not.toBe(first());
  });

  it('passes the key on when a host is replaced before the deferred focus runs', async () => {
    first().click();
    await hideFirst();
    host.showFirst.set(true);
    fixture.detectChanges();
    host.showFirst.set(false);
    fixture.detectChanges();

    host.showFirst.set(true);
    await settle(fixture);
    expect(document.activeElement).toBe(first());
  });

  it('keeps focus after the shell focuses main around the same navigation', async () => {
    const link = first();
    link.focus();
    link.click();
    await hideFirst();

    const main = root.querySelector<HTMLElement>('main');
    if (main === null) throw new Error('main is not rendered');
    afterNextRender(() => main.focus(), { injector: fixture.componentRef.injector });
    host.showFirst.set(true);
    await settle(fixture);
    expect(document.activeElement).toBe(first());
  });

  it('ignores a host whose key differs from the activated one', async () => {
    first().focus();
    first().click();
    await hideFirst();
    host.firstKey.set('release:r2');

    host.showFirst.set(true);
    await settle(fixture);
    expect(document.activeElement).not.toBe(first());
  });

  it('walks Back through two levels: the run link first, then the list link', async () => {
    const listLink = first();
    listLink.click();
    const runLink = root.querySelector<HTMLAnchorElement>('#second');
    if (runLink === null) throw new Error('second link is not rendered');
    runLink.click();
    await hideFirst();
    host.showSecond.set(false);
    await settle(fixture);

    host.showSecond.set(true);
    await settle(fixture);
    const restoredRun = root.querySelector<HTMLAnchorElement>('#second');
    if (restoredRun === null) throw new Error('second link is not rendered again');
    expect(document.activeElement).toBe(restoredRun);

    host.showFirst.set(true);
    await settle(fixture);
    expect(document.activeElement).toBe(first());
  });

  it('remembers a bound-run link key and restores it after leaving and coming back', async () => {
    const second = root.querySelector<HTMLAnchorElement>('#second');
    if (second === null) throw new Error('second link is not rendered');
    second.focus();
    second.click();
    host.showSecond.set(false);
    await settle(fixture);
    expect(document.activeElement).not.toBe(second);
    host.showSecond.set(true);
    await settle(fixture);
    const restored = root.querySelector<HTMLAnchorElement>('#second');
    if (restored === null) throw new Error('second link is not rendered');
    expect(document.activeElement).toBe(restored);
  });

  it.each(['ctrlKey', 'metaKey', 'shiftKey', 'altKey'] as const)(
    'remembers nothing for a click with %s, which opens the link elsewhere',
    async (modifier) => {
      first().dispatchEvent(new MouseEvent('click', { [modifier]: true, cancelable: true }));
      await hideFirst();
      host.showFirst.set(true);
      await settle(fixture);
      expect(document.activeElement).not.toBe(first());
    },
  );
});
