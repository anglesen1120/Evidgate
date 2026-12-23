// Reads one manual case step sentence (English or Vietnamese) into an action and, from
// `expected`, an assertion. Only the full grammar this file knows is accepted: anything
// else (negation, a disabled target, several actions, an unknown expected form) is
// unreadable, so the step stays unbound instead of being guessed.
import { valueLooksSecret } from '@evidgate/variant';

import {
  consumeAny,
  ELEMENT_ROLES,
  isWord,
  matchPhrase,
  parseTarget,
  pathOfToken,
  tokenize,
  wordAt,
  type ElementKind,
  type Target,
  type Token,
} from './stepTokens.js';
import type { CaseStep } from './types.js';

export type Action =
  | { readonly kind: 'goto'; readonly path: string }
  | { readonly kind: 'click' | 'check' | 'uncheck' | 'hover'; readonly target: Target }
  | { readonly kind: 'fill' | 'select'; readonly target: Target; readonly value: string };

export type Assertion =
  | { readonly kind: 'visible'; readonly name: string; readonly roles: readonly string[] }
  | { readonly kind: 'absent'; readonly name: string }
  | { readonly kind: 'urlPath'; readonly path: string }
  | {
      readonly kind: 'fieldValue';
      readonly name: string;
      readonly roles: readonly string[];
      readonly value: string;
    };

export type Reading =
  | { readonly kind: 'readable'; readonly action: Action; readonly assertion: Assertion | null }
  | { readonly kind: 'unreadable' };

const UNREADABLE: Reading = { kind: 'unreadable' };

/** Verb and connector phrase lists: phrase alternatives first, words inside a phrase split on space. */
function phrases(spec: string): readonly (readonly string[])[] {
  return spec.split('|').map((phrase) => phrase.trim().split(/\s+/u));
}

function exactAny(tokens: readonly Token[], list: readonly (readonly string[])[]): boolean {
  return list.some((phrase) => phrase.length === tokens.length && matchPhrase(tokens, 0, phrase));
}

const HAZARD_WORDS: Readonly<Record<string, true>> = {
  then: true,
  and: true,
  or: true,
  also: true,
  plus: true,
  both: true,
  after: true,
  afterwards: true,
  before: true,
  while: true,
  until: true,
  twice: true,
  again: true,
  if: true,
  when: true,
  unless: true,
  not: true,
  no: true,
  never: true,
  without: true,
  cannot: true,
  "can't": true,
  "don't": true,
  "doesn't": true,
  "isn't": true,
  "aren't": true,
  "won't": true,
  "didn't": true,
  "shouldn't": true,
  "mustn't": true,
  "haven't": true,
  "hasn't": true,
  disabled: true,
  inactive: true,
  greyed: true,
  grayed: true,
  unavailable: true,
  và: true,
  hoặc: true,
  rồi: true,
  sau: true,
  đó: true,
  tiếp: true,
  theo: true,
  không: true,
  chưa: true,
  đừng: true,
  chẳng: true,
  nếu: true,
  khi: true,
  vô: true,
  khóa: true,
};

const HAZARD_PAIRS: readonly (readonly string[])[] = [
  ['sau', 'đó'],
  ['tiếp', 'theo'],
  ['vô', 'hiệu'],
  ['bị', 'khóa'],
  ['đã', 'khóa'],
];

function isHazard(tokens: readonly Token[]): boolean {
  for (let i = 0; i < tokens.length; i++) {
    const w = wordAt(tokens, i);
    if (w === null) continue;
    if (HAZARD_WORDS[w] === true) return true;
    if (HAZARD_PAIRS.some((pair) => matchPhrase(tokens, i, pair))) return true;
  }
  return false;
}

const GOTO_VERBS = phrases('go to|goto|navigate to|navigate|visit|open|truy cập|đi đến|mở');
const HOME_PAGES = phrases(
  'home page|homepage|home|start page|landing page|root|base url|trang chủ|trang bắt đầu|trang chính',
);

function parseGoto(tokens: readonly Token[]): Action | null {
  const after = consumeAny(tokens, 0, GOTO_VERBS);
  if (after === null) return null;
  const rest = tokens.slice(isWord(tokens, after, 'the') ? after + 1 : after);
  if (rest.length === 0) return null;
  if (exactAny(rest, HOME_PAGES)) return { kind: 'goto', path: '' };
  if (rest.length === 1) {
    const path = pathOfToken(rest[0]);
    if (path !== null) return { kind: 'goto', path };
  }
  return null;
}

const CLICK_VERBS = phrases(
  'click on|click vào|click|nhấp vào|nhấp|bấm vào|bấm|nhấn vào|nhấn|tap on|tap|press|open|mở|chọn',
);

