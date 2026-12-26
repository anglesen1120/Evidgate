'use strict';

// The local `button-size` ESLint plugin: `no-size-override`.
//
// A button gets its height, padding and label size from the shared button (`hlmBtn`, see
// `apps/web/src/app/ui/button/hlm-button.ts`). A template that adds its own height, padding
// or font-size to an `hlmBtn` element makes two buttons in one row differ, so the rule
// refuses every such utility. The rule reads the template AST that @angular-eslint's
// template parser builds, so it covers external `.html` files and inline `template:`
// strings (the processor hands those to the parser as virtual `.html` files).
//
// Checked on an element carrying `hlmBtn` (attribute or `[hlmBtn]` binding):
// - static `class`, and the string literals / object keys of `[class]`, `[ngClass]` and
//   `[attr.class]`, with any variant prefix (`max-md:`, `pointer-coarse:`, `aria-*:`),
//   a leading or trailing `!`, and the arbitrary forms `h-(--x)`, `min-h-[44px]`,
//   `[height:2rem]`;
// - `[class.<utility>]` bindings;
// - static `style`, `[style]`, `[attr.style]` and `[style.<property>]`.
//
// Not refused: colour (`text-muted-foreground`, `text-(--eg-accent)`), alignment
// (`text-start`), `text-nowrap`, and any element that is not an `hlmBtn`. An element with
// a static `size="content"` or `variant="link"` is not a button for this rule (a tree row,
// a chip, a link inside a sentence), so it may carry any of these utilities.

/** CSS properties that size a button. Padding covers every side and logical side. */
const SIZE_PROPERTY_RE =
  /^(?:(?:min-|max-)?(?:height|block-size)|padding(?:-[a-z-]+)?|font-size|line-height)$/u;

/**
 * Tailwind utilities that set one of those properties: height, min/max height, size,
 * block size, every padding side, and leading. `text-` is handled by `TEXT_SIZE_RE`
 * because it also names colours.
 */
const SIZE_UTILITY_RE = /^(?:(?:min-|max-)?h|size|(?:min-|max-)?block|p[xyseltbr]?|leading)-/u;

/**
 * `text-sm`, `text-2xl/7`, `text-[13px]`, `text-[length:var(--x)]`, `text-(length:--x)`.
 * `text-(--x)` and `text-[var(--x)]` are ambiguous (colour is the common case) and pass.
 */
const TEXT_SIZE_RE =
  /^text-(?:(?:xs|sm|base|lg|xl|[2-9]xl)(?:\/.+)?|\[(?:length:.+|\d*\.?\d+(?:px|rem|em|%|vh|vw|ch))\]|\(length:.+\))$/u;

