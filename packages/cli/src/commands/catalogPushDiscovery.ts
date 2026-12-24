// Local discovery for `evidgate catalog push`: walks the customer tree without following any
// symlink, respects `.gitignore`, selects annotated tests, sidecars, sidecar-listed files and
// the root suite manifest, and refuses an unreadable, non-UTF-8, NUL or over-cap file before
// any token is read or any connection is opened. Paths are repository-relative with `/`.
import { readdir, realpath, stat } from 'node:fs/promises';
import { join, resolve } from 'node:path';

import { parse as parseYaml } from 'yaml';

import { errnoName, readFileBounded, type BoundedFileFailure } from '../boundedFile.js';
import { CliError, escapeControlCharacters } from '../errors.js';

import { isIgnored, parseGitignore, type IgnoreGroup } from './catalogPushIgnore.js';

import type { Dirent, Stats } from 'node:fs';

/** The sidecar manifest name, at any directory depth. */
export const sidecarFileName = 'evidgate.cases.yaml';
/** The suite manifest name, selected only at the repository root. */
export const suitesFileName = 'evidgate.suites.yaml';
/** The suffix that marks an annotated test file in a supported source language. */
export const annotationMarker = 'evidgate.id';
/** Selected files a push may carry (openapi `RegisterCasesRequest.files.maxItems`). */
export const maxCatalogFiles = 5000;
/** A repository-relative path's maximum length (openapi `RegisterCasesFile.path.maxLength`). */
export const maxCatalogPathLength = 1024;
/** One file's maximum text length (openapi `RegisterCasesFile.content.maxLength`). */
export const maxCatalogContentChars = 2_097_152;
/** A sidecar's maximum text length (the server's existing sidecar reader). */
export const maxCatalogSidecarChars = 1_048_576;
/** A suite manifest's maximum text length (openapi `RegisterCasesRequest.suites_manifest.maxLength`). */
export const maxCatalogSuitesManifestChars = 1_048_576;
/** Suites, members and edges caps declared by `contracts/catalog/suites.v1.json`. */
export const maxCatalogSuites = 100;
export const maxCatalogSuiteMembers = 5000;
export const maxCatalogSuiteEdges = 20_000;

const testExtensions: Readonly<Record<string, true>> = {
  '.ts': true,
  '.tsx': true,
  '.js': true,
  '.jsx': true,
  '.mjs': true,
  '.cjs': true,
  '.mts': true,
  '.cts': true,
  '.py': true,
};
const forbiddenPathCharacters = /[\p{Cc}\p{Cf}]/u;
const ignoredDirectoryNames: Readonly<Record<string, true>> = {
  '.git': true,
  node_modules: true,
};

/** One selected file: its repository-relative path and UTF-8 text. */
export interface CatalogPushFile {
  readonly path: string;
  readonly content: string;
}

/** What one local discovery found, before the request body is built. */
export interface CatalogPushDiscovery {
  readonly files: readonly CatalogPushFile[];
  /** Root `evidgate.suites.yaml` text, when the tree has one. */
  readonly suitesManifest: string | undefined;
  /** Suite slugs read from the suite manifest, in manifest order. */
  readonly suiteSlugs: readonly string[];
}

function treeRefused(message: string): CliError {
  return new CliError(message, { code: 'catalog_tree_refused' });
}

function pathRefused(relPath: string, reason: string): CliError {
  return treeRefused(`the file ${escapeControlCharacters(relPath)} ${reason}`);
}

/** Deterministic code-unit order, independent of the host locale. */
export function ordinalCompare(left: string, right: string): number {
  return left < right ? -1 : left > right ? 1 : 0;
}

function basenameOf(path: string): string {
  const slash = path.lastIndexOf('/');
  return slash < 0 ? path : path.slice(slash + 1);
}

function directoryOf(path: string): string {
  const slash = path.lastIndexOf('/');
  return slash < 0 ? '' : path.slice(0, slash);
}

function extensionOf(path: string): string {
  const base = basenameOf(path);
  const dot = base.lastIndexOf('.');
  return dot <= 0 ? '' : base.slice(dot);
}

