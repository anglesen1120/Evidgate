import { computed, inject, type Signal } from '@angular/core';

import { SessionStore } from '../../../core/session/session.store';
import { ENTRY_ACTIVE } from '../../../shell/nav/entry-active';

/** A release is chosen by name only where releases are open and the caller reads runs. */
export function releasesOffered(): Signal<boolean> {
  const active = inject(ENTRY_ACTIVE);
  const session = inject(SessionStore);
  return computed(() => active('releases') && session.has('run:read'));
}