const CLICKABLE: readonly ElementKind[] = [
  'button',
  'link',
  'checkbox',
  'radio',
  'switch',
  'heading',
  'tab',
  'menuitem',
  'option',
];

function kindIn(kind: ElementKind | null, allowed: readonly ElementKind[]): boolean {
  return kind === null || allowed.includes(kind);
}

function parseClick(tokens: readonly Token[]): Action | null {
  const after = consumeAny(tokens, 0, CLICK_VERBS);
  if (after === null) return null;
  const parsed = parseTarget(tokens, after);
  if (parsed === null || parsed.next !== tokens.length) return null;
  const kind = parsed.target.kind;
  if (isWord(tokens, 0, 'chọn')) {
    if (kind === null || !CLICKABLE.includes(kind)) return null;
  } else if (kind !== null && kind !== 'heading' && !CLICKABLE.includes(kind)) {
    return null;
  }
  return { kind: 'click', target: parsed.target };
}

const HOVER_VERBS = phrases(
  'hover over|hover on|hover above|hover|di chuyển chuột qua|di chuyển chuột đến|di chuột qua|di chuột vào|di chuột lên|di chuột|rê chuột đến|rê chuột qua|rê chuột lên|rê chuột',
);
const HOVER_PREP = phrases('over|on|above');

function parseHover(tokens: readonly Token[]): Action | null {
  let at = consumeAny(tokens, 0, HOVER_VERBS);
  if (at === null) return null;
  if (isWord(tokens, at, 'the') && isWord(tokens, at + 1, 'mouse')) at += 2;
  at = consumeAny(tokens, at, HOVER_PREP) ?? at;
  const parsed = parseTarget(tokens, at);
  if (parsed === null || parsed.next !== tokens.length) return null;
  return { kind: 'hover', target: parsed.target };
}

const FILL_VERBS = phrases(
  'type into|type in|type|enter|fill in|fill|input|nhập vào|nhập|gõ vào|gõ|điền vào|điền',
);
const FILL_PREP = phrases('into|in|vào|vô|to');
const FILL_CONNECTORS = phrases('with|as|to|nội dung|giá trị|bằng|với');

function parseFill(tokens: readonly Token[]): Action | null {
  const after = consumeAny(tokens, 0, FILL_VERBS);
  if (after === null) return null;
  const first = tokens[after];
  if (first?.t === 'q') {
    const prep = consumeAny(tokens, after + 1, FILL_PREP);
    if (prep !== null) {
      const parsed = parseTarget(tokens, prep);
      if (
        parsed === null ||
        parsed.next !== tokens.length ||
        !kindIn(parsed.target.kind, ['field'])
      )
        return null;
      return { kind: 'fill', target: parsed.target, value: first.v };
    }
  }
  const parsed = parseTarget(tokens, after);
  if (parsed === null || !kindIn(parsed.target.kind, ['field'])) return null;
  const at = consumeAny(tokens, parsed.next, FILL_CONNECTORS) ?? parsed.next;
  const value = tokens[at];
  if (value?.t !== 'q' || at + 1 !== tokens.length) return null;
  return { kind: 'fill', target: parsed.target, value: value.v };
}

const SELECT_VERBS = phrases('select value|select|choose|pick|chọn');
const SELECT_PREP = phrases('from|in|trong|từ|của');
const SELECT_CONNECTORS = phrases('with|as|to|bằng|với');

function parseSelect(tokens: readonly Token[]): Action | null {
  const after = consumeAny(tokens, 0, SELECT_VERBS);
  if (after === null) return null;
  const first = tokens[after];
  if (first?.t === 'q') {
    const prep = consumeAny(tokens, after + 1, SELECT_PREP);
    if (prep !== null) {
      const parsed = parseTarget(tokens, prep);
      if (
        parsed === null ||
        parsed.next !== tokens.length ||
        !kindIn(parsed.target.kind, ['combobox'])
      )
        return null;
      return { kind: 'select', target: parsed.target, value: first.v };
    }
  }
  const parsed = parseTarget(tokens, after);
  if (parsed === null || !kindIn(parsed.target.kind, ['combobox'])) return null;
  const at = consumeAny(tokens, parsed.next, SELECT_CONNECTORS);
  const value = tokens[at ?? -1];
  if (at === null || value?.t !== 'q' || at + 1 !== tokens.length) return null;
  return { kind: 'select', target: parsed.target, value: value.v };
}

const CHECK_VERBS = phrases('check the box|check|tick|đánh dấu vào|đánh dấu|tích vào');
const UNCHECK_VERBS = phrases('uncheck|untick|bỏ đánh dấu|bỏ chọn|bỏ dấu|bỏ tick');