/** Repository-relative path rules of the catalog (`RepoPath.IsValid`). */
export function isValidRepoPath(candidate: string): boolean {
  if (
    candidate.length === 0 ||
    candidate.length > maxCatalogPathLength ||
    candidate.startsWith('/') ||
    candidate.endsWith('/') ||
    candidate.includes('\\') ||
    forbiddenPathCharacters.test(candidate)
  ) {
    return false;
  }
  for (const segment of candidate.split('/')) {
    if (segment.length === 0 || segment === '.' || segment === '..') {
      return false;
    }
  }
  return true;
}

/** Narrowing guard shared with the command's response reader: a plain JSON/YAML object. */
export function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

/** Decodes one bounded file, refusing invalid UTF-8, NUL and text over `maxChars`. */
async function readTextFile(absPath: string, relPath: string, maxChars: number): Promise<string> {
  const result = await readFileBounded(absPath, maxChars * 4);
  if (!result.ok) {
    if (result.failure.kind === 'empty') {
      return '';
    }
    throw readFailure(result.failure, relPath, maxChars);
  }
  let text: string;
  try {
    text = new TextDecoder('utf-8', { fatal: true }).decode(result.bytes);
  } catch {
    throw pathRefused(relPath, 'is not valid UTF-8');
  }
  if (text.includes('\u0000')) {
    throw pathRefused(relPath, 'holds a NUL character');
  }
  if (text.length > maxChars) {
    throw pathRefused(relPath, `is larger than ${maxChars} characters`);
  }
  return text;
}

function readFailure(failure: BoundedFileFailure, relPath: string, maxChars: number): CliError {
  switch (failure.kind) {
    case 'too_large':
      return pathRefused(relPath, `is larger than ${maxChars} characters`);
    case 'unreadable':
      return pathRefused(relPath, `could not be read (${failure.errno})`);
    case 'not_regular_file':
      return pathRefused(relPath, 'is not a regular file');
    case 'empty':
      return pathRefused(relPath, 'is empty');
    case 'changed':
      return pathRefused(relPath, 'changed while it was being read');
  }
}

interface WalkedEntry {
  readonly relPath: string;
  readonly readPath: string;
}

interface ResolvedChild {
  readonly kind: 'dir' | 'file';
  readonly relPath: string;
  readonly readPath: string;
}

// A link is neither followed nor read, wherever it points: outside the root it would leak,
// inside it would duplicate a case or reach an ignored directory.
function resolveChild(absDir: string, relDir: string, dirent: Dirent): ResolvedChild | undefined {
  const readPath = join(absDir, dirent.name);
  const relPath = relDir.length === 0 ? dirent.name : `${relDir}/${dirent.name}`;
  if (dirent.isDirectory()) {
    return { kind: 'dir', relPath, readPath };
  }
  return dirent.isFile() ? { kind: 'file', relPath, readPath } : undefined;
}

async function listChildren(absDir: string, relDir: string): Promise<readonly ResolvedChild[]> {
  let dirents: Dirent[];
  try {
    dirents = await readdir(absDir, { withFileTypes: true });
  } catch (error) {
    const where =
      relDir.length === 0
        ? 'the root directory'
        : `the directory ${escapeControlCharacters(relDir)}`;
    throw treeRefused(`${where} could not be read (${errnoName(error)})`);
  }
  dirents.sort((left, right) => ordinalCompare(left.name, right.name));
  const children: ResolvedChild[] = [];
  for (const dirent of dirents) {
    if (ignoredDirectoryNames[dirent.name] === true) {
      continue;
    }
    const child = resolveChild(absDir, relDir, dirent);
    if (child !== undefined) {
      children.push(child);
    }
  }
  return children;
}

async function ignoreGroupsFor(
  relDir: string,
  children: readonly ResolvedChild[],
  inherited: readonly IgnoreGroup[],
): Promise<readonly IgnoreGroup[]> {
  const ignoreChild = children.find((child) => basenameOf(child.relPath) === '.gitignore');
  if (ignoreChild === undefined || ignoreChild.kind !== 'file') {
    return inherited;
  }
  const text = await readTextFile(
    ignoreChild.readPath,
    ignoreChild.relPath,
    maxCatalogSidecarChars,
  );
  const rules = parseGitignore(text);
  return rules.length > 0 ? [...inherited, { baseDir: relDir, rules }] : inherited;
}

