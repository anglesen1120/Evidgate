import { ComponentHarness } from '@angular/cdk/testing';

/** What both role profile screens are read and driven through. */
class RoleScreenHarness extends ComponentHarness {
  private readonly body = this.documentRootLocatorFactory();

  async text(): Promise<string> {
    return (await this.host()).text();
  }

  async count(selector: string): Promise<number> {
    return (await this.locatorForAll(selector)()).length;
  }

  async textOf(selector: string): Promise<string> {
    return (await this.locatorFor(selector)()).text();
  }

  async attribute(selector: string, name: string): Promise<string | null> {
    return (await this.locatorFor(selector)()).getAttribute(name);
  }

  async disabled(selector: string): Promise<boolean> {
    return (await this.locatorFor(selector)()).getProperty<boolean>('disabled');
  }

  async click(selector: string): Promise<void> {
    await (await this.locatorFor(selector)()).click();
  }

  /** For dialogs and select options, which are rendered outside the screen. */
  async clickOutside(selector: string, hasText?: string): Promise<void> {
    const matches = await this.body.locatorForAll(selector)();
    for (const match of matches) {
      if (hasText === undefined || (await match.text()).includes(hasText)) {
        await match.click();
        return;
      }
    }
    throw new Error(`nothing matches ${selector} ${hasText ?? ''}`);
  }

  async outsideText(selector: string): Promise<string> {
    const matches = await this.body.locatorForAll(selector)();
    return (await Promise.all(matches.map((match) => match.text()))).join(' ');
  }
}

export class RoleProfilesPageHarness extends RoleScreenHarness {
  static hostSelector = 'app-role-profiles-page';
}

export class RoleProfileEditorHarness extends RoleScreenHarness {
  static hostSelector = 'app-role-profile-editor-page';

  async fill(id: string, value: string): Promise<void> {
    const field = await this.locatorFor(`#${id}`)();
    await field.setInputValue(value);
    await field.dispatchEvent('input');
    await field.dispatchEvent('blur');
  }

  async value(id: string): Promise<string> {
    return (await this.locatorFor(`#${id}`)()).getProperty<string>('value');
  }

  async compose(id: string, active: boolean): Promise<void> {
    await (
      await this.locatorFor(`#${id}`)()
    ).dispatchEvent(active ? 'compositionstart' : 'compositionend');
  }

  async readOnly(id: string): Promise<boolean> {
    return (await this.locatorFor(`#${id}`)()).getProperty<boolean>('readOnly');
  }

  async submit(): Promise<void> {
    await this.click('[data-role-save]');
  }
}