function parseCheck(tokens: readonly Token[]): Action | null {
  const checked = consumeAny(tokens, 0, CHECK_VERBS);
  const unchecked = checked === null ? consumeAny(tokens, 0, UNCHECK_VERBS) : null;
  const after = checked ?? unchecked;
  if (after === null) return null;
  const parsed = parseTarget(tokens, after);
  if (parsed === null || parsed.next !== tokens.length) return null;
  const kind = parsed.target.kind;
  if (checked !== null) {
    return kindIn(kind, ['checkbox', 'radio', 'switch'])
      ? { kind: 'check', target: parsed.target }
      : null;
  }
  return kindIn(kind, ['checkbox', 'switch']) ? { kind: 'uncheck', target: parsed.target } : null;
}

export function parseAction(tokens: readonly Token[]): Action | null {
  if (isHazard(tokens)) return null;
  return (
    parseGoto(tokens) ??
    parseClick(tokens) ??
    parseHover(tokens) ??
    parseFill(tokens) ??
    parseSelect(tokens) ??
    parseCheck(tokens)
  );
}

const URL_SUBJECTS = phrases('page url|url|address|path|location|địa chỉ|đường dẫn');
const URL_VERBS = phrases(
  'navigates to|navigates|redirects to|redirects|goes to|goes|lands on|lands at|lands|ends up at|ends up on|ends at|ends on|leads to|takes me to|chuyển hướng đến|chuyển đến|đi đến|dẫn đến|đưa đến|quay về|trở về',
);
const URL_LINKERS: Readonly<Record<string, true>> = {
  is: true,
  should: true,
  be: true,
  now: true,
  at: true,
  on: true,
  equals: true,
  becomes: true,
  to: true,
  goes: true,
  navigates: true,
  redirects: true,
  lands: true,
  ends: true,
  up: true,
  là: true,
  đang: true,
  ở: true,
  tại: true,
  chuyển: true,
  hướng: true,
  đến: true,
  vẫn: true,
  nằm: true,
};

function parseUrlAssertion(tokens: readonly Token[]): Assertion | null {
  const path = pathOfToken(tokens[tokens.length - 1]);
  if (path === null) return null;
  let at = isWord(tokens, 0, 'the') ? 1 : 0;
  if (isWord(tokens, at, 'page') || isWord(tokens, at, 'trang')) at++;
  const subject = consumeAny(tokens, at, URL_SUBJECTS);
  const verb = subject === null ? consumeAny(tokens, at, URL_VERBS) : null;
  const after = subject ?? verb;
  if (after === null || after >= tokens.length) return null;
  for (let i = after; i < tokens.length - 1; i++) {
    const w = wordAt(tokens, i);
    if (w === null || URL_LINKERS[w] !== true) return null;
  }
  return { kind: 'urlPath', path };
}

const VALUE_OF = phrases('the value of|value of|giá trị của');
const FIELD_CONNECTORS = phrases(
  'has the value|has value|is set to|has|with|contains|shows|holds|equals|displays|có giá trị|có nội dung|chứa|hiển thị|có|bằng|là|được điền|is',
);
const EMPTY_WORDS: Readonly<Record<string, true>> = {
  empty: true,
  blank: true,
  trống: true,
  rỗng: true,
};
const EMPTY_FILLERS: Readonly<Record<string, true>> = { is: true, be: true, now: true, là: true };

function isEmptyPhrase(tokens: readonly Token[], from: number): boolean {
  if (from >= tokens.length) return false;
  let hasEmpty = false;
  for (let i = from; i < tokens.length; i++) {
    const w = wordAt(tokens, i);
    if (w === null) return false;
    if (EMPTY_WORDS[w] === true) hasEmpty = true;
    else if (EMPTY_FILLERS[w] !== true) return false;
  }
  return hasEmpty;
}

function parseFieldValue(tokens: readonly Token[]): Assertion | null {
  const lead = consumeAny(tokens, 0, VALUE_OF);
  if (lead !== null) {
    const parsed = parseTarget(tokens, lead);
    if (parsed === null || !kindIn(parsed.target.kind, ['field'])) return null;
    const at = consumeAny(tokens, parsed.next, FIELD_CONNECTORS);
    const value = tokens[at ?? -1];
    if (at === null || value?.t !== 'q' || at + 1 !== tokens.length) return null;
    return fieldValue(parsed.target, value.v);
  }
  const parsed = parseTarget(tokens, 0);
  if (parsed === null || !kindIn(parsed.target.kind, ['field'])) return null;
  if (isEmptyPhrase(tokens, parsed.next)) return fieldValue(parsed.target, '');
  const at = consumeAny(tokens, parsed.next, FIELD_CONNECTORS);
  const value = tokens[at ?? -1];
  if (at === null || value?.t !== 'q' || at + 1 !== tokens.length) return null;
  return fieldValue(parsed.target, value.v);
}

