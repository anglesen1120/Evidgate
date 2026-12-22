import { ComponentHarness } from '@angular/cdk/testing';

export class RequirementSurfaceHarness extends ComponentHarness {
  static hostSelector =
    'app-requirements-list, app-requirements-tree, app-requirement-editor, app-requirement-history';
  async text(): Promise<string> {
    return (await this.host()).text();
  }
  async fill(id: string, value: string): Promise<void> {
    const field = await this.locatorFor('#' + id)();
    await field.setInputValue(value);
    await field.dispatchEvent('input');
    await field.dispatchEvent('blur');
  }
  async click(selector: string): Promise<void> {
    await (await this.locatorFor(selector)()).click();
  }
  async exists(selector: string): Promise<boolean> {
    return (await this.locatorForOptional(selector)()) !== null;
  }
  async attribute(selector: string, name: string): Promise<string | null> {
    return (await this.locatorFor(selector)()).getAttribute(name);
  }
  async key(selector: string, key: string): Promise<void> {
    await (await this.locatorFor(selector)()).dispatchEvent('keydown', { key });
  }
}

export class RequirementDialogHarness extends ComponentHarness {
  static hostSelector = 'hlm-dialog-content';
  async text(): Promise<string> {
    return (await this.host()).text();
  }
  async click(selector: string): Promise<void> {
    await (await this.locatorFor(selector)()).click();
  }
  async fill(selector: string, value: string): Promise<void> {
    const field = await this.locatorFor(selector)();
    await field.setInputValue(value);
    await field.dispatchEvent('input');
  }
}
