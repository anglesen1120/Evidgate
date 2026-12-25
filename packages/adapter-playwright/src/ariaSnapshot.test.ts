// The conversion of Playwright's `error-context.md` into the `a11y_snapshot` document: what is
// read, what is refused, what is masked or dropped, and where a long page is cut.
import { canonicalizeJson, redact, redacted } from '@evidgate/cli/shared';
import { describe, expect, it } from 'vitest';

import { MASK_BUDGET_MS } from './ariaNameMask.js';
import { MAX_DOCUMENT_BYTES, pageOutlineDocument, type SnapshotTools } from './ariaSnapshot.js';

const tools: SnapshotTools = { redact, canonicalize: canonicalizeJson, mask: redacted };

interface Node {
  depth: number;
  role: string;
  name?: string;
  [state: string]: unknown;
}
interface Document {
  schema_version: number;
  scope: string;
  truncated: boolean;
  nodes: Node[];
}

const TEST_SOURCE = '\n\n# Test source\n\n```ts\n  await page.goto("/");\n```';

function markdown(yaml: string, tail = TEST_SOURCE): string {
  return `# Error details\n\n# Page snapshot\n\n\`\`\`yaml\n${yaml}\n\`\`\`${tail}`;
}

function convertText(
  text: string,
  errors: readonly string[] = [],
  using: SnapshotTools = tools,
): Document | undefined {
  const document = pageOutlineDocument(text, errors, using);
  return document === undefined ? undefined : (JSON.parse(document) as Document);
}

function convert(yaml: string): Document {
  const document = convertText(markdown(yaml));
  if (document === undefined) throw new Error('the outline was refused');
  return document;
}

function names(yaml: string): (string | undefined)[] {
  return convert(yaml).nodes.map((node) => node.name);
}

describe('page outline reading', () => {
  it('keeps_roles_depth_and_the_listed_states_and_ignores_every_other_attribute', () => {
    const document = convert(
      [
        '- main [ref=e1]:',
        '  - heading "Title" [level=2] [active] [ref=e2] [cursor=pointer]',
        '  - checkbox "A" [checked]',
        '  - checkbox "B" [checked=mixed] [disabled] [required]',
        '  - button "C" [expanded] [selected] [pressed=mixed] [box=1,2,3,4]',
        '  - button "D" [pressed]',
        '  - heading "E" [level=101] [invalid=spelling]',
        '  - sectionfooter "F"',
      ].join('\n'),
    );

    expect(document.truncated).toBe(false);
    expect(document.nodes).toEqual([
      { depth: 0, role: 'main' },
      { depth: 1, level: 2, name: 'Title', role: 'heading' },
      { checked: true, depth: 1, name: 'A', role: 'checkbox' },
      { checked: 'mixed', depth: 1, disabled: true, name: 'B', role: 'checkbox' },
      { depth: 1, expanded: true, name: 'C', pressed: 'mixed', role: 'button', selected: true },
      { depth: 1, name: 'D', pressed: true, role: 'button' },
      { depth: 1, name: 'E', role: 'heading' },
      { depth: 1, name: 'F', role: 'other' },
    ]);
  });

  it('writes_canonical_bytes', () => {
    const document = pageOutlineDocument(markdown('- button "x"'), [], tools);

    expect(document).toBe(
      '{"nodes":[{"depth":0,"name":"x","role":"button"}],"schema_version":1,"scope":"page_at_end","truncated":false}',
    );
  });

  it('decodes_quoted_keys_names_and_values', () => {
    const document = convert(
      [
        '- \'button "a: b" [disabled]\'',
        "- 'link \"it''s here\"':",
        '  - /url: /next',
        '- button "say \\"hi\\""',
        '- textbox "Note": "line one\\nline two\\x07"',
        '- paragraph: plain text',
        '- text: more text',
      ].join('\n'),
    );

    expect(document.nodes.map((node) => node.name)).toEqual([
      'a: b',
      "it's here",
      'say "hi"',
      'Note',
      undefined,
    ]);
  });

  it('drops_a_name_that_repeats_a_name_typed_inside_a_text_field', () => {
    const document = convert(
      ['- textbox "Body":', '  - link "Quarterly Falcon"', '- button "Open Quarterly Falcon"'].join(
        '\n',
      ),
    );

    expect(document.nodes).toEqual([
      { depth: 0, name: 'Body', role: 'textbox' },
      { depth: 0, role: 'button' },
    ]);
  });

  it('reads_only_the_last_block_of_the_markdown', () => {
    const planted = '\n\n# Page snapshot\n\n```yaml\n- button "planted"\n```\n';

    const document = convertText(planted + markdown('- button "real"'));

    expect(document?.nodes).toEqual([{ depth: 0, name: 'real', role: 'button' }]);
  });

  it.each([
    ['no block at all', '# Error details\n\n```\nboom\n```'],
    ['a title inside another line', 'see # Page snapshot\n\n```yaml\n- button\n```'],
    ['a title without its fence', '# Page snapshot\n\n- button "x"\n'],
    ['an unclosed fence', '# Page snapshot\n\n```yaml\n- button "x"\n'],
    ['other text after the fence', markdown('- button "x"', '\n\nmore')],
    ['an empty outline', markdown('')],
  ])('sends_nothing_for_%s', (_label, text) => {
    expect(convertText(text)).toBeUndefined();
  });

  it('accepts_a_block_that_ends_the_file', () => {
    expect(convertText(markdown('- button "x"', ''))?.nodes).toHaveLength(1);
  });

  it.each([
    ['a line that is no list item', 'button "x"'],
    ['an odd indent', '- main:\n - button'],
    ['a level nobody opened', '- main\n  - button'],
    ['an unknown property', '- link "x":\n  - /title: y'],
    ['an unterminated name', '- button "x'],
    ['an unterminated quoted key', '- \'button "x"'],
    ['an unknown escape', '- textbox "t": "\\q"'],
    ['a half quoted value', '- textbox "t": "abc'],
    ['trailing junk after a key', '- button "x" y'],
    ['an empty value', '- textbox "t": '],
    ['an upper case role', '- Button "x"'],
  ])('sends_nothing_for_%s', (_label, yaml) => {
    expect(convertText(markdown(yaml))).toBeUndefined();
  });
});

