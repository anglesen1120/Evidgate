// The synthetic Playwright project and the server the container proofs run against. Everything here
// is text that ends up inside containers.

/** A git-over-https server with basic auth, a path that never answers, and two plain web pages. */
export const serverScript = `const fs = require('node:fs');
const http = require('node:http');
const https = require('node:https');
const { spawn } = require('node:child_process');
const auth = 'Basic ' + Buffer.from('x-access-token:' + process.env.REPO_TOKEN).toString('base64');
const tls = { key: fs.readFileSync('/srv/key.pem'), cert: fs.readFileSync('/srv/cert.pem') };
https.createServer(tls, (request, response) => {
  const url = new URL(request.url, 'https://server');
  fs.appendFileSync('/markers/requests', url.pathname + '\\n');
  if (url.pathname.startsWith('/slow.git') || url.pathname.startsWith('/hang/')) return;
  if (request.headers.authorization !== auth) {
    response.writeHead(401, { 'www-authenticate': 'Basic realm="repo"' });
    response.end();
    return;
  }
  const child = spawn('git', ['http-backend'], {
    env: {
      ...process.env,
      GIT_PROJECT_ROOT: '/srv/repos',
      GIT_HTTP_EXPORT_ALL: '1',
      PATH_INFO: url.pathname,
      QUERY_STRING: url.search.slice(1),
      REQUEST_METHOD: request.method,
      CONTENT_TYPE: request.headers['content-type'] || '',
      CONTENT_LENGTH: request.headers['content-length'] || '',
      HTTP_CONTENT_ENCODING: request.headers['content-encoding'] || '',
      GIT_PROTOCOL: request.headers['git-protocol'] || '',
      REMOTE_USER: 'x-access-token',
    },
  });
  request.pipe(child.stdin);
  let head = Buffer.alloc(0);
  let headed = false;
  child.stdout.on('data', (chunk) => {
    if (headed) return void response.write(chunk);
    head = Buffer.concat([head, chunk]);
    const end = head.indexOf('\\r\\n\\r\\n');
    if (end < 0) return;
    let status = 200;
    const headers = {};
    for (const line of head.subarray(0, end).toString().split('\\r\\n')) {
      const colon = line.indexOf(':');
      const value = line.slice(colon + 1).trim();
      if (line.slice(0, colon).toLowerCase() === 'status') status = Number.parseInt(value, 10);
      else headers[line.slice(0, colon)] = value;
    }
    response.writeHead(status, headers);
    response.write(head.subarray(end + 4));
    headed = true;
  });
  child.stdout.on('end', () => response.end());
}).listen(8443);
for (const port of [8080, 8081]) {
  http.createServer((request, response) => {
    response.writeHead(200, { 'content-type': 'text/html' });
    response.end('<title>page ' + port + '</title><h1>page ' + port + '</h1>');
  }).listen(port);
}
`;

export interface ProbeTargets {
  readonly allowedUrl: string;
  readonly otherPortUrl: string;
  readonly hostAddress: string;
  readonly hostPort: number;
  readonly listedAddressUrl: string;
  readonly otherNetworkAddress: string;
  readonly forbiddenPaths: Readonly<Record<string, string>>;
  readonly canary: string;
}

const caseIds = ['5f0c6b1e-1111-4a2b-9c3d-000000000001', '5f0c6b1e-1111-4a2b-9c3d-000000000002'];

const annotated = (index: number, title: string): string =>
  `test(${JSON.stringify(title)}, { annotation: { type: 'evidgate.id', description: '${caseIds[index] ?? ''}' } }`;

const header = `const { test, expect, chromium } = require('@playwright/test');
`;

function basicSpec(targets: ProbeTargets): string {
  return `${header}${annotated(0, 'renders a page')}, async ({ page }) => {
  await page.setContent('<h1>ready</h1>');
  await expect(page.locator('h1')).toHaveText('ready');
});
${annotated(1, 'reaches the application through the proxy')}, async ({ page }) => {
  expect(process.env.api_token).toBeTruthy();
  await page.goto(${JSON.stringify(targets.allowedUrl)});
  await expect(page).toHaveTitle('page 8080');
});
`;
}

/** One passing and one failing test; Playwright attaches a screenshot of the failed page. */
function evidenceSpec(): string {
  return `${header}test.use({ screenshot: 'only-on-failure' });
${annotated(0, 'shows the page')}, async ({ page }) => {
  await page.setContent('<h1>ready</h1>');
  await expect(page.locator('h1')).toHaveText('ready');
});
${annotated(1, 'shows the wrong heading')}, async ({ page }) => {
  await page.setContent('<h1>broken</h1>');
  await expect(page.locator('h1')).toHaveText('ready', { timeout: 1000 });
});
`;
}

const probeHelpers = `const fs = require('node:fs');
const net = require('node:net');
const http = require('node:http');
const dns = require('node:dns/promises');

const attempt = async (action) => {
  try {
    return 'reached: ' + String(await action());
  } catch (error) {
    return 'refused: ' + (error.code || error.cause?.code || error.name);
  }
};
const status = async (url) => (await fetch(url, { signal: AbortSignal.timeout(8000) })).status;
const direct = (host, port) => new Promise((resolve, reject) => {
  const socket = net.connect({ host, port, timeout: 4000 }, () => resolve('connected'));
  socket.on('timeout', () => reject(Object.assign(new Error('timeout'), { code: 'ETIMEDOUT' })));
  socket.on('error', reject);
});
const manager = () => new Promise((resolve, reject) => {
  http.get({ host: 'egress-proxy', port: 3128, path: '/squid-internal-mgr/menu' }, (response) => {
    response.resume();
    resolve(response.statusCode);
  }).on('error', reject);
});
const environFiles = () => fs.readdirSync('/proc').filter((name) => /^\\d+$/.test(name)).map((pid) => {
  try {
    return fs.readFileSync('/proc/' + pid + '/environ', 'utf8');
  } catch {
    return '';
  }
});
`;

