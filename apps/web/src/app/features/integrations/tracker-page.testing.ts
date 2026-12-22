import { ComponentHarness } from '@angular/cdk/testing';
import { Component, input, output } from '@angular/core';

import type { TrackerProviderId } from '../../core/data/tracker-data.service';

/** Stands in for the sync and import section, which has specs of its own. */
@Component({ selector: 'app-tracker-work', template: '' })
export class WorkStubComponent {
  readonly projectId = input.required<string>();
  readonly connectionId = input.required<string>();
  readonly provider = input.required<string>();
  readonly connectionState = input.required<string>();
  readonly canWrite = input.required<boolean>();
  readonly connectionStale = output<void>();
}

export class PageHarness extends ComponentHarness {
  static hostSelector = 'app-tracker-integrations-page';

  readonly forbidden = this.locatorForOptional('app-forbidden-pattern');
  readonly loading = this.locatorForOptional('app-loading-pattern');
  readonly retry = this.locatorForOptional('app-request-state button');
  readonly cards = this.locatorForAll('[data-tracker-card]');
  readonly notice = this.locatorForOptional('app-tracker-consent-notice app-inline-feedback');
  readonly readOnly = this.locatorForOptional('[data-tracker-read-only]');
  readonly desktopNotice = this.locatorForOptional('app-desktop-required-notice [role="note"]');
  readonly announcement = this.locatorFor('app-live-status');
  readonly writeControls = this.locatorForAll(
    'button[data-tracker-connect], button[data-tracker-disconnect]',
  );
  readonly dialog = this.documentRootLocatorFactory().locatorForOptional('[data-tracker-dialog]');
  readonly dialogCancel = this.documentRootLocatorFactory().locatorFor(
    'button[data-tracker-cancel]',
  );
  readonly dialogConfirm = this.documentRootLocatorFactory().locatorFor(
    'button[data-tracker-confirm]',
  );
  readonly dialogError = this.documentRootLocatorFactory().locatorForOptional(
    '[data-tracker-dialog-error]',
  );

  async within(provider: TrackerProviderId, selector: string) {
    return this.locatorForOptional(`[data-tracker-card="${provider}"] ${selector}`)();
  }

  async textOf(provider: TrackerProviderId, selector: string): Promise<string | null> {
    const element = await this.within(provider, selector);
    return element ? (await element.text()).trim() : null;
  }
}
