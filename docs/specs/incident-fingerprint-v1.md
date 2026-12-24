# Incident fingerprint, version `fp1`

An incident fingerprint says "this is the same break". It is `sha256:<64 lowercase hex>` of one RFC 8785
JSON document built from columns of the incident row, after masking. The capture computes it from the
values it is about to write and the backfill computes it from the stored columns, so both give the same
hash.

The rules are frozen. Any change to them is a new version (`fp2`), which applies to incidents written
after it; a stored `fp1` value is never rewritten.

## Inputs

`case_id`, `error_class`, `locator_strategy`, `old_locator`, `old_locator_name` (only whether it is
present), `locator_action` and the first line of `error_text`.

Never inputs: the call log, expected and received values, DOM or accessibility text, the run, the attempt,
the case revision and evidence file ids. The engine is not an input either: the test case fixes it, and
retrieval scopes by engine beside the fingerprint.

## Document

| Member | Value |
| --- | --- |
| `fingerprint` | the string `fp1` |
| `case_id` | the case id, lowercase with hyphens |
| `error_class` | as stored |
| `locator_strategy` | as stored, or null |
| `locator_value` | the normalised locator, or null |
| `locator_named` | true when a name was given (`role` with a name, `label`, `text`) |
| `locator_action` | as stored, or null |
| `error_head` | the normalised error head, or null |

## Locator

| Strategy | `locator_value` |
| --- | --- |
| `role` | the ARIA role as written; the accessible name never enters |
| `label`, `text` | null; the value is text a user reads |
| `testid` | the value with dynamic parts replaced |
| `css` | the CSS rules below |
| `xpath` | dynamic parts replaced inside quoted literals only; positions such as `[2]` stay; an unterminated quote leaves the value as written |
| `other` | the value as written |

### Dynamic parts

Each becomes `{n}`, scanning left to right:

1. Generated-id forms: `:rS:`, `«rS»` and `_r_S_` (also with CSS backslash escapes, `R` accepted), where `S`
   is 1 to 16 characters of `0-9a-vA-V`. In the `:…:` and `_r_…_` forms an `S` longer than two characters
   needs a digit, so words such as `:root:` or `_r_desc_` are not ids.
2. A UUID (8-4-4-4-12 hex digits) that no letter or digit touches.
3. A run of ASCII letters and digits that is all hex, at least 8 long and contains a digit.
4. Otherwise every run of ASCII digits. In the error head only, `.` or `,` between digits joins them into
   one number (`1.5s` and `2s` are both `{n}s`).

### CSS

Dynamic parts are replaced in `#id` names, `.class` names and attribute selector values. Attribute
selectors that touch each other (one compound) are sorted by ordinal order of their normalised text. Tags,
combinators, pseudo-classes, attribute names and quoted text outside `[…]` stay as written. The same rules
apply inside the parentheses of a pseudo-class (`:has(#row-4)`, `:not([b][a])`).

In a `#id` or `.class` name and in an attribute value, a CSS hex escape of an ASCII letter or digit (up to 6
hex digits and one following space) is read as that character before the dynamic parts are replaced, so
`#\31 23` is the id `123`. Every other escape stays as written.

A `>>` chain is read part by part. A part starting `id=`, `data-testid=`, `data-test-id=` or `data-test=`
has dynamic parts replaced; `css=` follows these CSS rules; `xpath=`, `//` or `..` follows the XPath rule;
any other `name=` engine stays as written.

A value with an unterminated quote, bracket or parenthesis, or a closing one with no opener, is used as
written. In a `>>` chain, an unterminated quote inside a part whose text is not parsed (such as `text=`) is
that engine's text, so the parts before it are still normalised; in an `xpath=` part it leaves the whole
value as written; `id=` and `data-testid=` parts still have their dynamic parts replaced. Nothing is ever
dropped.

## Error head

Only the first line of `error_text` is read.

- Class `other`: the whole line, dynamic parts replaced, runs of white space collapsed to one space.
- Every other class: only the recognised parts. Leading `…Error: ` prefixes are skipped; then
  `expect(…).matcher(` gives the matcher name, with `not ` before it when negated, and `object.method:`
  gives the call name (`locator.click`, `page.goto`). Anything else gives null.

An empty head is null.

## Nothing to go on

Class `other` with no error head and no locator has `fingerprint_version = 'fp1'` and a null fingerprint:
there is nothing that identifies the break.

## Known limits

- Two buttons with different names, in the same case, with the same action and error class, share a
  fingerprint. The same holds for two `label` or `text` locators. Anything that ranks by fingerprint must
  also compare the stored locator name or value.
- `other` expressions and quoted text outside `[…]` in CSS (`:has-text("…")`, `text=…`) enter as written, so
  a generated id there splits one break into several fingerprints.
- Attribute values and XPath literals lose only their dynamic parts, so translated text there
  (`[aria-label="…"]`) splits one break into one fingerprint per language.
- One or two letters after `r` read as a counter, so short words of that shape (`:run:`, `:ref:`, `_r_up_`,
  and in `«…»` any such word up to 16 letters) become `{n}` and can join two breaks.
- Build hashes in class names that are not hex keep their letters.
- Values that differ only in digits (`step-1`, `step-2`) share a fingerprint; so does a literal `{n}`.

## Storage

`incident.fingerprint` and `incident.fingerprint_version` are written once: with the context, or by the
backfill for an incident captured before them. The database refuses them on insert, refuses them without
a captured context and refuses any later change, for every role. A worker sweep fills captured incidents
that have no version, in batches of at most 500 per organisation, without an audit row per incident.

`fp1` uses no regular expression: each rule is a single linear pass over at most 8192 bytes, so no time
limit can change a result or fail a capture.

## Vectors

`fixtures/incident-fingerprint/v1.json` holds the frozen vectors (input, canonical document, fingerprint),
the pairs that must share a fingerprint and the pairs that must not. The tests read that file.