/** `[height:2rem]`: an arbitrary property utility. */
const ARBITRARY_PROPERTY_RE = /^\[([a-z-]+):/u;

/**
 * The child keys of a template expression AST that can hold a class or style string.
 * An allow-list rather than every property: ESLint adds `parent` to visited nodes, and a
 * walk through it would leave the expression.
 */
const EXPRESSION_CHILD_KEYS = [
  'ast',
  'trueExp',
  'falseExp',
  'left',
  'right',
  'expressions',
  'values',
  'exp',
  'expr',
  'expression',
  'receiver',
  'args',
  'elements',
];

/** `BindingType` values of the Angular compiler, as the template parser keeps them. */
const BINDING_PROPERTY = 0;
const BINDING_ATTRIBUTE = 1;
const BINDING_CLASS = 2;
const BINDING_STYLE = 3;

/**
 * The utility of a Tailwind token: what follows the last variant colon that is outside
 * brackets and parentheses.
 *
 * @param {string} token one whitespace-free class token
 * @returns {string}
 */
function withoutVariants(token) {
  let depth = 0;
  let start = 0;
  for (let index = 0; index < token.length; index += 1) {
    const char = token[index];
    if (char === '[' || char === '(') {
      depth += 1;
    } else if (char === ']' || char === ')') {
      depth -= 1;
    } else if (char === ':' && depth === 0) {
      start = index + 1;
    }
  }
  return token.slice(start);
}

/**
 * Whether one class token sets a height, padding or font size on the element itself.
 *
 * @param {string} token a class token, possibly prefixed and/or important
 * @returns {boolean}
 */
function isSizeToken(token) {
  const utility = withoutVariants(token).replace(/^!/u, '').replace(/!$/u, '');
  const arbitrary = ARBITRARY_PROPERTY_RE.exec(utility);
  if (arbitrary) {
    return SIZE_PROPERTY_RE.test(arbitrary[1]);
  }
  return SIZE_UTILITY_RE.test(utility) || TEXT_SIZE_RE.test(utility);
}

/**
 * The size tokens of a class string.
 *
 * @param {string} text space-separated class names
 * @returns {string[]}
 */
function sizeTokens(text) {
  return text
    .split(/\s+/u)
    .filter(Boolean)
    .filter((token) => isSizeToken(token));
}

/** `fontSize` -> `font-size`, so an object-style key matches the CSS property list. */
function kebab(name) {
  return name.replace(/[A-Z]/gu, (char) => `-${char.toLowerCase()}`);
}

/**
 * The size properties declared in a `style` string.
 *
 * @param {string} text `height: 2rem; color: red`
 * @returns {string[]} the offending property names
 */
function sizeDeclarations(text) {
  return text
    .split(';')
    .map((declaration) => declaration.split(':')[0].trim().toLowerCase())
    .filter((property) => SIZE_PROPERTY_RE.test(property));
}

/**
 * Every string a template expression can put into a class or style attribute: string
 * literals, object-literal keys, the static parts of an interpolation and template-literal
 * text.
 *
 * @param {object} root an `ASTWithSource` or any expression node
 * @returns {{ texts: string[], keys: string[] }} literal values and object keys
 */
function collectStrings(root) {
  const texts = [];
  const keys = [];
  const seen = new Set();
  function visit(node) {
    if (!node || typeof node !== 'object' || seen.has(node)) {
      return;
    }
    seen.add(node);
    if (Array.isArray(node)) {
      node.forEach(visit);
      return;
    }
    if (typeof node.value === 'string') {
      texts.push(node.value);
    }
    if (typeof node.text === 'string') {
      texts.push(node.text);
    }
    if (Array.isArray(node.strings)) {
      texts.push(...node.strings.filter((part) => typeof part === 'string'));
    }
    if (Array.isArray(node.keys)) {
      for (const entry of node.keys) {
        if (entry && typeof entry.key === 'string') {
          keys.push(entry.key);
        }
      }
    }
    for (const name of EXPRESSION_CHILD_KEYS) {
      visit(node[name]);
    }
  }
  visit(root);
  return { texts, keys };
}

/** The binding kind of a bound attribute (`[class.x]` -> class, `[style.x]` -> style). */
function bindingKind(input) {
  return input.__originalType ?? input.type;
}

/**
 * What a bound attribute sets, as the offending names, or `[]` when it is no size source.
 *
 * @param {object} input a `BoundAttribute`
 * @returns {string[]}
 */
function offendersOfInput(input) {
  const kind = bindingKind(input);
  if (kind === BINDING_CLASS) {
    return isSizeToken(input.name) ? [input.name] : [];
  }
  if (kind === BINDING_STYLE) {
    return SIZE_PROPERTY_RE.test(kebab(input.name)) ? [input.name] : [];
  }
  const isProperty = kind === BINDING_PROPERTY || kind === BINDING_ATTRIBUTE;
  if (!isProperty || !input.value) {
    return [];
  }
  const { texts, keys } = collectStrings(input.value);
  if (input.name === 'class' || input.name === 'ngClass') {
    return [...texts, ...keys].flatMap(sizeTokens);
  }
  if (input.name === 'style') {
    return [
      ...texts.flatMap(sizeDeclarations),
      ...keys.map((key) => kebab(key)).filter((key) => SIZE_PROPERTY_RE.test(key)),
    ];
  }
  return [];
}

/**
 * What a static attribute sets, as the offending names.
 *
 * @param {object} attribute a `TextAttribute`
 * @returns {string[]}
 */
function offendersOfAttribute(attribute) {
  if (attribute.name === 'class') {
    return sizeTokens(attribute.value);
  }
  if (attribute.name === 'style') {
    return sizeDeclarations(attribute.value);
  }
  return [];
}

/** Whether the element is an `hlmBtn` host. */
function isHlmButton(node) {
  return (
    node.attributes.some((attribute) => attribute.name === 'hlmBtn') ||
    node.inputs.some((input) => input.name === 'hlmBtn')
  );
}

/**
 * `size="content"` and `variant="link"` mark an `hlmBtn` that is not a button for this rule:
 * only a static value counts, a bound one could be anything.
 */
function isNotAButton(node) {
  return node.attributes.some(
    (attribute) =>
      (attribute.name === 'size' && attribute.value === 'content') ||
      (attribute.name === 'variant' && attribute.value === 'link'),
  );
}

const noSizeOverride = {
  meta: {
    type: 'problem',
    docs: {
      description:
        'Disallows a height, padding or font-size utility on an element that carries hlmBtn.',
    },
    schema: [],
    messages: {
      sizeOverride:
        "'{{found}}' sets the size of an hlmBtn: the shared button owns height, padding and label size. " +
        'Remove it and use the shared button size (`size` default or icon); ' +
        'a non-button element sized by its content takes size="content".',
    },
  },
  create(context) {
    const services = context.sourceCode.parserServices;
    function report(node, offenders) {
      if (offenders.length === 0) {
        return;
      }
      context.report({
        loc: services.convertNodeSourceSpanToLoc(node.sourceSpan),
        messageId: 'sizeOverride',
        data: { found: offenders.join(' ') },
      });
    }
    return {
      Element(node) {
        if (!isHlmButton(node) || isNotAButton(node)) {
          return;
        }
        for (const attribute of node.attributes) {
          report(attribute, offendersOfAttribute(attribute));
        }
        for (const input of node.inputs) {
          report(input, offendersOfInput(input));
        }
      },
    };
  },
};

module.exports = {
  rules: {
    'no-size-override': noSizeOverride,
  },
};
