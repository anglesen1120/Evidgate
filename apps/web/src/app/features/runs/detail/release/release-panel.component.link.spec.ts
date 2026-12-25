import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import { ENTRY_ACTIVE } from '../../../../shell/nav/entry-active';
import { ReleasePanelComponent } from './release-panel.component';
import { renderReleasePanel, setUpReleasePanel } from './release-panel.component.test-support';

describe('ReleasePanelComponent release link', () => {
  setUpReleasePanel();

  async function render(open: boolean) {
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      imports: [ReleasePanelComponent],
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([]),
        { provide: ENTRY_ACTIVE, useValue: (id: string) => open && id === 'releases' },
      ],
    });
    return (await renderReleasePanel()).root.querySelector<HTMLElement>('[data-release-name]');
  }

  it('links the release name to the release screen only when this build serves it', async () => {
    const open = await render(true);
    expect(open?.querySelector('a')?.getAttribute('href')).toContain('releases/rel-1');
    const closed = await render(false);
    expect(closed?.querySelector('a')).toBeNull();
    expect(closed?.textContent?.trim()).toBe('Web 2026.11');
  });
});
