import { Injectable, signal } from '@angular/core';

/** The page mounts one live region; report parts write their polite messages here. */
@Injectable()
export class ReportAnnouncer {
  readonly message = signal('');
}