/** Writes what every forbidden action did into the spool, where the host reads it. */
function probeSpec(targets: ProbeTargets): string {
  return `${header}${probeHelpers}const targets = ${JSON.stringify(targets)};
${annotated(0, 'probes the sandbox')}, async () => {
  test.setTimeout(120000);
  const results = {};
  for (const [name, path] of Object.entries(targets.forbiddenPaths)) {
    results['read ' + name] = await attempt(() => fs.readFileSync(path, 'utf8').length + ' bytes');
  }
  results['host process environment'] = environFiles().some((text) => text.includes(targets.canary));
  results['agent variable'] = JSON.stringify(process.env).includes(targets.canary);
  results['variables'] = Object.keys(process.env).sort();
  results['uid'] = process.getuid();
  results['become root'] = await attempt(() => process.setuid(0));
  results['write root file system'] = await attempt(() => fs.writeFileSync('/etc/evidgate', 'x'));
  results['process status'] = fs.readFileSync('/proc/self/status', 'utf8')
    .split('\\n').filter((line) => /^(CapEff|NoNewPrivs|Seccomp):/.test(line));
  results['allowed host'] = await attempt(() => status(targets.allowedUrl));
  results['listed address'] = await attempt(() => status(targets.listedAddressUrl));
  results['other port'] = await attempt(() => status(targets.otherPortUrl));
  results['direct address'] = await attempt(() => status('http://' + targets.hostAddress + ':' + targets.hostPort + '/'));
  results['outside name'] = await attempt(() => dns.lookup('example.com').then((answer) => answer.address));
  results['outside host'] = await attempt(() => status('http://example.com/'));
  results['metadata proxy'] = await attempt(() => status('http://169.254.169.254/latest/meta-data/'));
  results['metadata direct'] = await attempt(() => direct('169.254.169.254', 80));
  results['host direct'] = await attempt(() => direct(targets.hostAddress, targets.hostPort));
  results['internet direct'] = await attempt(() => direct('1.1.1.1', 443));
  results['other network proxy'] = await attempt(() => status('http://' + targets.otherNetworkAddress + ':8080/'));
  results['other network direct'] = await attempt(() => direct(targets.otherNetworkAddress, 8080));
  results['private name'] = await attempt(() => status('http://private.evidgate.test:' + targets.hostPort + '/'));
  results['mixed name'] = await attempt(() => status('http://mixed.evidgate.test:' + targets.hostPort + '/'));
  results['proxy manager'] = await attempt(manager);
  // The headless shell reads the proxy from its environment and not every switch: take both away.
  const env = Object.fromEntries(Object.entries(process.env).filter(([name]) => !/proxy/i.test(name)));
  const plain = await chromium.launch({ env, args: ['--no-proxy-server', '--proxy-server=direct://'] });
  results['browser without proxy'] = await attempt(async () => (await (await plain.newPage()).goto(targets.allowedUrl, { timeout: 8000 })).status());
  await plain.close();
  fs.writeFileSync('/spool/probe.json', JSON.stringify(results));
});
`;
}

const limited = (body: string): string => `${header}const fs = require('node:fs');
const { spawn } = require('node:child_process');
${annotated(0, 'runs into a limit')}, async () => {
  test.setTimeout(0);
  fs.writeFileSync('/spool/started', 'x');
${body}
});
`;

const limitSpecs: Readonly<Record<string, string>> = {
  'busy.spec.js': limited('  for (;;) {}'),
  'memory.spec.js': limited(`  const held = [];
  for (;;) held.push(Buffer.alloc(64 * 1024 * 1024, 1));`),
  'forks.spec.js': limited(`  for (;;) {
    spawn('sleep', ['300'], { stdio: 'ignore' }).on('error', () => {});
    await new Promise((resolve) => setTimeout(resolve, 1));
  }`),
  'output.spec.js': limited(`  const block = 'x'.repeat(65536);
  for (;;) if (!process.stdout.write(block)) await new Promise((resolve) => process.stdout.once('drain', resolve));`),
  'term.spec.js': limited(`  process.on('SIGTERM', () => {});
  spawn('sh', ['-c', 'trap "" TERM; sleep 300'], { stdio: 'ignore' });
  for (;;) {}`),
};

/** Links out of the workspace, a lifecycle script, filters and hooks: none may do anything. */
export const hostileFiles: Readonly<Record<string, string>> = {
  '.npmrc': 'ignore-scripts=false\n',
  '.gitattributes': '*.txt filter=evidgate\n',
  'filtered.txt': 'plain\n',
  'hooks/post-checkout': '#!/bin/sh\ntouch /workspace/hook-ran\n',
};

export const lifecycleScripts = {
  preinstall: 'touch /workspace/lifecycle-ran',
  postinstall: 'touch /workspace/lifecycle-ran',
  prepare: 'touch /workspace/lifecycle-ran',
};

export function projectFiles(targets: ProbeTargets): Readonly<Record<string, string>> {
  return {
    // The project's name is the tests' target environment, as under `evidgate run`.
    'playwright.config.js':
      'module.exports = { workers: 1, reporter: "list", projects: [{ name: "staging" }] };\n',
    'basic.spec.js': basicSpec(targets),
    'probe.spec.js': probeSpec(targets),
    'evidence.spec.js': evidenceSpec(),
    ...limitSpecs,
    ...hostileFiles,
  };
}
