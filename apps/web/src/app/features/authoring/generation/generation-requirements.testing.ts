import { ComponentHarness, type TestElement, type TestKey } from '@angular/cdk/testing';
import type { RequirementDetailDto, RequirementListItemDto } from '@evidgate/sdk';

/** The generation screen with its dialog and step list, which live outside its own element. */
export class GenerationScreenHarness extends ComponentHarness {
  static readonly hostSelector = 'app-generation-page';
  private readonly root = this.documentRootLocatorFactory();

  private find(selector: string): Promise<TestElement | null> {
    return this.root.locatorForOptional(selector)();
  }

  private async element(selector: string): Promise<TestElement> {
    return await this.root.locatorFor(selector)();
  }

  async click(selector: string): Promise<void> {
    await (await this.element(selector)).click();
  }

  async exists(selector: string): Promise<boolean> {
    return (await this.find(selector)) !== null;
  }

  async text(selector: string): Promise<string> {
    const found = await this.find(selector);
    return found === null ? '' : (await found.text()).replace(/\s+/g, ' ').trim();
  }

  async pageText(): Promise<string> {
    return await (await this.host()).text();
  }

  async count(selector: string): Promise<number> {
    return (await this.root.locatorForAll(selector)()).length;
  }

  async attribute(selector: string, name: string): Promise<string | null> {
    return await (await this.element(selector)).getAttribute(name);
  }

  async disabled(selector: string): Promise<boolean> {
    return await (await this.element(selector)).getProperty<boolean>('disabled');
  }

  async focused(selector: string): Promise<boolean> {
    return await (await this.element(selector)).isFocused();
  }

  async type(selector: string, value: string): Promise<void> {
    const field = await this.element(selector);
    await field.clear();
    await field.sendKeys(value);
  }

  async press(selector: string, key: TestKey): Promise<void> {
    await (await this.element(selector)).sendKeys(key);
  }
}

export const requirementUuid = (n: number): string =>
  `018f0000-0000-7000-8000-${n.toString(16).padStart(12, '0')}`;

export const checkboxOf = (n: number): string =>
  `label[for="generation-requirement-${requirementUuid(n)}"] [role="checkbox"]`;

export function requirementRow(n: number, version = 1, title = `Requirement ${n}`) {
  return {
    requirement_id: requirementUuid(n),
    kind: 'user_story',
    title,
    external_ref: null,
    feature_node_id: 'node-1',
    parent_requirement_id: null,
    head_version_no: version,
    version,
    created_at: '2026-12-23T00:00:00Z',
    updated_at: '2026-12-23T00:00:00Z',
  } satisfies RequirementListItemDto;
}

export function requirementHead(n: number, version = 1, title?: string) {
  const view = {
    ...requirementRow(n, version, title),
    head_version_id: requirementUuid(1000 + version),
    body: 'A shopper can pay with a saved card.',
    deleted_at: null,
  } as RequirementDetailDto;
  return { view, etag: `"${version}"` };
}