describe('page outline masking', () => {
  it('never_sends_a_field_value_or_anything_below_a_field', () => {
    const document = pageOutlineDocument(
      markdown(
        [
          '- textbox "Email": someone-typed-value',
          '- searchbox "Find":',
          '  - text: typed-inside',
          '  - group "Deeper label":',
          '    - paragraph: deeper-value',
          '- slider "Volume": "74"',
          '- paragraph: page prose',
          '- link "Docs":',
          '  - /url: https://example.test/secret-path',
          '  - text: link prose',
        ].join('\n'),
      ),
      [],
      tools,
    );

    for (const hidden of ['typed-value', 'typed-inside', 'deeper-value', 'prose', 'secret-path']) {
      expect(document).not.toContain(hidden);
    }
  });

  it('drops_any_name_that_repeats_a_dropped_value_from_anywhere_on_the_page', () => {
    const yaml = [
      '- button "Show hunter-two-value"',
      '- textbox "Copy of  typed   words"',
      '- textbox "Password": hunter-two-value',
      '- searchbox:',
      '  - text: typed words',
      '- combobox "Country":',
      '  - option "Vietnam" [selected]',
      '  - option "Germany"',
      '- heading "Orders from Vietnam"',
      '- heading "Orders from Germany"',
    ].join('\n');

    expect(names(yaml)).toEqual([
      undefined,
      undefined,
      'Password',
      undefined,
      'Country',
      // The options sit below the combobox, so they are not sent at all.
      undefined,
      'Orders from Germany',
    ]);
  });

  it('drops_a_name_that_echoes_a_dropped_value_in_another_case', () => {
    const yaml = [
      '- textbox "Password": hunter-two-value',
      '- button "Hint HUNTER-TWO-VALUE"',
      '- heading "Hunter-two-value"',
    ].join('\n');

    expect(names(yaml)).toEqual(['Password', undefined, undefined]);
  });

  it('matches_another_case_only_as_whole_words', () => {
    const yaml = [
      '- combobox "Filter":',
      '  - option "All" [selected]',
      '- button "Install"',
      '- button "Show ALL"',
    ].join('\n');

    expect(names(yaml)).toEqual(['Filter', 'Install', undefined]);
  });

  it('drops_a_long_value_echoed_in_another_case_inside_a_word', () => {
    const yaml = ['- textbox "Name": alice smith', '- button "ASAlice Smith"'].join('\n');

    expect(names(yaml)).toEqual(['Name', undefined]);
  });

  it('masks_a_token_that_follows_a_label_without_a_space', () => {
    // Assembled at run time so that no token-shaped literal is stored.
    const token = ['gh', 'p_', 'A1b2C3d4E5f6G7h8I9j0K1l2M3n4O5p6Q7r8'].join('');
    const [name] = names(`- link "Key:${token}"`);

    expect(name).not.toContain(token.slice(4));
  });

  it('keeps_names_that_only_share_a_value_shorter_than_three_characters', () => {
    expect(names('- textbox "Qty": "12"\n- button "Buy 12"')).toEqual(['Qty', 'Buy 12']);
  });

  it('drops_the_content_name_of_a_row_or_button_that_holds_a_field', () => {
    const document = convert(
      [
        '- table "Basket":',
        '  - row "Apples x":',
        '    - cell "x":',
        '      - generic:',
        '        - spinbutton "Count"',
        '  - row "Pears":',
        '    - cell "Pears"',
      ].join('\n'),
    );

    expect(document.nodes.map((node) => node.name)).toEqual([
      'Basket',
      undefined,
      undefined,
      undefined,
      'Count',
      'Pears',
      'Pears',
    ]);
  });

  it.each([
    ['an e-mail address', 'Mail jane.doe@example.test now', 'Mail [REDACTED] now'],
    ['a card number', 'Card 4111 1111 1111 1111', 'Card [REDACTED]'],
    ['a dashed number', 'Ref 12-34-56', 'Ref [REDACTED]'],
    ['a labelled password', 'Your password: open sesame', 'Your password: [REDACTED]'],
    ['a labelled api key', 'api_key = abc', 'api_key = [REDACTED]'],
    ['a Vietnamese label', 'Mật khẩu: mo cua ra', 'Mật khẩu: [REDACTED]'],
    ['a bearer token', 'Use Bearer abc.def-ghi', 'Use [REDACTED]'],
    ['a short number', 'Order 12345', 'Order 12345'],
  ])('masks_%s', (_label, raw, expected) => {
    expect(names(`- button ${JSON.stringify(raw)}`)).toEqual([expected]);
  });

  it('masks_the_known_secret_shapes', () => {
    // Assembled at run time so that no token-shaped literal is stored.
    const planted = [
      ['gh', 'p_', 'A1b2C3d4E5f6G7h8I9j0K1l2M3n4O5p6Q7r8'].join(''),
      ['AKIA', 'IOSFODNN7', 'EXAMPLE'].join(''),
      ['eyJhbGciOiJIUzI1NiJ9', 'eyJzdWIiOiJzeW50aGV0aWMifQ', 'c2lnbmF0dXJl'].join('.'),
      ['-----BEGIN ', 'PRIVATE KEY----- MIIBsynthetic'].join(''),
      ['https://user', ':pw-synthetic@example.test/x'].join(''),
    ];

    const document = pageOutlineDocument(
      markdown(planted.map((text) => `- button ${JSON.stringify(`Key ${text}`)}`).join('\n')),
      [],
      tools,
    );

    for (const secret of ['A1b2C3d4', 'IOSFODNN7', 'eyJzdWIi', 'MIIBsynthetic', 'pw-synthetic']) {
      expect(document).not.toContain(secret);
    }
  });

  it('cuts_a_name_to_200_code_points_without_splitting_a_pair', () => {
    const [name] = names(`- button "${'a '.repeat(99)}b😀😀😀"`);

    expect([...(name ?? '')]).toHaveLength(200);
    expect(name?.endsWith('b😀')).toBe(true);
  });

  it('sends_well_formed_text_without_control_characters', () => {
    expect(names('- button "a\\ud800b\\u0000c"')).toEqual(['a\ufffdb c']);
  });

  it('drops_the_remaining_names_once_the_time_budget_is_spent', () => {
    let time = 0;
    const slow: SnapshotTools = {
      ...tools,
      now: () => time,
      redact: (text) => {
        time += MASK_BUDGET_MS + 1;
        return text;
      },
    };

    const document = convertText(markdown('- button "one"\n- button "two"'), [], slow);

    expect(document?.nodes).toEqual([
      { depth: 0, name: 'one', role: 'button' },
      { depth: 0, role: 'button' },
    ]);
  });
});

