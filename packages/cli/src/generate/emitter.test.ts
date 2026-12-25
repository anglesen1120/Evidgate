import ts from 'typescript';
import { describe, expect, it } from 'vitest';

import { CliError } from '../errors.js';

import { emitScriptBody, type EmitInput } from './emitter.js';
import type { BoundStep } from './types.js';

const baseUrl = 'https://staging.example.test';

const boundStep: BoundStep = {
  no: 1,
  title: 'Open settings',
  state: 'bound',
  operations: [
    { op: 'goto', path: '' },
    { op: 'click', target: { strategy: 'role', value: 'button', name: 'Settings' } },
    { op: 'fill', target: { strategy: 'label', value: 'Display name' }, value: 'Ada' },
  ],
};

function parse(text: string): { sourceFile: ts.SourceFile; tokens: ts.SyntaxKind[] } {
  const sourceFile = ts.createSourceFile('script.ts', text, ts.ScriptTarget.Latest, true);
  const scanner = ts.createScanner(
    ts.ScriptTarget.Latest,
    false,
    ts.LanguageVariant.Standard,
    text,
  );
  const tokens: ts.SyntaxKind[] = [];
  let kind = scanner.scan();
  while (kind !== ts.SyntaxKind.EndOfFileToken) {
    tokens.push(kind);
    kind = scanner.scan();
  }
  return { sourceFile, tokens };
}

function stringLiterals(sourceFile: ts.SourceFile): string[] {
  const values: string[] = [];
  const visit = (node: ts.Node): void => {
    if (
      ts.isStringLiteral(node) &&
      !ts.isImportDeclaration(node.parent) &&
      !ts.isLiteralTypeNode(node.parent)
    ) {
      values.push(node.text);
    }
    ts.forEachChild(node, visit);
  };
  visit(sourceFile);
  return values;
}

const hostile = [
  'x\'"); process.exit(`1`); //',
  '*/ \n import fs from "node:fs"; /*',
  'a"b\'c`d${e}*/</script>\u2028\u2029\u202e\u200f',
];

