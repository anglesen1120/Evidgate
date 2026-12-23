// Tokenisation and target parsing shared by the step reader. Text is untrusted case prose:
// it is only ever split into words and quoted spans, never compiled into a pattern, and a
// form the tokenizer cannot cut cleanly yields null so the step stays unbound.

export type Token =
  | { readonly t: 'w'; readonly v: string; readonly l: string }
  | { readonly t: 'q'; readonly v: string };

export type ElementKind =
  | 'button'
  | 'link'
  | 'field'
  | 'checkbox'
  | 'radio'
  | 'switch'
  | 'combobox'
  | 'heading'
  | 'tab'
  | 'menuitem'
  | 'option';

/**
 * A case step's target name and, when the sentence named one, the element kind.
 * `kind` is null when the sentence gave only a name; the caller decides whether that is
 * actionable (roles fitting the verb) or text-only (an assertion).
 */
export interface Target {
  readonly name: string;
  readonly kind: ElementKind | null;
}

export interface TargetParse {
  readonly target: Target;
  readonly next: number;
}

const MAX_TEXT = 1000;
const MAX_NAME = 200;
const MAX_BARE_WORDS = 8;

const ELEMENT_WORDS: Readonly<Record<string, ElementKind>> = {
  button: 'button',
  'nút bấm': 'button',
  'nút nhấn': 'button',
  nút: 'button',
  btn: 'button',
  link: 'link',
  hyperlink: 'link',
  'liên kết': 'link',
  'đường liên kết': 'link',
  field: 'field',
  input: 'field',
  'text box': 'field',
  textbox: 'field',
  'text field': 'field',
  'entry field': 'field',
  'entry box': 'field',
  ô: 'field',
  'ô nhập': 'field',
  'ô văn bản': 'field',
  trường: 'field',
  'trường nhập': 'field',
  'hộp nhập': 'field',
  'hộp chữ': 'field',
  'trường văn bản': 'field',
  checkbox: 'checkbox',
  'check box': 'checkbox',
  'hộp kiểm': 'checkbox',
  'ô kiểm': 'checkbox',
  radio: 'radio',
  'radio button': 'radio',
  'nút radio': 'radio',
  'ô radio': 'radio',
  switch: 'switch',
  toggle: 'switch',
  'toggle switch': 'switch',
  'công tắc': 'switch',
  'nút gạt': 'switch',
  dropdown: 'combobox',
  'drop down': 'combobox',
  'drop-down': 'combobox',
  select: 'combobox',
  'select box': 'combobox',
  combobox: 'combobox',
  'combo box': 'combobox',
  listbox: 'combobox',
  'list box': 'combobox',
  'danh sách chọn': 'combobox',
  'danh sách': 'combobox',
  'hộp chọn': 'combobox',
  'hộp thả xuống': 'combobox',
  'menu thả xuống': 'combobox',
  heading: 'heading',
  'tiêu đề': 'heading',
  'đầu đề': 'heading',
  tab: 'tab',
  'thẻ tab': 'tab',
  'menu item': 'menuitem',
  menuitem: 'menuitem',
  'mục menu': 'menuitem',
  option: 'option',
  'lựa chọn': 'option',
};

export const ELEMENT_ROLES: Readonly<Record<ElementKind, readonly string[]>> = {
  button: ['button'],
  link: ['link'],
  field: ['textbox', 'searchbox'],
  checkbox: ['checkbox'],
  radio: ['radio'],
  switch: ['switch'],
  combobox: ['combobox'],
  heading: ['heading'],
  tab: ['tab'],
  menuitem: ['menuitem'],
  option: ['option'],
};

// Words that are part of the sentence's structure, not of a bare target name. A bare name
// carrying one of these is refused (the step is unreadable) rather than guessed.
const STOP: Readonly<Record<string, true>> = Object.fromEntries(
  `the a an and or then but not no never without if when unless that which who it its is are was were be
  been being has have had does do did should will would can could must may might to in into on at from
  with for of by as after before while until shows show showing displays display displaying contains contain
  appears appear appearing disappears appeared navigates navigate redirects redirect goes go
  lands ends url address path location page screen value empty blank set equals becomes changes click
  clicking clicks press presses type types enter enters fill fills select selects choose chooses pick
  picks hover check checks tick uncheck untick open opens tap
  và hoặc rồi sau đó tiếp theo không chưa đừng chẳng nếu khi vào trong từ của là được có với đến qua lên
  xuống ra ở tại hiển thị xuất hiện biến mất ẩn trang màn hình nút liên kết ô trường hộp kiểm radio công
  tắc danh sách chọn tiêu đề giá trị trống rỗng đang đã sẽ bị
  còn nữa thấy nhìn đi chuột rê nhấp bấm nhấn mở nhập gõ điền tích đánh dấu`
    .split(/\s+/u)
    .map((word): [string, true] => [word, true]),
);

const ROLE_KEYS: readonly string[] = Object.keys(ELEMENT_WORDS).sort((a, b) => b.length - a.length);