describe('page outline caps', () => {
  it('keeps_5000_nodes_whole_and_cuts_the_5001st', () => {
    const buttons = (count: number): string => Array(count).fill('- button').join('\n');

    expect(convert(buttons(5000))).toMatchObject({ truncated: false });
    const cut = convert(buttons(5001));
    expect(cut.truncated).toBe(true);
    expect(cut.nodes).toHaveLength(5000);
  });

  it('cuts_at_the_first_node_deeper_than_1000', () => {
    const chain = (length: number): string =>
      Array.from({ length }, (_, depth) => `${'  '.repeat(depth)}- generic:`).join('\n');

    expect(convert(chain(1001))).toMatchObject({ truncated: false });
    const cut = convert(chain(1002));
    expect(cut.truncated).toBe(true);
    expect(cut.nodes.at(-1)?.depth).toBe(1000);
  });

  it('fills_the_byte_cap_exactly_and_cuts_the_node_that_passes_it', () => {
    const empty = canonicalizeJson({
      nodes: [],
      schema_version: 1,
      scope: 'page_at_end',
      truncated: false,
    }).length;
    const frame = canonicalizeJson({ depth: 0, name: '', role: 'button' }).length;
    const each = 150;
    const whole = Math.floor((MAX_DOCUMENT_BYTES - empty - frame - 1) / (frame + each + 1));
    const last = MAX_DOCUMENT_BYTES - empty - frame - whole * (frame + each + 1);
    const nameOf = (length: number): string => `${'ab '.repeat(70).slice(0, length - 1)}z`;
    const page = (lastLength: number): string =>
      [...Array<string>(whole).fill(nameOf(each)), nameOf(lastLength)]
        .map((name) => `- button "${name}"`)
        .join('\n');

    const full = pageOutlineDocument(markdown(page(last)), [], tools) ?? '';
    const over = pageOutlineDocument(markdown(page(last + 1)), [], tools) ?? '';

    expect(Buffer.byteLength(full)).toBe(MAX_DOCUMENT_BYTES);
    expect(full).toContain('"truncated":false');
    expect(over).toContain('"truncated":true');
    expect(Buffer.byteLength(over)).toBeLessThan(MAX_DOCUMENT_BYTES);
    expect((JSON.parse(over) as Document).nodes).toHaveLength(whole);
  });
});
