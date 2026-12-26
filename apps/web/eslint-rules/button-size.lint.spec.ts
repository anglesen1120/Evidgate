// `button-size/no-size-override`: an `hlmBtn` takes its height, padding and label size from the
// shared button, so a template that adds its own is refused. Every case runs through the real
// repository config, so a rule that is correct but unwired fails here.
import { beforeAll, describe, expect, it } from 'vitest';

import { lintDetailed } from './style-tokens.test-support';

const RULE = 'button-size/no-size-override';
const TEMPLATE_PATH = 'apps/web/src/app/example.component.html';
const CONSOLE_TEMPLATE_PATH = 'apps/web/projects/console/src/app/example.component.html';
const COMPONENT_PATH = 'apps/web/src/app/app.ts';

/** The values the rule reported, one entry per finding, from the quoted part of the message. */
async function refused(code: string, filePath = TEMPLATE_PATH): Promise<string[]> {
  const findings = await lintDetailed(code, filePath);
  return findings
    .filter((finding) => finding.ruleId === RULE)
    .map((finding) => finding.message.split("'")[1] ?? '');
}

const button = (attributes: string): string =>
  `<button hlmBtn type="button" ${attributes}></button>\n`;

// Builds the flat config and loads the template parser once, outside any single case's timeout.
beforeAll(async () => {
  await lintDetailed(button('class="h-11"'), TEMPLATE_PATH);
}, 60_000);

describe(RULE, () => {
  it.each([
    'h-11',
    'min-h-11',
    'max-h-9',
    'size-9',
    'block-9',
    'p-2',
    'px-3',
    'py-1.5',
    'ps-4',
    'pe-4',
    'pt-0',
    'pb-px',
    'leading-4',
    'text-xs',
    'text-sm',
    'text-2xl/7',
    'text-[13px]',
    'text-(length:--eg-text-sm)',
  ])('refuses the static utility %s', async (utility) => {
    expect(await refused(button(`class="${utility}"`))).toEqual([utility]);
  });

  it.each([
    'max-md:h-11',
    'pointer-coarse:min-h-11',
    'nav:px-2',
    'aria-[expanded=true]:py-1',
    '[&_svg]:size-4',
    '!h-9',
    'h-9!',
    'h-(--eg-control-md)',
    'min-h-[44px]',
    '[height:2rem]',
    'max-md:[padding-inline:4px]',
    '[font-size:13px]',
  ])('refuses %s with its variant, important mark or arbitrary value', async (utility) => {
    expect(await refused(button(`class="${utility}"`))).toEqual([utility]);
  });

  it('names every offending utility of one class attribute', async () => {
    expect(await refused(button('class="w-full h-11 px-3 font-medium"'))).toEqual(['h-11 px-3']);
  });

  it.each([
    [`[class]="'w-full h-11'"`, 'h-11'],
    [`[class]="wide ? 'px-6' : 'w-auto'"`, 'px-6'],
    [`[class]="'gap-2 ' + (wide ? 'py-2' : '')"`, 'py-2'],
    [`[ngClass]="{ 'px-3': wide }"`, 'px-3'],
    [`[ngClass]="['w-full', 'h-9']"`, 'h-9'],
    [`class="w-{{ level }} min-h-11"`, 'min-h-11'],
    [`class="h-{{ level }}"`, 'h-'],
    [`[attr.class]="'text-xs'"`, 'text-xs'],
    [`[class.h-11]="wide"`, 'h-11'],
    [`[class.max-md:px-2]="wide"`, 'max-md:px-2'],
    [`[style.height.px]="height"`, 'height'],
    [`[style.padding-inline]="gap"`, 'padding-inline'],
    [`[style.fontSize]="size"`, 'fontSize'],
    [`[style]="{ minHeight: height }"`, 'min-height'],
    [`style="color: inherit; height: 2rem"`, 'height'],
  ])('refuses the binding %s', async (binding, found) => {
    expect(await refused(button(binding))).toContain(found);
  });

  it('refuses the utility when hlmBtn is bound', async () => {
    expect(await refused('<a [hlmBtn]="kind" class="h-11" href="/x">x</a>\n')).toEqual(['h-11']);
  });

  it('refuses the utility inside a structural directive', async () => {
    expect(await refused('<button *appCan="\'run\'" hlmBtn class="h-11"></button>\n')).toEqual([
      'h-11',
    ]);
  });

  it('lints the console templates too', async () => {
    expect(await refused(button('class="h-11"'), CONSOLE_TEMPLATE_PATH)).toEqual(['h-11']);
  });

  it('lints an inline component template', async () => {
    const component = [
      "import { Component } from '@angular/core';",
      '@Component({',
      "  selector: 'app-example',",
      '  template: `<button hlmBtn type="button" class="max-md:h-11"></button>`,',
      '})',
      'export class ExampleComponent {}',
      '',
    ].join('\n');
    expect(await refused(component, COMPONENT_PATH)).toEqual(['max-md:h-11']);
  });

  it.each([
    'text-muted-foreground',
    'text-(--eg-accent)',
    'text-[var(--eg-accent)]',
    'text-[color:var(--eg-accent)]',
    'text-start',
    'text-center',
    'text-nowrap',
    'w-full',
    'min-w-0',
    'gap-2',
    'pointer-events-none',
    'whitespace-nowrap',
    'font-medium',
  ])('allows %s', async (utility) => {
    expect(await refused(button(`class="${utility}"`))).toEqual([]);
  });

  it('allows bindings that size nothing', async () => {
    const bindings =
      `[class.text-muted-foreground]="quiet" [class]="size === 'lg' ? 'w-full' : ''" ` +
      `[style.width.px]="width"`;
    expect(await refused(button(bindings))).toEqual([]);
  });

  it('allows any size utility on an element without hlmBtn', async () => {
    expect(
      await refused('<div class="h-11 px-3 text-sm" [style.height.px]="height"></div>\n'),
    ).toEqual([]);
  });

  it.each(['size="content"', 'variant="link"'])(
    'allows a size utility on an hlmBtn with %s',
    async (marker) => {
      expect(await refused(button(`${marker} class="min-h-11 px-2 text-sm"`))).toEqual([]);
    },
  );

  it.each(['[size]="size"', '[variant]="variant"', 'size="icon"', 'variant="ghost"'])(
    'refuses a size utility on an hlmBtn with %s',
    async (marker) => {
      expect(await refused(button(`${marker} class="h-11"`))).toEqual(['h-11']);
    },
  );
});
