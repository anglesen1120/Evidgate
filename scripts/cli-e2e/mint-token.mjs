// Signs in through the development login and issues one ingest token for the seeded project.
// The secret comes from the environment and only the token is printed, to stdout.

const api = process.env.CE_API_URL;
const project = process.env.CE_PROJECT_ID;
const secret = process.env.EVIDGATE__DEVLOGIN__SECRET;
// The session cookies require HTTPS; the Api trusts this header from 127.0.0.1 only.
const headers = { 'content-type': 'application/json', 'x-forwarded-proto': 'https' };
const scopes = [
  'event:write',
  'artifact:write',
  'run:create',
  'decision:read',
  'suite:plan_read',
  'case:write',
  'suite:write',
];

async function post(path, expected, extraHeaders, body) {
  const response = await fetch(`${api}${path}`, {
    method: 'POST',
    headers: { ...headers, ...extraHeaders },
    body: JSON.stringify(body),
    signal: AbortSignal.timeout(30_000),
  });
  if (response.status !== expected) {
    const problem = (await response.text()).slice(0, 500);
    throw new Error(`POST ${path}: expected ${expected}, observed ${response.status} ${problem}`);
  }
  return response;
}

const login = await post('/v1/dev/session', 204, {}, { secret });
const jar = new Map(
  login.headers.getSetCookie().map((cookie) => {
    const pair = cookie.split(';', 1)[0];
    const at = pair.indexOf('=');
    return [pair.slice(0, at), pair.slice(at + 1)];
  }),
);
const xsrf = jar.get('XSRF-TOKEN');
if (xsrf === undefined) throw new Error('dev login answered without an XSRF-TOKEN cookie');

const created = await post(
  `/v1/projects/${project}/ingest-tokens`,
  201,
  {
    cookie: [...jar].map(([name, value]) => `${name}=${value}`).join('; '),
    // A person's session names the organization; a token carries its own.
    'x-evidgate-org': process.env.CE_ORG_ID,
    'x-xsrf-token': decodeURIComponent(xsrf),
  },
  { name: 'cli-e2e', scopes },
);
const token = (await created.json()).secret;
if (typeof token !== 'string' || token === '') throw new Error('the token response has no secret');
process.stdout.write(token);
