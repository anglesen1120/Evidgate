import { Injectable, signal } from '@angular/core';

/** The page mounts one live region; report parts write their polite messages here. */
@Injectable()
export class ReportViewAnnouncer {
  readonly message = signal('');
}
