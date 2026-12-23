import {
  ChangeDetectionStrategy,
  Component,
  inject,
  input,
  output,
  signal,
  type OnChanges,
  type SimpleChanges,
} from '@angular/core';
import { DesktopMutationDirective } from '../../shared/ui/narrow/desktop-mutation.directive';
import { LiveStatusComponent } from '../../shared/ui/states/live-status.component';
import { TrackerImportResultComponent } from './tracker-import-result.component';
import { TrackerImportComponent } from './tracker-import.component';
import { TrackerImportStore } from './tracker-import.store';
import { TrackerSyncStatusComponent } from './tracker-sync-status.component';
import { TrackerSyncStore, type TrackerWorkLink } from './tracker-sync.store';

/** Sync status and import of one connected tracker card. */
@Component({
  selector: 'app-tracker-work',
  imports: [
    DesktopMutationDirective,
    LiveStatusComponent,
    TrackerImportComponent,
    TrackerImportResultComponent,
    TrackerSyncStatusComponent,
  ],
  providers: [TrackerSyncStore, TrackerImportStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 grid-cols-[minmax(0,1fr)] gap-(--eg-space-4)' },
  template: `
    <app-tracker-sync-status
      class="border-t border-border pt-(--eg-space-4)"
      [canSync]="canWrite() && connectionState() === 'active'"
    />
    @if (canWrite()) {
      @if (connectionState() === 'active') {
        <app-tracker-import *appDesktopMutation class="border-t border-border pt-(--eg-space-4)" />
      } @else if (imports.result()) {
        <!-- The grant ran out during an import: what it wrote stays readable. -->
        <app-tracker-import-result
          class="border-t border-border pt-(--eg-space-4)"
          [actions]="false"
        />
      }
    }
    <app-live-status [text]="announcement()" />
  `,
})
export class TrackerWorkComponent implements OnChanges {
  private readonly sync = inject(TrackerSyncStore);
  protected readonly imports = inject(TrackerImportStore);

  readonly projectId = input.required<string>();
  readonly connectionId = input.required<string>();
  readonly provider = input.required<'jira_cloud' | 'linear'>();
  readonly connectionState = input.required<'active' | 'needs_reauth'>();
  readonly canWrite = input.required<boolean>();
  /** The server says this connection is gone or needs a new consent; emitted once. */
  readonly connectionStale = output<void>();

  protected readonly announcement = signal('');
  private reportedStale: string | null = null;

  ngOnChanges(changes: SimpleChanges<TrackerWorkComponent>): void {
    if (changes.projectId || changes.connectionId) {
      this.announcement.set('');
      const link = this.link();
      this.sync.bind(link);
      this.imports.bind(link);
    } else if (changes.connectionState) {
      // A reconnect or a lost grant changes what the server answers about sync.
      this.sync.reload();
    }
  }

  private link(): TrackerWorkLink {
    const connectionId = this.connectionId();
    return {
      projectId: this.projectId(),
      connectionId,
      provider: this.provider(),
      isActive: () => this.connectionState() === 'active',
      announce: (text) => this.announcement.set(text),
      stale: () => {
        if (this.reportedStale === connectionId) return;
        this.reportedStale = connectionId;
        this.connectionStale.emit();
      },
      imported: () => this.sync.reload(true),
    };
  }
}
