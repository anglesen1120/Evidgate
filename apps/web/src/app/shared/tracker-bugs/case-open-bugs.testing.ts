import { ComponentHarness, TestKey, type TestElement } from '@angular/cdk/testing';

const collapsed = async (element: TestElement | null): Promise<string> =>
  element === null ? '' : (await element.text()).replace(/\s+/g, ' ').trim();

/** The open-bugs block of one case, with its picker and unlink confirmation. */
export class CaseOpenBugsHarness extends ComponentHarness {
  static readonly hostSelector = 'app-case-open-bugs';

  readonly block = this.locatorForOptional('[data-open-bugs]');
  readonly emptyNote = this.locatorForOptional('[data-bugs-empty]');
  readonly moreNote = this.locatorForOptional('[data-bugs-more]');
  readonly narrowNote = this.locatorForOptional('[data-bug-narrow]');
  readonly forbidden = this.locatorForOptional('app-forbidden-pattern');
  readonly linkButton = this.locatorForOptional('[data-open-bugs-link]');
  readonly unlinkButtons = this.locatorForAll('[data-unlink]');
  readonly picker = this.locatorForOptional('[data-bug-picker]');
  readonly candidates = this.locatorForAll('[data-candidate]');
  readonly loadMoreButton = this.locatorForOptional('[data-load-more]');
  readonly limitNote = this.locatorForOptional('[data-picker-limit]');
  private readonly search = this.locatorFor('[data-bug-picker] input');
  private readonly buttons = this.locatorForAll('button');
  /** The confirmation renders in the overlay, outside the block. */
  readonly dialog = this.documentRootLocatorFactory().locatorForOptional(
    '[data-bug-unlink-dialog]',
  );

  row(key: string): Promise<TestElement> {
    return this.locatorFor(`[data-bug="${key}"]`)();
  }

  rowTitle(key: string): Promise<TestElement | null> {
    return this.locatorForOptional(`[data-bug="${key}"] bdi`)();
  }

  rowLink(key: string): Promise<TestElement | null> {
    return this.locatorForOptional(`[data-bug="${key}"] a`)();
  }

  async noticeText(): Promise<string> {
    return collapsed(await this.locatorForOptional('[data-bug-notice]')());
  }

  async refusalText(): Promise<string> {
    return collapsed(await this.locatorForOptional('[data-bug-refusal]')());
  }

  async pickerEmptyText(): Promise<string> {
    return collapsed(await this.locatorForOptional('[data-picker-empty]')());
  }

  async dialogText(): Promise<string> {
    return collapsed(await this.dialog());
  }

  async candidateText(key: string): Promise<string> {
    return collapsed(await this.locatorForOptional(`[data-candidate="${key}"]`)());
  }

  chooseButton(key: string): Promise<TestElement | null> {
    return this.locatorForOptional(`[data-candidate="${key}"] [data-choose]`)();
  }

  async openPicker(): Promise<void> {
    await (await this.locatorFor('[data-open-bugs-link]')()).click();
  }

  async choose(key: string): Promise<void> {
    await (await this.locatorFor(`[data-candidate="${key}"] [data-choose]`)()).click();
  }

  async loadMore(): Promise<void> {
    await (await this.locatorFor('[data-load-more]')()).click();
  }

  async searchFor(term: string): Promise<void> {
    const input = await this.search();
    await input.clear();
    await input.sendKeys(term);
  }

  async escapeSearch(): Promise<void> {
    await (await this.search()).sendKeys(TestKey.ESCAPE);
  }

  async retry(): Promise<void> {
    for (const button of await this.buttons()) {
      if ((await button.text()).trim() === 'Retry') return button.click();
    }
    throw new Error('no retry button');
  }

  async unlink(linkId: string): Promise<void> {
    await (await this.locatorFor(`[data-unlink="${linkId}"]`)()).click();
  }

  async keepLink(): Promise<void> {
    await this.clickInDialog('[data-bug-keep]');
  }

  async confirmUnlink(): Promise<void> {
    await this.clickInDialog('[data-bug-confirm]');
  }

  private async clickInDialog(selector: string): Promise<void> {
    await (await this.documentRootLocatorFactory().locatorFor(selector)()).click();
  }
}