const TEXT_KINDS: readonly (readonly string[])[] = [
  ['thông', 'báo'],
  ['văn', 'bản'],
  ['dòng', 'chữ'],
  ['đoạn', 'văn'],
  ['nội', 'dung'],
  ['message'],
  ['text'],
  ['notice'],
  ['banner'],
  ['error'],
  ['label'],
  ['chữ'],
  ['nhãn'],
  ['lỗi'],
];

const CONNECTORS: readonly (readonly string[])[] = [
  ['with', 'text'],
  ['có', 'tên'],
  ['named'],
  ['labelled'],
  ['labeled'],
  ['called'],
  ['nhãn'],
  ['tên'],
];

const BARE_WORD = /^[\p{L}\p{N}][\p{L}\p{N}'’._-]*$/u;
const BARE_WORD_WITH_PATH = /^\/[A-Za-z0-9\-._~%!$&'()*+,;=:@/?#]*$/;

function isQuoteStart(text: string, index: number): boolean {
  for (let k = index + 1; k < text.length; k++) {
    if (text[k] !== "'") continue;
    const next = text[k + 1];
    return next === undefined || /[\s.,;:!?]/.test(next);
  }
  return false;
}

/** Punctuation a closing quote may be followed by; null when it is not sentence-final. */
function afterQuote(text: string, index: number): { ended: boolean; next: number } | null {
  const after = text[index];
  if (after === undefined) return { ended: false, next: index };
  if (after === '.') {
    if (text.slice(index + 1).trim().length > 0) return null;
    return { ended: true, next: index + 1 };
  }
  if (!/\s/.test(after)) return null;
  return { ended: false, next: index };
}

function readQuoted(text: string, start: number): { token: Token; next: number } | null {
  const opening = text[start]!;
  const close = opening === '"' ? '"' : opening === '“' ? '”' : opening === '«' ? '»' : "'";
  const end = text.indexOf(close, start + 1);
  if (end < 0) return null;
  const inner = text.slice(start + 1, end);
  if (opening !== "'" && (inner.includes('“') || (opening !== '"' && inner.includes('"'))))
    return null;
  return { token: { t: 'q', v: inner }, next: end + 1 };
}

const WORD_SEPARATORS: Readonly<Record<string, true>> = {
  ',': true,
  ';': true,
  '(': true,
  ')': true,
  '"': true,
  '“': true,
  '”': true,
  '«': true,
  '»': true,
};

function readWord(
  text: string,
  start: number,
): { readonly token: Token; readonly next: number; readonly ended: boolean } | null {
  let j = start;
  while (j < text.length) {
    const d = text[j]!;
    if (/\s/.test(d) || WORD_SEPARATORS[d] === true) break;
    if (d === "'" && isQuoteStart(text, j)) break;
    j++;
  }
  if (j === start) return null;
  let word = text.slice(start, j);
  let ended = false;
  const last = word[word.length - 1]!;
  if (last === '.' || last === '!' || last === '?') {
    if (text.slice(j).trim().length > 0) return null;
    word = word.slice(0, -1);
    ended = true;
  }
  if (word.length === 0) return null;
  const pathLike = word.startsWith('/');
  if (/[!?]/.test(word) && !(pathLike && BARE_WORD_WITH_PATH.test(word))) return null;
  if (word.includes('.') && !pathLike && !/^[\p{L}\p{N}][\p{L}\p{N}'’._-]*$/u.test(word))
    return null;
  return { token: { t: 'w', v: word, l: word.toLowerCase() }, next: j, ended };
}

/** Splits the sentence into words and quoted spans; null when the text is not one clean sentence. */
export function tokenize(raw: string): Token[] | null {
  if (raw.length > MAX_TEXT) return null;
  if (/[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]/u.test(raw)) return null;
  const text = raw.normalize('NFC').trim();
  if (text.length === 0) return null;
  const tokens: Token[] = [];
  let i = 0;
  let ended = false;
  while (i < text.length) {
    const c = text[i]!;
    if (/\s/.test(c)) {
      i++;
      continue;
    }
    if (ended) return null;
    if (
      c === ',' ||
      c === ';' ||
      c === '(' ||
      c === ')' ||
      c === '!' ||
      c === '?' ||
      c === '”' ||
      c === '»'
    ) {
      return null;
    }
    if (c === '"' || c === '“' || c === '«' || (c === "'" && isQuoteStart(text, i))) {
      const quoted = readQuoted(text, i);
      if (quoted === null) return null;
      const after = afterQuote(text, quoted.next);
      if (after === null) return null;
      ended = after.ended;
      tokens.push(quoted.token);
      i = after.next;
      continue;
    }
    const word = readWord(text, i);
    if (word === null) return null;
    ended = word.ended;
    tokens.push(word.token);
    i = word.next;
  }
  return tokens.length > 0 ? tokens : null;
}

/** Lowercased word at `index`, or null for a quote token or out of range. */
export function wordAt(tokens: readonly Token[], index: number): string | null {
  const token = tokens[index];
  return token !== undefined && token.t === 'w' ? token.l : null;
}

export function isWord(tokens: readonly Token[], index: number, word: string): boolean {
  return wordAt(tokens, index) === word;
}

/** Longest phrase of `phrases` starting at `index`, as the number of tokens it spans. */
export function consumeAny(
  tokens: readonly Token[],
  index: number,
  phrases: readonly (readonly string[])[],
): number | null {
  for (const phrase of phrases) {
    if (matchPhrase(tokens, index, phrase)) return index + phrase.length;
  }
  return null;
}

export function matchPhrase(
  tokens: readonly Token[],
  index: number,
  phrase: readonly string[],
): boolean {
  for (let k = 0; k < phrase.length; k++) {
    if (!isWord(tokens, index + k, phrase[k]!)) return false;
  }
  return true;
}

/** Length of the element word starting at `index`, if one does (longest first). */
export function matchElement(
  tokens: readonly Token[],
  index: number,
): { kind: ElementKind; length: number } | null {
  for (const key of ROLE_KEYS) {
    const parts = key.split(' ');
    if (matchPhrase(tokens, index, parts)) {
      return { kind: ELEMENT_WORDS[key]!, length: parts.length };
    }
  }
  return null;
}

function matchTextKind(tokens: readonly Token[], index: number): number | null {
  for (const phrase of TEXT_KINDS) {
    if (matchPhrase(tokens, index, phrase)) return phrase.length;
  }
  return null;
}

export function articleLength(tokens: readonly Token[], index: number): number {
  const w = wordAt(tokens, index);
  return w === 'the' || w === 'a' || w === 'an' || w === 'cái' ? 1 : 0;
}

/** Name from a quote token or a short run of plain words; null when neither is clean. */
export function scanName(
  tokens: readonly Token[],
  index: number,
): { name: string; next: number } | null {
  const tok = tokens[index];
  if (tok === undefined) return null;
  if (tok.t === 'q') {
    return tok.v.trim().length > 0 && tok.v.length <= MAX_NAME
      ? { name: tok.v, next: index + 1 }
      : null;
  }
  const words: string[] = [];
  let j = index;
  while (j < tokens.length && words.length < MAX_BARE_WORDS) {
    const token = tokens[j]!;
    if (token.t !== 'w') break;
    if (STOP[token.l] === true) break;
    if (matchElement(tokens, j) !== null) break;
    if (!BARE_WORD.test(token.v)) return null;
    words.push(token.v);
    j++;
  }
  if (words.length === 0) return null;
  const name = words.join(' ');
  return name.length <= MAX_NAME ? { name, next: j } : null;
}

/** Leading element word plus optional label connector plus name (`the Save button`). */
function parseLeadingElement(tokens: readonly Token[], index: number): TargetParse | null {
  const el = matchElement(tokens, index);
  let at = index;
  let kind: ElementKind | null = null;
  if (el !== null) {
    kind = el.kind;
    at = index + el.length;
  } else {
    const textLen = matchTextKind(tokens, index);
    if (textLen === null) return null;
    at = index + textLen;
  }
  const afterConnector = consumeAny(tokens, at, CONNECTORS);
  const nameAt = afterConnector ?? at;
  // A text word such as "message" only leads a target when a quoted name follows it;
  // otherwise it is part of a bare name ("the error message").
  if (kind === null && tokens[nameAt]?.t !== 'q') return null;
  const name = scanName(tokens, nameAt);
  if (name === null) return null;
  return { target: { name: name.name, kind }, next: name.next };
}

/** Reads one target at `index`: element word then name, name then element word, or a bare/quoted name. */
export function parseTarget(tokens: readonly Token[], start: number): TargetParse | null {
  const index = start + articleLength(tokens, start);
  const leading = parseLeadingElement(tokens, index);
  if (leading !== null) return leading;
  const name = scanName(tokens, index);
  if (name === null) return null;
  let at = name.next;
  let kind: ElementKind | null = null;
  const el = matchElement(tokens, at);
  if (el !== null) {
    kind = el.kind;
    at += el.length;
  } else if (tokens[index]?.t === 'q') {
    const textLen = matchTextKind(tokens, at);
    if (textLen !== null) at += textLen;
  }
  return { target: { name: name.name, kind }, next: at };
}

const PATH_SHAPE = /^\/(?!\/)[A-Za-z0-9\-._~%!$&'()*+,;=:@/?#]*$/;
const MAX_PATH = 500;

/** A single leading-slash path, or null for anything that could leave the approved origin. */
export function pathOfToken(token: Token | undefined): string | null {
  if (token === undefined || token.v.length > MAX_PATH) return null;
  const value = token.v;
  if (value.includes('\\') || value.includes('//')) return null;
  if (!PATH_SHAPE.test(value)) return null;
  if (value.split('/').some((segment) => segment === '..' || segment === '.')) return null;
  return value;
}
