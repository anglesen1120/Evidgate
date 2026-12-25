// The programs run inside the containers. They are fixed text: everything a job chose reaches them
// as a positional argument, so none of it is ever read as a command. Only a version is printed.

/** The exit codes the programs use for their own failures. */
export const exitCodes = {
  engineMismatch: 67,
  fetchFailed: 68,
  checkoutFailed: 69,
  commitMismatch: 70,
  directoryMissing: 71,
  lockFileMissing: 72,
  installFailed: 73,
  playwrightMissing: 74,
  playwrightMismatch: 75,
} as const;

/**
 * Arguments: repository address, commit, engine version. One line of input: the basic credential,
 * or empty. The git settings are variables of this shell, so nothing of them stays in the workspace.
 */
export const checkoutScript = `set -eu
found=$(node -e 'try{process.stdout.write(String(JSON.parse(require("fs").readFileSync("/ms-playwright/.docker-info","utf8")).driverVersion))}catch{}')
if [ "$found" != "$3" ]; then printf '%s' "$found"; exit ${String(exitCodes.engineMismatch)}; fi
IFS= read -r credential || credential=
export GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null GIT_TERMINAL_PROMPT=0 GIT_LFS_SKIP_SMUDGE=1
export GIT_CONFIG_KEY_0=protocol.allow GIT_CONFIG_VALUE_0=never
export GIT_CONFIG_KEY_1=protocol.https.allow GIT_CONFIG_VALUE_1=always
export GIT_CONFIG_KEY_2=core.hooksPath GIT_CONFIG_VALUE_2=/dev/null
export GIT_CONFIG_COUNT=3
if [ -n "$credential" ]; then
  export GIT_CONFIG_KEY_3="http.$1.extraHeader" GIT_CONFIG_VALUE_3="Authorization: Basic $credential"
  export GIT_CONFIG_COUNT=4
fi
if [ -n "\${GIT_CA_PEM:-}" ]; then printf '%s' "$GIT_CA_PEM" > /tmp/ca.pem; export GIT_SSL_CAINFO=/tmp/ca.pem; fi
format=sha1
if [ "\${#2}" -eq 64 ]; then format=sha256; fi
git init -q --object-format="$format" /workspace/checkout >/dev/null 2>&1 || exit ${String(exitCodes.checkoutFailed)}
cd /workspace/checkout
git fetch -q --depth=1 --no-tags --no-recurse-submodules --end-of-options "$1" "$2" >/dev/null 2>&1 || exit ${String(exitCodes.fetchFailed)}
git -c advice.detachedHead=false checkout -q --detach FETCH_HEAD >/dev/null 2>&1 || exit ${String(exitCodes.checkoutFailed)}
[ "$(git rev-parse HEAD)" = "$2" ] || exit ${String(exitCodes.commitMismatch)}
`;

/**
 * Arguments: engine version, directory of the tests, then every directory to install. Lifecycle
 * scripts stay off whatever the project's `.npmrc` says.
 */
export const installScript = `set -eu
version=$1
tests=$2
shift 2
if [ -n "\${REGISTRY_CA_PEM:-}" ]; then printf '%s' "$REGISTRY_CA_PEM" > /tmp/ca.pem; export NODE_EXTRA_CA_CERTS=/tmp/ca.pem; fi
for directory in "$@"; do
  cd "/workspace/checkout/$directory" 2>/dev/null || exit ${String(exitCodes.directoryMissing)}
  if [ ! -f package-lock.json ] && [ ! -f npm-shrinkwrap.json ]; then exit ${String(exitCodes.lockFileMissing)}; fi
  npm ci --ignore-scripts --no-audit --no-fund --registry="$REGISTRY_URL" >/dev/null 2>&1 || exit ${String(exitCodes.installFailed)}
done
cd "/workspace/checkout/$tests" 2>/dev/null || exit ${String(exitCodes.directoryMissing)}
found=$(node -e 'try{process.stdout.write(require("module").createRequire(process.cwd()+"/x")("@playwright/test/package.json").version)}catch{}')
[ -n "$found" ] || exit ${String(exitCodes.playwrightMissing)}
if [ "$found" != "$version" ]; then printf '%s' "$found"; exit ${String(exitCodes.playwrightMismatch)}; fi
`;

/**
 * Arguments: the directory of the tests, then the test selectors. One line of input: the job's
 * secrets as a JSON object, which only the test process and its children get. The reporter is added
 * the way \`evidgate run\` adds it.
 */
export const testScript = `import { spawn } from 'node:child_process';
import { writeFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { dirname, join } from 'node:path';
import { createInterface } from 'node:readline';

const lines = createInterface({ input: process.stdin });
const first = await lines[Symbol.asyncIterator]().next();
lines.close();
process.stdin.destroy();
const secrets = JSON.parse(first.value ?? '{}');
const [directory, ...selectors] = process.argv.slice(1);
try {
  process.chdir(directory);
} catch {
  process.exit(${String(exitCodes.playwrightMissing)});
}
let cli;
try {
  cli = join(dirname(createRequire(join(process.cwd(), 'x')).resolve('@playwright/test/package.json')), 'cli.js');
} catch {
  process.exit(${String(exitCodes.playwrightMissing)});
}
const installed = '/opt/evidgate/node_modules/@evidgate';
const reporter = installed + '/playwright-reporter/dist/index.js';
const shim = '/tmp/evidgate-reporter.mjs';
writeFileSync(shim, [
  'import Reporter from ' + JSON.stringify('file://' + reporter) + ';',
      'import { createLocalReporter } from ' + JSON.stringify('file://' + installed + '/cli/dist/run/reporterShim.js') + ';',
      'class JobReporter extends Reporter {',
      '  constructor() {',
      '    const id = process.env.EVIDGATE_PRODUCER_ID;',
      '    super(id === undefined ? {} : { producer_id: id });',
      '  }',
      '}',
      'export default createLocalReporter(JobReporter, ' + JSON.stringify(reporter) + ');',
].join('\\n'));
const child = spawn(process.execPath, [cli, 'test', ...selectors, '--add-reporter=' + shim], {
  stdio: 'ignore',
  env: { ...process.env, ...secrets },
});
for (const name of ['SIGTERM', 'SIGINT']) process.on(name, () => child.kill(name));
child.on('error', () => process.exit(${String(exitCodes.playwrightMissing)}));
// The job's own run must not be read as this script's "no Playwright" code.
child.on('exit', (code) => process.exit(code === ${String(exitCodes.playwrightMissing)} ? 1 : (code ?? 130)));
`;

/** Starts the proxy from its configuration in the variable `SQUID_CONF`, without a mounted file. */
export const proxyScript = `printf '%s' "$SQUID_CONF" > /tmp/squid.conf && exec "$(command -v squid-gnutls || command -v squid)" -N -f /tmp/squid.conf`;
