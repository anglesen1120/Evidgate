import { dirname, join, resolve } from 'node:path';

import { describe, expect, it } from 'vitest';

import { captureCliError } from '../commands/cliSpec.testing.js';
import { parsePlaywrightListWithParams } from '../playwrightList.js';
import { fileFilter, readListing } from './selection.js';

const configPath = '/work/app/playwright.config.ts';

function report(parts: Record<string, unknown>): string {
  return JSON.stringify({
    config: { rootDir: '/work/app/e2e', projects: [] },
    suites: [],
    ...parts,
  });
}

const suite = (file: string): Record<string, unknown> => ({
  title: file,
  file,
  specs: [],
  suites: [],
});

describe('readListing', () => {
  it('ReadListing_ReportWithSuites_ReturnsTheTextRootAndAbsoluteFiles', () => {
    const text = report({
      suites: [suite('a.spec.ts'), suite('/abs/b.spec.ts'), { title: 'no file' }],
    });

    const listing = readListing(text, configPath);

    expect(listing.text).toBe(text);
    expect(listing.rootDir).toBe('/work/app/e2e');
    expect(listing.files).toEqual([resolve('/work/app/e2e', 'a.spec.ts'), '/abs/b.spec.ts']);
  });

  it('ReadListing_NoRootDirInTheReport_FallsBackToTheConfigDirectory', () => {
    const text = JSON.stringify({ config: {}, suites: [suite('a.spec.ts')] });

    expect(readListing(text, configPath).rootDir).toBe(dirname(configPath));
  });

  it('ReadListing_ProjectOutputDirs_AreAddedOnceToTheDefaultResultsDirectory', () => {
    const text = report({
      suites: [suite('a.spec.ts')],
      config: {
        rootDir: '/work/app/e2e',
        projects: [{ outputDir: '/o/one' }, { outputDir: '/o/one' }, { outputDir: 7 }, {}],
      },
    });

    expect(readListing(text, configPath).outputDirs).toEqual([
      join('/work/app/e2e', 'test-results'),
      '/o/one',
    ]);
  });

  it('ReadListing_ConfigWithShard_RefusesWithInvalidConfig', () => {
    const sharded = report({
      suites: [suite('a.spec.ts')],
      config: { rootDir: '/work/app/e2e', shard: { current: 1, total: 2 } },
    });
    const unsharded = report({
      suites: [suite('a.spec.ts')],
      config: { rootDir: '/work/app/e2e', shard: null },
    });

    expect(captureCliError(() => readListing(sharded, configPath)).code).toBe('invalid_config');
    expect(readListing(unsharded, configPath).files).toHaveLength(1);
  });

  it('ReadListing_ShardAndNothingSelected_ReportsTheShardFirst', () => {
    const text = report({ config: { rootDir: '/r', shard: { current: 1, total: 2 } } });

    expect(captureCliError(() => readListing(text, configPath)).code).toBe('invalid_config');
  });

  it.each([
    ['no errors', []],
    ['only the no-tests error', [{ message: 'Error: No tests found' }]],
    [
      'the no-tests error with its hint',
      [{ message: 'Error: No tests found.\nMake sure that arguments are regular expressions' }],
    ],
  ])('ReadListing_NoSuitesAnd_%s_IsAnEmptySelection', (_what, errors) => {
    const error = captureCliError(() => readListing(report({ errors }), configPath));

    expect(error.code).toBe('script_not_selected');
  });

  it.each([
    ['a syntax error', [{ message: 'SyntaxError: Unexpected token' }]],
    ['an error without a message', [{ location: { file: 'a.spec.ts' } }]],
    [
      'a load error next to the no-tests one',
      [{ message: 'Error: No tests found' }, { message: 'Error: boom' }],
    ],
  ])('ReadListing_NoSuitesAnd_%s_IsNotMistakenForAnEmptySelection', (_what, errors) => {
    const text = report({ errors });

    const listing = readListing(text, configPath);

    expect(listing.files).toEqual([]);
    // The unchanged text still carries the error, so the manifest parse refuses it.
    expect(
      captureCliError(() => parsePlaywrightListWithParams(listing.text, () => undefined)).message,
    ).toContain('collection error');
  });

  it('ReadListing_TextThatIsNotJson_RefusesAsAnInvalidLocalManifest', () => {
    const error = captureCliError(() => readListing('Error: cannot find module', configPath));

    expect(error.code).toBe('manifest_invalid_local');
  });
});

describe('fileFilter', () => {
  const metacharacters = ['.', '*', '+', '?', '^', '$', '{', '}', '(', ')', '|', '[', ']', '\\'];

  it.each(metacharacters)('FileFilter_PathWithMetacharacter_%s_MatchesOnlyThatPath', (char) => {
    const path = `/p/a${char}b.spec.ts`;
    const pattern = new RegExp(fileFilter(path));

    expect(pattern.test(path)).toBe(true);
    expect(pattern.test(`/p/aXb.spec.ts`)).toBe(false);
    expect(pattern.test(`/p/ab.spec.ts`)).toBe(false);
  });

  it('FileFilter_PathWithSpacesAndGroups_MatchesItselfAndIsAnchored', () => {
    const path = '/my proj (1)/tests/a+b [x].spec.ts';
    const pattern = new RegExp(fileFilter(path));

    expect(pattern.test(path)).toBe(true);
    expect(pattern.test(`/root${path}`)).toBe(false);
    expect(pattern.test(`${path}.bak`)).toBe(false);
    expect(pattern.test('/my proj 1/tests/ab x.spec.ts')).toBe(false);
  });

  it('FileFilter_DotInTheName_IsNotAWildcardForTheSiblingFile', () => {
    const pattern = new RegExp(fileFilter('/p/a.spec.ts'));

    expect(pattern.test('/p/a.spec.ts')).toBe(true);
    expect(pattern.test('/p/aXspec.ts')).toBe(false);
    expect(pattern.test('/p/a.spec.tsx')).toBe(false);
  });

  it('FileFilter_WindowsPath_MatchesItself', () => {
    const path = 'C:\\proj\\a.spec.ts';

    expect(new RegExp(fileFilter(path)).test(path)).toBe(true);
  });
});
