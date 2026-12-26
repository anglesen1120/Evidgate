// The synthetic app `generate` explores in the chain proof, served on a loopback port.
//
// Every value a page may leak into an outline carries one marker (`CANARY_MARK`) so the proof
// can search a downloaded outline for it. They sit where an outline could repeat them:
//   input value     the prefilled Display name field
//   hidden input    a CSRF-looking hidden field
//   password field  a prefilled Passphrase field
//   query parameter echoed into a heading of the page the link opens
//   cookie          set on the home page, echoed into a heading of the settings page
//   form label      a label whose text carries a labelled secret
//   typed value     the text the case types, echoed into a heading while it is typed
import { createServer } from 'node:http';

export const CANARY_MARK = 'zq7canary';

export const CANARIES = Object.freeze({
  input_value: `${CANARY_MARK}-input`,
  hidden_input: `${CANARY_MARK}-hidden`,
  password_field: `${CANARY_MARK}-password`,
  query_parameter: `${CANARY_MARK}-query`,
  cookie: `${CANARY_MARK}-cookie`,
  form_label: `${CANARY_MARK}-label`,
  typed_value: `${CANARY_MARK}-typed`,
});

/** The case the proof approves: four steps that each bind on the fixture. */
export const CASE_STEPS = Object.freeze([
  { no: 1, action: 'Open the home page', expected: 'The page shows "Profile settings"' },
  { no: 2, action: 'Click the Settings link', expected: 'The page shows "Settings"' },
  {
    no: 3,
    // Quoted: "display" is a grammar word, so the bare name would not be read.
    action: `Type "${CANARIES.typed_value}" into the "Display name" field`,
    expected: '',
  },
  { no: 4, action: 'Click the Save button', expected: 'The page shows "Saved"' },
]);

const escapeHtml = (text) => text.replace(/[&<>"']/gu, (char) => `&#${char.codePointAt(0)};`);

function cookieValue(header, name) {
  for (const part of (header ?? '').split(';')) {
    const [key, ...rest] = part.trim().split('=');
    if (key === name) return rest.join('=');
  }
  return '';
}

const page = (title, body) =>
  `<!doctype html><html lang="en"><head><title>${title}</title></head><body>${body}</body></html>`;

function home() {
  return page(
    'Profile settings',
    `<h1>Profile settings</h1><a href="/settings?ref=${CANARIES.query_parameter}">Settings</a>`,
  );
}

function settings(url, cookieHeader) {
  const reference = escapeHtml(url.searchParams.get('ref') ?? '');
  const session = escapeHtml(cookieValue(cookieHeader, 'fx_session'));
  return page(
    'Settings',
    `<h1>Settings</h1>
<h2>Reference ${reference}</h2>
<h2>Session ${session}</h2>
<h2 id="preview">Preview</h2>
<form onsubmit="return false">
  <input type="hidden" name="csrf" value="${CANARIES.hidden_input}">
  <label for="name">Display name</label>
  <input id="name" value="${CANARIES.input_value}"
    oninput="document.getElementById('preview').textContent = 'Preview ' + this.value">
  <label for="pass">Passphrase</label>
  <input id="pass" type="password" value="${CANARIES.password_field}">
  <label for="key">API key: ${CANARIES.form_label}</label>
  <input id="key">
  <button type="button"
    onclick="document.getElementById('status').textContent = 'Saved'">Save</button>
  <p id="status" role="status"></p>
</form>`,
  );
}

function answer(request, response) {
  const url = new URL(request.url ?? '/', 'http://fixture.invalid');
  response.setHeader('Content-Type', 'text/html; charset=utf-8');
  response.setHeader('Cache-Control', 'no-store');
  if (url.pathname === '/') {
    response.setHeader('Set-Cookie', `fx_session=${CANARIES.cookie}; Path=/; HttpOnly`);
    response.end(home());
  } else if (url.pathname === '/settings') {
    response.end(settings(url, request.headers.cookie));
  } else {
    response.statusCode = 404;
    response.end(page('Not found', '<h1>Not found</h1>'));
  }
}

/** Starts the fixture on an OS-chosen loopback port; resolves with its origin and a stop call. */
export async function startFixture() {
  const server = createServer(answer);
  await new Promise((resolve, reject) => {
    server.once('error', reject);
    server.listen(0, '127.0.0.1', resolve);
  });
  const { port } = server.address();
  return {
    origin: `http://127.0.0.1:${port}`,
    stop: () => new Promise((resolve) => server.close(resolve)),
  };
}