describe('emitScriptBody', () => {
  it('keeps hostile title, step text and accessible name inside single string literals', () => {
    const input: EmitInput = {
      title: hostile[0] ?? '',
      annotationId: '0198a000-0000-7000-8000-000000000002',
      baseUrl,
      steps: [
        {
          no: 1,
          title: hostile[1] ?? '',
          state: 'bound',
          operations: [
            { op: 'click', target: { strategy: 'role', value: 'button', name: hostile[2] ?? '' } },
            { op: 'fill', target: { strategy: 'css', value: '#name' }, value: hostile[0] ?? '' },
            { op: 'expectUrl', path: '/done' },
          ],
        },
        {
          no: 2,
          title: 'Unbound step',
          state: 'unbound',
          reason: 'no_candidate',
          operations: [],
        },
      ],
    };
    const body = emitScriptBody(input);
    const { sourceFile, tokens } = parse(body);

    const imports = sourceFile.statements.filter(ts.isImportDeclaration);
    expect(imports).toHaveLength(1);
    expect(imports.map((node) => node.moduleSpecifier.getText(sourceFile))).toEqual([
      "'@playwright/test'",
    ]);
    expect(tokens.some((kind) => kind === ts.SyntaxKind.SingleLineCommentTrivia)).toBe(false);
    expect(tokens.some((kind) => kind === ts.SyntaxKind.MultiLineCommentTrivia)).toBe(false);
    expect(tokens.some((kind) => kind === ts.SyntaxKind.NoSubstitutionTemplateLiteral)).toBe(false);

    const literals = stringLiterals(sourceFile);
    expect([...literals].sort()).toEqual(
      [
        baseUrl,
        baseUrl,
        `${baseUrl}/done`,
        '#name',
        'button',
        '0198a000-0000-7000-8000-000000000002',
        'evidgate: step 2 is unbound (no_candidate)',
        'evidgate.id',
        'Unbound step',
        hostile[0],
        hostile[0],
        hostile[1],
        hostile[2],
      ].sort(),
    );
    expect(body).not.toContain('\u2028');
    expect(body).not.toContain('\u2029');
    expect(body.split('\n').every((line) => !/\p{Cf}/u.test(line))).toBe(true);
    expect(body).toContain('\\u2028');
    expect(body).toContain('\\u202e');
  });

  it('opens the base URL before a first step that is not itself a goto of the base URL', () => {
    const body = emitScriptBody({
      title: 'Case',
      baseUrl,
      steps: [
        {
          no: 1,
          title: 'Click Settings',
          state: 'bound',
          operations: [
            { op: 'click', target: { strategy: 'role', value: 'button', name: 'Settings' } },
          ],
        },
      ],
    });
    expect(body).toContain(
      `test("Case", async ({ page }) => {\n  await page.goto("${baseUrl}");\n`,
    );
    expect(body.match(/page\.goto\(/g)).toHaveLength(1);
    const opens = emitScriptBody({ title: 'Case', baseUrl, steps: [boundStep] });
    expect(opens.match(/page\.goto\(/g)).toHaveLength(1);
  });

  it('emits byte-identical output for the same input', () => {
    const input: EmitInput = { title: 'Case', baseUrl, steps: [boundStep] };
    expect(emitScriptBody(input)).toBe(emitScriptBody(structuredClone(input)));
  });

  it('writes base URL literal for an empty goto path and resolves non-empty paths', () => {
    const body = emitScriptBody({ title: 'Case', baseUrl, steps: [boundStep] });
    expect(body).toContain(`await page.goto("${baseUrl}");`);
    expect(body).toContain('page.getByRole("button", { name: "Settings", exact: true }).click()');
    expect(body).toContain('page.getByLabel("Display name", { exact: true }).fill("Ada")');
    const { tokens } = parse(body);
    const identifiers = tokens.filter((kind) => kind === ts.SyntaxKind.Identifier);
    expect(identifiers.length).toBeGreaterThan(0);
  });

  it('adds the evidgate.id annotation only for a linked case', () => {
    const linked = emitScriptBody({
      title: 'Case',
      annotationId: '0198a000-0000-7000-8000-000000000002',
      baseUrl,
      steps: [boundStep],
    });
    expect(linked).toContain(
      'test("Case", { annotation: { type: "evidgate.id", description: "0198a000-0000-7000-8000-000000000002" } }, async ({ page }) => {',
    );
    const plain = emitScriptBody({ title: 'Case', baseUrl, steps: [boundStep] });
    expect(plain).not.toContain('evidgate.id');
    expect(plain).toContain('test("Case", async ({ page }) => {');
  });

  it('throws in an unbound step before later steps and leaves not_applicable without a throw', () => {
    const body = emitScriptBody({
      title: 'Case',
      baseUrl,
      steps: [
        { ...boundStep, no: 1 },
        { no: 2, title: 'Maybe', state: 'unbound', reason: 'ambiguous_match', operations: [] },
        {
          no: 3,
          title: 'Navigate only',
          state: 'not_applicable',
          reason: 'navigation_only',
          operations: [],
        },
      ],
    });
    const lines = body.trimEnd().split('\n');
    const throwAt = lines.findIndex((line) =>
      line.includes('throw new Error("evidgate: step 2 is unbound (ambiguous_match)")'),
    );
    const navAt = lines.findIndex((line) => line.includes('test.step("Navigate only"'));
    expect(throwAt).toBeGreaterThan(0);
    expect(navAt).toBeGreaterThan(throwAt);
    expect(lines.filter((line) => line.includes('throw new Error'))).toHaveLength(1);
    expect(body).not.toMatch(/\.skip\(|\.fixme\(|test\.fail|catch\s*\(|force\s*:|\.nth\(|xpath/i);
  });

  it('refuses locator-policy and off-origin paths at emit time', () => {
    const cases: Array<[BoundStep[], string]> = [
      [
        [
          {
            no: 1,
            title: 'css',
            state: 'bound',
            operations: [{ op: 'click', target: { strategy: 'css', value: '//div[@id="a"]' } }],
          },
        ],
        'locator_policy_violation',
      ],
      [
        [
          {
            no: 1,
            title: 'nth',
            state: 'bound',
            operations: [{ op: 'click', target: { strategy: 'css', value: 'ul >> nth=1' } }],
          },
        ],
        'locator_policy_violation',
      ],
      [
        [
          {
            no: 1,
            title: 'position',
            state: 'bound',
            operations: [{ op: 'click', target: { strategy: 'css', value: 'li:nth-child(2)' } }],
          },
        ],
        'locator_policy_violation',
      ],
      [
        [
          {
            no: 1,
            title: 'goto',
            state: 'bound',
            operations: [{ op: 'goto', path: '//evil.example.test/x' }],
          },
        ],
        'origin_not_allowed',
      ],
      [
        [
          {
            no: 1,
            title: 'role',
            state: 'bound',
            operations: [{ op: 'click', target: { strategy: 'role', value: 'Button', name: 'x' } }],
          },
        ],
        'locator_policy_violation',
      ],
      [
        [
          {
            no: 1,
            title: 'bad reason',
            state: 'unbound',
            reason: 'navigation_only',
            operations: [],
          },
        ],
        'exploration_failed',
      ],
    ];
    for (const [steps, code] of cases) {
      let caught: unknown;
      try {
        emitScriptBody({ title: 'Case', baseUrl, steps });
      } catch (error) {
        caught = error;
      }
      expect(caught).toBeInstanceOf(CliError);
      expect((caught as CliError).code).toBe(code);
    }
  });
});