async function walkDir(
  absDir: string,
  relDir: string,
  inheritedGroups: readonly IgnoreGroup[],
  found: WalkedEntry[],
): Promise<void> {
  const children = await listChildren(absDir, relDir);
  const groups = await ignoreGroupsFor(relDir, children, inheritedGroups);
  for (const child of children) {
    if (isIgnored(child.relPath, child.kind === 'dir', groups)) {
      continue;
    }
    if (child.kind === 'dir') {
      await walkDir(child.readPath, child.relPath, groups, found);
    } else {
      found.push({ relPath: child.relPath, readPath: child.readPath });
    }
  }
}

async function walkTree(rootReal: string): Promise<readonly WalkedEntry[]> {
  const found: WalkedEntry[] = [];
  await walkDir(rootReal, '', [], found);
  return found.sort((left, right) => ordinalCompare(left.relPath, right.relPath));
}

function parseSidecarListedFiles(sidecarPath: string, text: string): readonly string[] {
  let document: unknown;
  try {
    document = parseYaml(text);
  } catch {
    throw pathRefused(sidecarPath, 'is not valid YAML');
  }
  if (!isRecord(document) || !Array.isArray(document['cases'])) {
    throw pathRefused(sidecarPath, 'must be a mapping with a cases list');
  }
  if (document['cases'].length > 5000) {
    throw pathRefused(sidecarPath, 'has more than 5000 case entries');
  }
  const directory = directoryOf(sidecarPath);
  const listed: string[] = [];
  for (const entry of document['cases']) {
    if (!isRecord(entry) || typeof entry['file'] !== 'string') {
      throw pathRefused(sidecarPath, 'has a case entry without a file path');
    }
    const relative = entry['file'];
    const full = directory.length === 0 ? relative : `${directory}/${relative}`;
    if (!isValidRepoPath(relative) || !isValidRepoPath(full)) {
      throw pathRefused(sidecarPath, 'names a file path outside its directory');
    }
    listed.push(full);
  }
  return listed;
}

function parseSuiteManifest(suitesPath: string, text: string): readonly string[] {
  let document: unknown;
  try {
    document = parseYaml(text);
  } catch {
    throw pathRefused(suitesPath, 'is not valid YAML');
  }
  if (!isRecord(document) || !Array.isArray(document['suites'])) {
    throw pathRefused(suitesPath, 'must be a mapping with a suites list');
  }
  const suites = document['suites'];
  if (suites.length > maxCatalogSuites) {
    throw pathRefused(suitesPath, `declares more than ${maxCatalogSuites} suites`);
  }
  const slugs: string[] = [];
  for (const suite of suites) {
    if (!isRecord(suite)) {
      continue;
    }
    if (Array.isArray(suite['members']) && suite['members'].length > maxCatalogSuiteMembers) {
      throw pathRefused(
        suitesPath,
        `declares a suite with more than ${maxCatalogSuiteMembers} members`,
      );
    }
    if (Array.isArray(suite['edges']) && suite['edges'].length > maxCatalogSuiteEdges) {
      throw pathRefused(
        suitesPath,
        `declares a suite with more than ${maxCatalogSuiteEdges} edges`,
      );
    }
    if (typeof suite['slug'] === 'string') {
      slugs.push(suite['slug']);
    }
  }
  return slugs;
}

function maxCharsForFile(relPath: string): number {
  return basenameOf(relPath) === sidecarFileName ? maxCatalogSidecarChars : maxCatalogContentChars;
}

async function resolveRoot(rootInput: string): Promise<string> {
  let rootReal: string;
  try {
    rootReal = await realpath(resolve(rootInput));
  } catch (error) {
    throw treeRefused(`the root directory could not be read (${errnoName(error)})`);
  }
  let rootStat: Stats;
  try {
    rootStat = await stat(rootReal);
  } catch (error) {
    throw treeRefused(`the root directory could not be read (${errnoName(error)})`);
  }
  if (!rootStat.isDirectory()) {
    throw treeRefused('the root path is not a directory');
  }
  return rootReal;
}

