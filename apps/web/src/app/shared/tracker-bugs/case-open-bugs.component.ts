import { ChangeDetectionStrategy, Component, inject, input } from '@angular/core';
import type { BugTarget } from '../../core/data/tracker-bugs-data.service';
import { OpenBugsBlockComponent } from '../ui/open-bugs/open-bugs-block.component';
import { OpenBugsStore } from './open-bugs.store';

/** What a case view places: the open-bugs block with its own state, for the case it names. */
@Component({
  selector: 'app-case-open-bugs',
  imports: [OpenBugsBlockComponent],
  providers: [OpenBugsStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'contents' },
  template: `<app-open-bugs-block [bugs]="store" [headingLevel]="headingLevel()" />`,
})
export class CaseOpenBugsComponent {
  protected readonly store = inject(OpenBugsStore);
  readonly target = input<BugTarget | null>(null);
  readonly headingLevel = input<2 | 3>(3);

  constructor() {
    this.store.connect(this.target);
  }
}
