import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  untracked,
  viewChild,
} from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmIcon } from '@evidgate/ui/icon';

import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { StatusPillComponent } from '../../../shared/ui/chips';
import { PageHeaderImports } from '../../../shared/ui/page-header';
import { EmptyPatternComponent, InlineFeedbackComponent } from '../../../shared/ui/states';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { ShellIconComponent } from '../../../shell/layout/shell-icon.component';
import { ReleaseViewStore, type RegionStatus } from '../data/release-view.store';
import { ReleaseBindingMatrixComponent } from './release-binding-matrix.component';
import { ReleaseEvidenceContextComponent } from './release-evidence-context.component';
import { ReleaseSummaryComponent } from './release-summary.component';
import { RELEASE_COPY } from './release-view-copy';
import { hasContext, type DecisionAvailability } from './release-view-facts';
import { retryReady } from '../../../shared/time/retry-ready';

function requestStatus(status: RegionStatus): 'loading' | 'ready' | 'error' {
  if (status === 'ready') return 'ready';
  return status === 'idle' || status === 'loading' ? 'loading' : 'error';
}

@Component({
  selector: 'app-release-view-page',
  imports: [
    RouterLink,
    HlmButton,
    HlmIcon,
    PageHeaderImports,
    ShellIconComponent,
    AbsoluteTimeComponent,
    StatusPillComponent,
    CopyableIdentifierComponent,
    EmptyPatternComponent,
    InlineFeedbackComponent,
    RequestStateComponent,
    ReleaseSummaryComponent,
    ReleaseBindingMatrixComponent,
    ReleaseEvidenceContextComponent,
  ],
  providers: [ReleaseViewStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: 'grid min-w-0 grid-cols-[minmax(0,1fr)] gap-(--eg-space-6) wrap-anywhere',
    '[attr.data-release-status]': 'store.releaseStatus()',
    '[attr.data-decision-status]': 'store.decisionStatus()',
  },
  templateUrl: './release-view.page.html',
})
export class ReleaseViewPage {
  protected readonly store = inject(ReleaseViewStore);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly params = toSignal(this.route.paramMap, { requireSync: true });
  private readonly query = toSignal(this.route.queryParamMap, { requireSync: true });
  private readonly context = viewChild(ReleaseEvidenceContextComponent);

  protected readonly copy = RELEASE_COPY;
  protected readonly releaseId = computed(() => this.params().get('releaseId'));
  /** The component filter lives in the address, so returning from a run keeps the same rows. */
  protected readonly filter = computed(() => this.query().get('component') ?? '');
  protected readonly name = computed(() => {
    const view = this.store.view();
    return view ? escapeFormatChars(view.header.name) : undefined;
  });
  protected readonly createdBy = computed(() =>
    escapeFormatChars(this.store.view()?.header.createdBy ?? ''),
  );
  protected readonly releaseRequest = computed(() => requestStatus(this.store.releaseStatus()));
  /** A refused decision has its own panel, so the region itself has nothing to retry. */
  protected readonly decisionRequest = computed(() =>
    this.store.decisionStatus() === 'forbidden'
      ? 'ready'
      : requestStatus(this.store.decisionStatus()),
  );
  protected readonly availability = computed<DecisionAvailability>(() => {
    switch (this.store.decisionStatus()) {
      case 'ready':
        return 'ready';
      case 'forbidden':
        return 'hidden';
      case 'idle':
      case 'loading':
        return 'loading';
      default:
        return 'unavailable';
    }
  });
  /** One block holds the header button: a nested one is not projected into the actions slot. */
  protected readonly offersContext = computed(() => {
    const view = this.store.view();
    return view ? hasContext(view) : false;
  });
  protected readonly releaseRetryReady = retryReady(this.store.releaseError);
  protected readonly decisionRetryReady = retryReady(this.store.decisionError);

  constructor() {
    effect(() => {
      const id = this.releaseId();
      if (id !== null) untracked(() => void this.store.load(id));
    });
  }

  protected openContext(componentKey?: string): void {
    this.context()?.focus(componentKey);
  }

  protected setFilter(value: string): void {
    void this.router.navigate([], {
      relativeTo: this.route,
      queryParamsHandling: 'merge',
      queryParams: { component: value === '' ? null : value },
      replaceUrl: true,
    });
  }
}
