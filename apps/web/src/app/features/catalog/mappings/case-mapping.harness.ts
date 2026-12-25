import { ComponentHarness, type TestElement } from '@angular/cdk/testing';

export class CaseMappingPageHarness extends ComponentHarness {
  static hostSelector = 'app-case-mapping-page';

  private readonly overlay = this.documentRootLocatorFactory();
  readonly identities = this.locatorForAll('[data-testid="mapping-identity"]');
  readonly highlighted = this.locatorForOptional('[data-mapping-highlight]');
  readonly highlightMissing = this.locatorForOptional('[data-testid="mapping-highlight-missing"]');
  readonly notice = this.locatorForOptional('[data-testid="mapping-notice"]');
  readonly empty = this.locatorForOptional('app-empty-pattern');
  readonly error = this.locatorForOptional('app-error-pattern');
  readonly errorRetry = this.locatorFor('app-error-pattern button');
  readonly next = this.locatorFor('app-data-table-pager [data-page="next"]');
  readonly openers = this.locatorForAll('[data-testid="mapping-open"]');

  readonly narrowNotice = this.locatorForOptional('app-desktop-required-notice section');

  readonly dialog = this.overlay.locatorForOptional('[data-testid="mapping-dialog"]');
  readonly footerStatus = this.overlay.locatorForOptional(
    'footer [data-testid="mapping-submitting"]',
  );
  readonly caseCount = this.overlay.locatorFor('[data-testid="case-picker-count"]');
  readonly readOnlyNote = this.locatorForOptional('[data-testid="mapping-read-only"]');
  readonly rowIds = this.locatorForAll('[data-testid="mapping-row-id"]');
  readonly clearFilters = this.locatorForOptional('app-empty-pattern button');
  readonly catalogLink = this.overlay.locatorForOptional('[data-testid="mapping-catalog-link"]');
  readonly keep = this.overlay.locatorFor('[data-testid="mapping-keep"]');
  readonly alert = this.overlay.locatorForOptional('[role="alertdialog"]');
  readonly loadMore = this.overlay.locatorFor('[data-testid="case-picker-more"]');
  readonly pickerRetry = this.overlay.locatorForOptional(
    '[data-testid="case-picker-error"] button',
  );
  readonly caseFilter = this.overlay.locatorFor('[data-testid="case-picker-filter"]');
  readonly cases = this.overlay.locatorForAll('[data-testid="case-picker-option"] input');
  readonly bind = this.overlay.locatorForOptional('[data-testid="mapping-bind"]');
  readonly dismiss = this.overlay.locatorForOptional('[data-testid="mapping-dismiss"]');
  readonly confirmDismiss = this.overlay.locatorFor('[data-testid="mapping-dismiss-confirm"]');
  readonly reason = this.overlay.locatorForOptional('[data-testid="mapping-reason"]');
  readonly refusal = this.overlay.locatorForOptional('[data-testid="mapping-refusal"]');
  readonly refusalReason = this.overlay.locatorForOptional('#mapping-refusal-reason');
  readonly stale = this.overlay.locatorForOptional('[data-testid="mapping-stale"]');
  readonly selected = this.overlay.locatorForOptional('[data-testid="mapping-selected"]');
  /** Settles the page, then opens the dialog of the nth listed identity. */
  async open(index = 0): Promise<void> {
    const openers = await this.openers();
    await at(openers, index).click();
  }

  async chooseCase(index: number): Promise<void> {
    await at(await this.cases(), index).click();
  }
}

function at(elements: readonly TestElement[], index: number): TestElement {
  const element = elements[index];
  if (!element) throw new Error(`No element at position ${index}`);
  return element;
}