interface SelectionContext {
  readonly walked: readonly WalkedEntry[];
  readonly byPath: ReadonlyMap<string, string>;
  readonly selected: Map<string, string>;
}

async function selectFile(
  context: SelectionContext,
  relPath: string,
  maxChars: number,
): Promise<string> {
  const existing = context.selected.get(relPath);
  if (existing !== undefined) {
    return existing;
  }
  const readPath = context.byPath.get(relPath);
  if (readPath === undefined) {
    throw treeRefused(`the selected path ${escapeControlCharacters(relPath)} is not in the tree`);
  }
  const text = await readTextFile(readPath, relPath, maxChars);
  context.selected.set(relPath, text);
  return text;
}

async function selectSidecars(context: SelectionContext): Promise<void> {
  for (const entry of context.walked) {
    if (basenameOf(entry.relPath) !== sidecarFileName) {
      continue;
    }
    const sidecarText = await selectFile(context, entry.relPath, maxCatalogSidecarChars);
    for (const listedPath of parseSidecarListedFiles(entry.relPath, sidecarText)) {
      if (!context.byPath.has(listedPath)) {
        throw treeRefused(
          `the sidecar ${escapeControlCharacters(entry.relPath)} names a file that is not in the tree`,
        );
      }
      await selectFile(context, listedPath, maxCharsForFile(listedPath));
    }
  }
}

async function readSuites(
  context: SelectionContext,
): Promise<{ readonly text: string | undefined; readonly slugs: readonly string[] }> {
  const readPath = context.byPath.get(suitesFileName);
  if (readPath === undefined) {
    return { text: undefined, slugs: [] };
  }
  const text = await readTextFile(readPath, suitesFileName, maxCatalogSuitesManifestChars);
  return { text, slugs: parseSuiteManifest(suitesFileName, text) };
}

async function selectAnnotatedTests(context: SelectionContext): Promise<void> {
  for (const entry of context.walked) {
    if (
      context.selected.has(entry.relPath) ||
      testExtensions[extensionOf(entry.relPath)] !== true
    ) {
      continue;
    }
    const text = await readTextFile(entry.readPath, entry.relPath, maxCatalogContentChars);
    if (text.includes(annotationMarker)) {
      context.selected.set(entry.relPath, text);
    }
  }
}

function finalizeSelection(selected: ReadonlyMap<string, string>): readonly CatalogPushFile[] {
  if (selected.size > maxCatalogFiles) {
    throw treeRefused(
      `the tree selects ${selected.size} files, over the ${maxCatalogFiles}-file cap`,
    );
  }
  const files: CatalogPushFile[] = [];
  for (const relPath of [...selected.keys()].sort(ordinalCompare)) {
    if (!isValidRepoPath(relPath)) {
      throw treeRefused(
        `the path ${escapeControlCharacters(relPath)} is not a valid repository path`,
      );
    }
    const content = selected.get(relPath);
    if (content === undefined) {
      continue;
    }
    const limit = maxCharsForFile(relPath);
    if (content.length > limit) {
      throw pathRefused(relPath, `is larger than ${limit} characters`);
    }
    files.push({ path: relPath, content });
  }
  return files;
}

/** Walks `rootInput` and returns the complete selected set, sorted by ordinal path. */
export async function discoverCatalogPush(rootInput: string): Promise<CatalogPushDiscovery> {
  const rootReal = await resolveRoot(rootInput);
  const walked = await walkTree(rootReal);
  const byPath = new Map<string, string>();
  for (const entry of walked) {
    byPath.set(entry.relPath, entry.readPath);
  }
  const context: SelectionContext = { walked, byPath, selected: new Map<string, string>() };
  await selectSidecars(context);
  const suites = await readSuites(context);
  await selectAnnotatedTests(context);
  return {
    files: finalizeSelection(context.selected),
    suitesManifest: suites.text,
    suiteSlugs: suites.slugs,
  };
}