function fieldValue(target: Target, value: string): Assertion {
  return { kind: 'fieldValue', name: target.name, roles: ['textbox', 'searchbox'], value };
}

type PresenceKind = 'visible' | 'absent';

const PRESENCE_PREFIXES: readonly {
  readonly kind: PresenceKind;
  readonly list: readonly (readonly string[])[];
}[] = [
  {
    kind: 'absent',
    list: phrases(
      "page does not show|page doesn't show|page does not display|page doesn't display|page does not contain|page doesn't contain|page hides|page has no|screen does not show|screen doesn't show|screen hides|screen has no|trang không hiển thị|trang không có|trang không chứa|màn hình không hiển thị",
    ),
  },
  {
    kind: 'visible',
    list: phrases(
      'page shows|page displays|page contains|page has|page is showing|page presents|screen shows|screen displays|screen contains|screen has|trang hiển thị|trang có|trang chứa|màn hình hiển thị',
    ),
  },
  { kind: 'visible', list: phrases('you should see|you see|see|expect|thấy|nhìn thấy') },
  {
    kind: 'absent',
    list: phrases(
      "there is no|there are no|does not show|doesn't show|do not see|don't see|not see|không còn thấy|không thấy|no",
    ),
  },
];

const VISIBLE_SUFFIXES = phrases(
  'is visible on the page|is visible on the screen|is visible|is displayed|is shown|is present|is on the page|is on screen|is now visible|is still visible|visible|displayed|shown|present|appears|appear|shows up|hiển thị trên trang|đang hiển thị|vẫn hiển thị|là hiển thị|xuất hiện trên trang|hiển thị|xuất hiện|hiện ra|có trên trang',
);

const ABSENT_SUFFIXES = phrases(
  "is not visible anymore|is not visible any more|is no longer visible|is no longer shown|is no longer displayed|is no longer there|is not visible on the page|is not visible|is not displayed|is not shown|is not present|is not on the page|should not be visible|should not appear|does not appear|doesn't appear|does not show|doesn't show|is hidden|is absent|is gone|is removed|is missing|disappears|disappeared|không còn hiển thị|không còn xuất hiện|không hiển thị|không xuất hiện|không còn|không thấy|không tồn tại|đã biến mất|biến mất|bị ẩn",
);

function presence(kind: PresenceKind, target: Target): Assertion {
  if (kind === 'absent') return { kind: 'absent', name: target.name };
  const roles = target.kind === null ? [] : ELEMENT_ROLES[target.kind];
  return { kind: 'visible', name: target.name, roles };
}

function parsePresence(tokens: readonly Token[]): Assertion | null {
  for (const prefix of PRESENCE_PREFIXES) {
    const startsAt = isWord(tokens, 0, 'the') ? 1 : 0;
    const at = consumeAny(tokens, startsAt, prefix.list);
    if (at === null) continue;
    const parsed = parseTarget(tokens, at);
    if (parsed !== null && parsed.next === tokens.length)
      return presence(prefix.kind, parsed.target);
    return null;
  }
  const parsed = parseTarget(tokens, 0);
  if (parsed === null) return null;
  const rest = tokens.slice(parsed.next);
  if (exactAny(rest, ABSENT_SUFFIXES)) return presence('absent', parsed.target);
  if (exactAny(rest, VISIBLE_SUFFIXES)) return presence('visible', parsed.target);
  return null;
}

export function parseExpected(tokens: readonly Token[]): Assertion | null {
  return parseUrlAssertion(tokens) ?? parseFieldValue(tokens) ?? parsePresence(tokens);
}

/** Reads one case step; unreadable when either sentence falls outside the full grammar. */
export function readStep(step: CaseStep): Reading {
  const actionTokens = tokenize(step.action);
  if (actionTokens === null) return UNREADABLE;
  const action = parseAction(actionTokens);
  if (action === null) return UNREADABLE;
  let assertion: Assertion | null = null;
  if (step.expected.trim().length > 0) {
    const expectedTokens = tokenize(step.expected);
    if (expectedTokens === null) return UNREADABLE;
    assertion = parseExpected(expectedTokens);
    if (assertion === null) return UNREADABLE;
  }
  return { kind: 'readable', action, assertion };
}

const QUOTED_SPAN = /("[^"]*"|“[^”]*”|«[^»]*»|'[^']*')/gu;

/** Replaces any quoted secret-shaped (or listed) value in emitted step text with a placeholder. */
export function maskTitle(text: string, secrets: readonly string[] = []): string {
  return text.replace(QUOTED_SPAN, (span) => {
    const inner = span.slice(1, -1);
    if (inner.length === 0) return span;
    return secrets.includes(inner) || valueLooksSecret(inner) ? '"[redacted]"' : span;
  });
}
