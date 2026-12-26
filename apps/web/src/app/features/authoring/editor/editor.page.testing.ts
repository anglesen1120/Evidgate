import { ComponentHarness } from '@angular/cdk/testing';
import { AuthoringReadsService } from '../../../core/data/authoring-reads.service';

/** The reads behind the authoring record, answering with nothing to add to the case itself. */
export function provideNoCaseContext() {
  return {
    provide: AuthoringReadsService,
    useValue: {
      listChecklistItems: () => Promise.resolve({ items: [], next_cursor: null }),
      listTree: () => Promise.resolve({ items: [], next_cursor: null }),
    },
  };
}

export class EditorHarness extends ComponentHarness {
  static hostSelector = 'app-authoring-editor';
  async fill(id: string, value: string) {
    const field = await this.locatorFor('#' + id)();
    await field.setInputValue(value);
    await field.dispatchEvent('input');
    await field.dispatchEvent('blur');
  }
  async value(id: string) {
    return (await this.locatorFor('#' + id)()).getProperty<string>('value');
  }
  async focused(id: string) {
    return (await this.locatorFor('#' + id)()).isFocused();
  }
  async hints() {
    const hints = await this.locatorForAll('[data-expected-empty]')();
    return Promise.all(hints.map((hint) => hint.text()));
  }
  async invalid(id: string) {
    return (await (await this.locatorFor('#' + id)()).getAttribute('aria-invalid')) === 'true';
  }
  async click(selector: string) {
    await (await this.locatorFor(selector)()).click();
  }
  async disabled(selector: string) {
    return (await this.locatorFor(selector)()).getProperty<boolean>('disabled');
  }
  async text() {
    return (await this.host()).text();
  }
  async record() {
    return (await this.locatorFor('app-editor-record-summary')()).text();
  }
  async priority(label: string) {
    await this.click('#case-priority');
    for (const option of await this.documentRootLocatorFactory().locatorForAll(
      '[role="option"]',
    )()) {
      if ((await option.text()).trim() === label) {
        await option.click();
        return;
      }
    }
    throw new Error('Priority option not found: ' + label);
  }
  async stepValues() {
    const fields = await this.locatorForAll('[data-step-field]')();
    return Promise.all(fields.map((field) => field.getProperty<string>('value')));
  }
  async tab(label: string) {
    for (const button of await this.locatorForAll('[hlmTabsList] button')()) {
      if ((await button.text()).trim() === label) {
        await button.click();
        return;
      }
    }
    throw new Error('Tab not found: ' + label);
  }
}

export class LeaveHarness extends ComponentHarness {
  static hostSelector = '[role="dialog"], [role="alertdialog"]';
  async cancel() {
    await (await this.locatorFor('[data-leave-cancel]')()).click();
  }
}

export class ConflictHarness extends ComponentHarness {
  static hostSelector = '[role="dialog"]';
  async keepEditing() {
    await (await this.locatorFor('button[hlmDialogClose]:not(.close)')()).click();
  }
  async fieldWith(value: string) {
    for (const section of await this.locatorForAll('.field')()) {
      const text = await section.text();
      if (text.includes(value)) return text;
    }
    throw new Error('Conflict field not found for: ' + value);
  }
}

export class RestorePageHarness extends ComponentHarness {
  static hostSelector = '[role="dialog"]';
  async confirm() {
    const reason = await this.locatorFor('#case-restore-reason')();
    await reason.setInputValue('Bring the title back');
    await reason.dispatchEvent('input');
    await (await this.locatorFor('[data-restore-confirm]')()).click();
  }
  async cancel() {
    await (await this.locatorFor('[data-restore-cancel]')()).click();
  }
}
