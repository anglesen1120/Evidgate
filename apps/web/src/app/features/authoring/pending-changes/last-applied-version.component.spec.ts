import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import history from '../../../../../../../fixtures/web-api/authoring-pending-versions/input.json';
import { AuthoringVersionsDataService } from '../../../core/data/authoring-versions-data.service';
import { LastAppliedVersionComponent } from './last-applied-version.component';

const [newest, sameBatch, older] = history.body.items;

describe('LastAppliedVersionComponent', () => {
  const recent = vi.fn();

  beforeEach(() => {
    recent.mockReset();
    TestBed.configureTestingModule({
      imports: [LastAppliedVersionComponent],
      providers: [
        provideZonelessChangeDetection(),
        { provide: AuthoringVersionsDataService, useValue: { recent } },
      ],
    });
  });

  async function mount(items: readonly unknown[], nextCursor: string | null) {
    recent.mockResolvedValue({ items, next_cursor: nextCursor });
    const fixture = TestBed.createComponent(LastAppliedVersionComponent);
    fixture.componentRef.setInput('projectId', 'project');
    await fixture.whenStable();
    const host = fixture.nativeElement as HTMLElement;
    return {
      previous: host.querySelector('[data-pending-previous-version]'),
      unlisted: host.querySelector('[data-pending-previous-unlisted]'),
    };
  }

  it('says the previous version is not listed when one batch fills the read page', async () => {
    const card = await mount([newest, sameBatch], 'more');
    expect(card.previous).toBeNull();
    expect(card.unlisted?.textContent?.trim()).toBe('The previous version is not listed here.');
  });

  it('claims no unlisted version when the whole history is one batch', async () => {
    const card = await mount([newest, sameBatch], null);
    expect(card.previous).toBeNull();
    expect(card.unlisted).toBeNull();
  });

  it('names the previous batch when the page reaches it', async () => {
    const card = await mount([newest, sameBatch, older], 'more');
    expect(card.previous).not.toBeNull();
    expect(card.unlisted).toBeNull();
  });
});
