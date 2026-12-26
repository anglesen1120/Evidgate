import { ComponentHarness, type TestElement } from '@angular/cdk/testing';

/** Reads the list the way a person does: each row's buttons, reason and messages. */
export class RunFilesHarness extends ComponentHarness {
  static readonly hostSelector = 'app-run-files';

  private readonly rows = this.locatorForAll('[data-file-access]');

  async rowCount(): Promise<number> {
    return (await this.rows()).length;
  }

  /** The labels of the row's buttons, in order. */
  async actions(row: number): Promise<string[]> {
    const buttons = await this.buttons(row);
    return Promise.all(buttons.map((button) => button.text()));
  }

  async disabledActions(row: number): Promise<boolean[]> {
    const buttons = await this.buttons(row);
    return Promise.all(buttons.map((button) => button.getProperty<boolean>('disabled')));
  }

  /** `aria-disabled` and `aria-busy` of each button, in order. */
  async buttonStates(row: number): Promise<{ off: boolean; busy: boolean }[]> {
    const buttons = await this.buttons(row);
    return Promise.all(
      buttons.map(async (button) => ({
        off: (await button.getAttribute('aria-disabled')) === 'true',
        busy: (await button.getAttribute('aria-busy')) === 'true',
      })),
    );
  }

  async emptyHeadingLevel(): Promise<string> {
    const heading = await this.locatorFor('.state-panel__title')();
    return (await heading.getProperty<string>('tagName')).toLowerCase();
  }

  async press(row: number, label: string): Promise<void> {
    for (const button of await this.buttons(row)) {
      if ((await button.text()) === label) return button.click();
    }
    throw new Error(`Row ${row} has no button "${label}"`);
  }

  async accessText(row: number): Promise<string> {
    return (await this.rows())[row]!.text();
  }

  async nextPage(): Promise<void> {
    await (await this.locatorFor('app-data-table-pager button[data-page="next"]')()).click();
  }

  async retryList(): Promise<void> {
    await (await this.locatorFor('app-error-pattern button')()).click();
  }

  async html(): Promise<string> {
    return (await this.host()).getProperty<string>('innerHTML');
  }

  async text(): Promise<string> {
    return (await this.host()).text();
  }

  private buttons(row: number): Promise<TestElement[]> {
    return this.locatorForAll(
      `[data-row-id]:nth-of-type(${row + 1}) [data-file-view], ` +
        `[data-row-id]:nth-of-type(${row + 1}) [data-file-download]`,
    )();
  }
}
