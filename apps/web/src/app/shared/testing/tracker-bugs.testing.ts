import type { Provider } from '@angular/core';
import { TrackerBugsDataService } from '../../core/data/tracker-bugs-data.service';

/** A case with no linked bug, for specs whose subject is the view around the block. */
export function provideNoLinkedBugs(): Provider {
  return {
    provide: TrackerBugsDataService,
    useValue: { listLinks: () => Promise.resolve({ items: [], has_more: false }) },
  };
}
