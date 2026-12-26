import { existsSync, readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import postcss from 'postcss';
import { describe, expect, it } from 'vitest';

function source(name: string): string {
  const paths = [resolve('src/styles', name), resolve('apps/web/src/styles', name)];
  const path = paths.find((candidate) => existsSync(candidate));
  if (!path) throw new Error(`Cannot locate theme source: ${name}`);
  return readFileSync(path, 'utf8');
}

function declarations(css: string, selector: string): Map<string, string> {
  const values = new Map<string, string>();
  postcss.parse(css).walkRules((rule) => {
    if (rule.selectors.includes(selector)) {
      rule.walkDecls((declaration) => {
        values.set(declaration.prop, declaration.value);
      });
    }
  });
  return values;
}

function invalidAliases(aliases: Map<string, string>, tokens: Map<string, string>): string[] {
  return [...aliases]
    .filter(([, value]) => {
      const name = /^var\((--eg-[a-z0-9-]+)\)$/.exec(value)?.[1];
      return name === undefined || !tokens.has(name);
    })
    .map(([name]) => name);
}

const theme = source('spartan-theme.css');
const tokens = source('tokens.css');
const rootTokens = declarations(tokens, ':root');

describe('Spartan theme contract', () => {
  for (const selector of [':root', "html[data-theme='light']", "html[data-theme='dark']"]) {
    it(`${selector} maps every semantic role to an existing Evidgate token`, () => {
      const aliases = declarations(theme, selector);
      const resolvedTokens = new Map([...rootTokens, ...declarations(tokens, selector)]);
      expect(aliases.size).toBe(24);
      expect(invalidAliases(aliases, resolvedTokens)).toEqual([]);
      expect(aliases.get('--background')).toBe('var(--eg-bg)');
      expect(aliases.get('--primary')).toBe('var(--eg-accent)');
      expect(aliases.get('--input')).toBe('var(--eg-border-control)');
      expect(aliases.get('--ring')).toBe('var(--eg-focus)');
      expect(aliases.get('--radius')).toBe('var(--eg-radius-md)');
    });
  }

  it('uses the same aliases while the existing dark tokens supply different values', () => {
    const light = declarations(theme, "html[data-theme='light']");
    const dark = declarations(theme, "html[data-theme='dark']");
    expect(dark).toEqual(light);
    const explicitDark = declarations(tokens, "html[data-theme='dark']");
    const systemDark = declarations(tokens, ":root:not([data-theme='light'])");
    expect(explicitDark.get('--eg-bg')).not.toBe(rootTokens.get('--eg-bg'));
    expect(systemDark.get('--eg-bg')).toBe(explicitDark.get('--eg-bg'));
    expect(theme).toContain('@media (prefers-color-scheme: dark)');
    expect(theme).toContain("html:not([data-theme='light'])");
  });

  it('exposes every semantic color to Tailwind inline without duplicating its value', () => {
    const exposed = new Map<string, string>();
    postcss.parse(theme).walkAtRules('theme', (rule) => {
      expect(rule.params).toBe('inline');
      rule.walkDecls((declaration) => {
        exposed.set(declaration.prop, declaration.value);
      });
    });
    const aliases = declarations(theme, ':root');
    for (const name of aliases.keys()) {
      if (['--radius', '--font-sans', '--font-mono'].includes(name)) continue;
      expect(exposed.get(`--color-${name.slice(2)}`)).toBe(`var(${name})`);
    }
  });

  it.each([
    ':root',
    "html[data-theme='light']",
    "html[data-theme='dark']",
    ":root:not([data-theme='light'])",
  ])('%s keeps every Tailwind shadow composable with focus rings', (selector) => {
    const shadows = new Map<string, string>();
    postcss.parse(theme).walkAtRules('theme', (rule) => {
      rule.walkDecls(/^--shadow-/, (declaration) => {
        shadows.set(declaration.prop, declaration.value);
      });
    });
    const resolvedTokens = new Map([...rootTokens, ...declarations(tokens, selector)]);
    expect(shadows.size).toBeGreaterThanOrEqual(4);
    for (const [name, value] of shadows) {
      const token = /^var\((--[a-z0-9-]+)\)$/.exec(value)?.[1];
      const resolved = token ? resolvedTokens.get(token) : value;
      expect(resolved, name).toBeDefined();
      expect(resolved?.trim().toLowerCase(), name).not.toBe('none');
    }
    expect(shadows.get('--shadow-sm')).toBe('var(--eg-elevation-1)');
  });

  it('keeps token-based keyboard outlines above layered Helm utilities', () => {
    const base = postcss.parse(source('spartan-base.css'));
    for (const selector of ['[data-slot]:focus-visible', '.spartan-checkbox:focus-visible']) {
      const rules: postcss.Rule[] = [];
      base.walkRules((rule) => {
        if (rule.selectors.includes(selector)) rules.push(rule);
      });
      expect(rules, selector).toHaveLength(1);
      expect(rules[0]?.parent?.type, selector).toBe('root');
      const focus = declarations(base.toString(), selector);
      expect(focus.get('outline')).toBe('var(--eg-focus-width) solid var(--eg-focus)');
      expect(focus.get('outline-offset')).toBe('var(--eg-focus-offset)');
    }
    expect(Number.parseFloat(rootTokens.get('--eg-focus-width') ?? '0')).toBeGreaterThan(0);
    expect(Number.parseFloat(rootTokens.get('--eg-focus-offset') ?? '0')).toBeGreaterThan(0);
  });

  it('resets only adopted button faces and anchors at the base layer, preserving authored variants', () => {
    const base = postcss.parse(source('spartan-base.css'));
    for (const selector of ['a[hlmBtn]', 'button.spartan-button']) {
      const rules: postcss.Rule[] = [];
      base.walkRules((rule) => {
        if (rule.selectors.includes(selector)) rules.push(rule);
      });
      expect(rules, selector).toHaveLength(1);
      expect(rules[0]?.parent?.type).toBe('atrule');
      expect((rules[0]?.parent as postcss.AtRule).name).toBe('layer');
      expect((rules[0]?.parent as postcss.AtRule).params).toBe('base');
    }
    expect(declarations(base.toString(), 'a[hlmBtn]')).toEqual(
      new Map([
        ['color', 'inherit'],
        ['text-decoration', 'none'],
      ]),
    );
    expect(declarations(base.toString(), 'button.spartan-button')).toEqual(
      new Map([
        ['color', 'inherit'],
        ['background-color', 'transparent'],
      ]),
    );
    expect(declarations(base.toString(), 'a').size).toBe(0);
    expect(base.toString()).not.toContain('!important');
    const buttons = source('helm/button.css');
    expect(declarations(buttons, '.spartan-button-variant-link').get('color')).toBe(
      'var(--eg-accent)',
    );
    const expanded = declarations(buttons, ".spartan-button-variant-outline[aria-expanded='true']");
    expect(expanded.get('background')).toBe('var(--eg-surface-raised)');
  });

  it('gives semantic h1 and nested page titles one size, smaller on a phone', () => {
    const phone: postcss.AtRule[] = [];
    const desktop = postcss.parse(source('app-base.css'));
    desktop.walkAtRules('media', (rule) => {
      if (rule.params === '(max-width: 767px)') phone.push(rule);
    });
    expect(phone).toHaveLength(1);
    const narrow = phone.map((rule) => rule.toString()).join('');
    phone.forEach((rule) => rule.remove());
    for (const selector of ['h1', '.eg-type-page-title']) {
      const heading = declarations(desktop.toString(), selector);
      expect(heading.get('font-family')).toBe('var(--eg-font-display)');
      expect(heading.get('font-size')).toBe('var(--eg-title-page)');
      expect(heading.get('line-height')).toBe('var(--eg-title-page-leading)');
      const small = declarations(narrow, selector);
      expect(small.get('font-size')).toBe('var(--eg-title-page-phone)');
      expect(small.get('line-height')).toBe('var(--eg-title-page-phone-leading)');
    }
    expect(rootTokens.get('--eg-title-page')).toBe('var(--eg-text-xl)');
    expect(rootTokens.get('--eg-text-xl')).toBe('22px');
    expect(rootTokens.get('--eg-title-page-phone')).toBe('20px');
  });

  it.each([
    ['default', 'accent', 'on-accent'],
    ['outline', 'surface', 'text'],
    ['secondary', 'surface', 'text'],
    ['destructive', 'danger-fg', 'danger-bg'],
  ])('gives the %s surface its own foreground', (variant, background, foreground) => {
    const face = declarations(source('helm/button.css'), `.spartan-button-variant-${variant}`);
    expect(face.get('background')).toBe(`var(--eg-${background})`);
    expect(face.get('color')).toBe(`var(--eg-${foreground})`);
  });

  it('maps outline controls and card boundaries to their distinct semantic borders', () => {
    const outline = declarations(source('helm/button.css'), '.spartan-button-variant-outline');
    expect(outline.get('border-color')).toBe('var(--eg-border-control)');
    expect(declarations(theme, ':root').get('--input')).toBe('var(--eg-border-control)');
    expect(declarations(theme, "html[data-theme='dark']").get('--input')).toBe(
      'var(--eg-border-control)',
    );
    const card = source('helm/card.css');
    expect(declarations(card, '.spartan-card').get('border')).toBe(
      'var(--eg-border-width) solid var(--eg-border)',
    );
    expect(card).not.toMatch(/ring-(foreground|1)/);
  });

  it('distinguishes control, bounded surface and modal radii', () => {
    expect(rootTokens.get('--eg-radius-md')).toBe('6px');
    expect(rootTokens.get('--eg-radius-surface')).toBe('10px');
    expect(rootTokens.get('--eg-radius-lg')).toBe('12px');
    for (const [family, selector] of [
      ['button', '.spartan-button'],
      ['input', '.spartan-input'],
      ['select', '.spartan-select-trigger'],
      ['tabs', '.spartan-tabs-trigger'],
    ] as const) {
      expect(declarations(source(`helm/${family}.css`), selector).get('border-radius')).toBe(
        'var(--eg-radius-md)',
      );
    }
    expect(declarations(source('helm/card.css'), '.spartan-card').get('border-radius')).toBe(
      'var(--eg-radius-surface)',
    );
    const dialog = declarations(source('helm/dialog.css'), '.spartan-dialog-content');
    expect(dialog.get('border-radius')).toBe('var(--eg-radius-lg)');
  });

  it('rejects a raw value, a non-Evidgate reference and a missing token', () => {
    expect(invalidAliases(new Map([['--background', 'var(--eg-bg)']]), rootTokens)).toEqual([]);
    for (const value of ['red', 'var(--background)', 'var(--eg-not-defined)']) {
      expect(invalidAliases(new Map([['--background', value]]), rootTokens)).toEqual([
        '--background',
      ]);
    }
  });
});
