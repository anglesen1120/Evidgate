import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { BehaviorSubject } from 'rxjs';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { runCreatePageProviders } from '../actions/create/create-run-list.test-support';
import { RunDataService } from '../data/run-data.service';
import { FakeRunDataService, rows } from './run-list-store.fixtures';
import { RunListPage } from './run-list.page';

/** The page over its real store: one rule decides which ref names are refused. */
describe('RunListPage ref filter length', () => {
  provideLayoutTestStubs();
  let data: FakeRunDataService;

  beforeEach(() => {
    data = new FakeRunDataService();
    data.all = rows(1);
    const route = {
      pathFromRoot: [
        { paramMap: new BehaviorSubject(convertToParamMap({ projectId: 'project-1' })) },
      ],
      queryParamMap: new BehaviorSubject(convertToParamMap({})),
      snapshot: undefined as unknown,
    };
    TestBed.configureTestingModule({
      imports: [RunListPage],
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([]),
        ...runCreatePageProviders().providers,
        { provide: ActivatedRoute, useValue: route },
        { provide: RunDataService, useValue: data },
      ],
    });
    const router = TestBed.inject(Router);
    route.snapshot = router.routerState.snapshot.root;
    vi.spyOn(router, 'navigate').mockResolvedValue(true);
  });
  afterEach(() => TestBed.resetTestingModule());

  it('accepts 255 code points that include emoji and refuses 256 with a message', async () => {
    const fixture = TestBed.createComponent(RunListPage);
    await fixture.whenStable();
    const root = fixture.nativeElement as HTMLElement;
    const input = root.querySelector<HTMLInputElement>('#run-ref')!;
    async function submit(value: string) {
      input.value = value;
      input.dispatchEvent(new Event('input', { bubbles: true }));
      input.dispatchEvent(new Event('blur'));
      input
        .closest('form')!
        .dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
      await fixture.whenStable();
    }

    // 255 code points in 256 UTF-16 units.
    const longest = `${'x'.repeat(254)}🚀`;
    await submit(longest);
    expect(input.hasAttribute('maxlength')).toBe(false);
    expect(input.getAttribute('aria-invalid')).not.toBe('true');
    expect(root.querySelector('#run-ref-error')).toBeNull();
    expect(data.calls.at(-1)?.request.refName).toBe(longest);

    await submit(`${longest}x`);
    expect(input.getAttribute('aria-invalid')).toBe('true');
    expect(root.querySelector('#run-ref-error')?.textContent).toContain('255');
    expect(data.calls.at(-1)?.request.refName).toBeUndefined();
  });
});
