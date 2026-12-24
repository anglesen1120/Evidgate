// A small `.gitignore` matcher for `evidgate catalog push` discovery: no dependency beyond
// Node. Supported: comments, blank lines, `!` negation, trailing `/` (directory only), a
// leading `/` anchor, `*`, `?`, `**`, `\x` escapes and simple `[...]` character classes. Rules are evaluated in
// file order and later groups (nested `.gitignore` files) override earlier ones. An ignored
// directory is never entered, so a negation cannot re-include its descendants.

import { CliError } from '../errors.js';

/** One compiled `.gitignore` line. */
export interface IgnoreRule {
  readonly negated: boolean;
  readonly directoryOnly: boolean;
  readonly hasSlash: boolean;
  readonly regex: RegExp;
}

/** Rules from one `.gitignore`, anchored at the repository-relative directory holding it. */
export interface IgnoreGroup {
  readonly baseDir: string;
  readonly rules: readonly IgnoreRule[];
}

function escapeRegexCharacter(character: string): string {
  return /[\\^$.*+?()[\]{}|]/.test(character) ? `\\${character}` : character;
}

// A pattern this matcher cannot read as git does refuses the tree: guessing could send ignored files.
function unreadable(): CliError {
  return new CliError('a .gitignore pattern could not be read', { code: 'catalog_tree_refused' });
}

/** Translates the glob part of one rule into an anchored regular expression body. */
function globBody(pattern: string): string {
  let out = '';
  let index = 0;
  while (index < pattern.length) {
    const character = pattern.charAt(index);
    if (character === '*') {
      let stars = 1;
      while (pattern.charAt(index + stars) === '*') {
        stars += 1;
      }
      if (stars >= 2) {
        index += stars;
        if (pattern.charAt(index) === '/') {
          // `**/` at the start or after a slash spans zero or more directories.
          out += '(?:.*/)?';
          index += 1;
        } else {
          out += '.*';
        }
        continue;
      }
      out += '[^/]*';
      index += 1;
      continue;
    }
    if (character === '?') {
      out += '[^/]';
      index += 1;
      continue;
    }
    if (character === '\\') {
      const literal = pattern.charAt(index + 1);
      if (literal.length === 0) {
        throw unreadable();
      }
      out += escapeRegexCharacter(literal);
      index += 2;
      continue;
    }
    if (character === '[') {
      const close = pattern.indexOf(']', index + 1);
      if (close !== -1) {
        const raw = pattern.slice(index + 1, close);
        const negated = raw.startsWith('!') || raw.startsWith('^');
        const body = negated ? raw.slice(1) : raw;
        // `[]a]`, `[[:digit:]]` and escapes inside a class mean something else to git than here.
        if (body.length === 0 || body.includes('\\') || body.includes('[:')) {
          throw unreadable();
        }
        out += `[${negated ? '^' : ''}${body}]`;
        index = close + 1;
        continue;
      }
    }
    out += escapeRegexCharacter(character);
    index += 1;
  }
  return out;
}

/** Compiles one `.gitignore` file into rules; blank lines and comments yield nothing. */
export function parseGitignore(text: string): readonly IgnoreRule[] {
  const rules: IgnoreRule[] = [];
  for (const rawLine of text.split('\n')) {
    let line = rawLine.endsWith('\r') ? rawLine.slice(0, -1) : rawLine;
    line = line.replace(/(?<!\\)[ \t]+$/u, '');
    if (line.length === 0 || line.startsWith('#')) {
      continue;
    }
    let negated = false;
    if (line.startsWith('!')) {
      negated = true;
      line = line.slice(1);
    }
    if (line.length === 0) {
      continue;
    }
    const directoryOnly = line.endsWith('/');
    if (directoryOnly) {
      line = line.slice(0, -1);
    }
    const anchored = line.startsWith('/');
    if (anchored) {
      line = line.slice(1);
    }
    if (line.length === 0) {
      continue;
    }
    const hasSlash = anchored || line.includes('/');
    rules.push({
      negated,
      directoryOnly,
      hasSlash,
      regex: compile(globBody(line)),
    });
  }
  return rules;
}

function compile(body: string): RegExp {
  try {
    return new RegExp(`^${body}$`);
  } catch {
    throw unreadable();
  }
}

function relativeToBase(relPath: string, baseDir: string): string | undefined {
  if (baseDir.length === 0) {
    return relPath;
  }
  const prefix = `${baseDir}/`;
  return relPath.startsWith(prefix) ? relPath.slice(prefix.length) : undefined;
}

function basenameOf(path: string): string {
  const slash = path.lastIndexOf('/');
  return slash < 0 ? path : path.slice(slash + 1);
}

/** True when the rules in force at `relPath` ignore it or its directory. */
export function isIgnored(
  relPath: string,
  isDirectory: boolean,
  groups: readonly IgnoreGroup[],
): boolean {
  let ignored = false;
  for (const group of groups) {
    const relative = relativeToBase(relPath, group.baseDir);
    if (relative === undefined) {
      continue;
    }
    for (const rule of group.rules) {
      if (rule.directoryOnly && !isDirectory) {
        continue;
      }
      const subject = rule.hasSlash ? relative : basenameOf(relative);
      if (rule.regex.test(subject)) {
        ignored = !rule.negated;
      }
    }
  }
  return ignored;
}
