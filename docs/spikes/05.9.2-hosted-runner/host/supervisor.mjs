// One job, start to end, inside its own container: network, disks, filter, VMM, wall clock,
// results out, and death of the VMM when the worker stops sending heartbeats.
import { execFileSync, spawn, spawnSync } from 'node:child_process';
import { createWriteStream, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { controlSinks, droppedPackets, setUpNetwork } from './network.mjs';
import { extractResults } from './results.mjs';
import { ADDRESSES, DECLARED, GATEWAY4, GATEWAY6, PROXY_PORT, RESOLVER } from './topology.mjs';
import { processState, startVmm, threadStates, usage, VMM_UID } from './vmm.mjs';

const FILTER_UID = 2001;
const RESULTS_UID = 2002;
const HEARTBEAT_MS = 5000;
const CONSOLE_BYTES = 1024 * 1024;
const LINE_BYTES = 4096;
const SCRATCH = '1G';
const RESULTS = '64M';
const RESULTS_BYTES = 64 * 1024 * 1024;
const JOB_CHARS = 16 * 1024 * 1024;

const options = JSON.parse(process.argv[2]);
// Exits 0 if a sink outside the guest's allowance answers.
const REACH = `const s = require("node:net").connect({ host: "${ADDRESSES.forbidden4}", port: 443, timeout: 1000 }); s.on("connect", () => process.exit(0)); s.on("timeout", () => process.exit(1)); s.on("error", () => process.exit(1));`;
const report = (entry) => console.log(`host: ${JSON.stringify(entry)}`);
const now = () => Number(process.hrtime.bigint() / 1_000_000n);
const run = (command, args) => execFileSync(command, args).toString();

/** The worker sends the job as base64 lines ending in END, so it leaves no file on the machine. */
function readJob() {
  return new Promise((resolve, reject) => {
    let text = '';
    const onData = (data) => {
      text += data;
      const end = text.indexOf('\nEND\n');
      if (end < 0 && text.length <= JOB_CHARS) return;
      process.stdin.off('data', onData);
      if (end < 0) reject(new Error('job too large'));
      else resolve(Buffer.from(text.slice(0, end), 'base64'));
    };
    process.stdin.setEncoding('latin1');
    process.stdin.on('data', onData);
    process.stdin.once('end', () => reject(new Error('worker lost before the job arrived')));
  });
}

function prepareDisks(job) {
  mkdirSync('/run/job', { recursive: true });
  writeFileSync('/run/job/job.tar', job, { mode: 0o644 });
  run('truncate', ['-s', SCRATCH, '/run/job/scratch.img']);
  run('mkfs.ext4', ['-q', '-F', '/run/job/scratch.img']);
  run('truncate', ['-s', RESULTS, '/run/job/results.img']);
  run('chown', [String(VMM_UID), '/run/job/scratch.img', '/run/job/results.img']);
  return [
    { path: '/run/job/scratch.img', readOnly: false },
    { path: '/run/job/job.tar', readOnly: true },
    { path: '/run/job/results.img', readOnly: false },
  ];
}

/** Starts a helper whose output is kept line by line in /out. */
function helper(name, command, args) {
  const child = spawn(command, args, { stdio: ['ignore', 'pipe', 'inherit'] });
  child.stdout.pipe(createWriteStream(`/out/${name}.jsonl`));
  return child;
}

async function startHelpers() {
  run('openssl', [
    ...['req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-days', '1'],
    ...['-subj', '/CN=allowed.test', '-keyout', '/run/job/key.pem', '-out', '/run/job/cert.pem'],
  ]);
  const fixtures = helper('sinks', 'node', [
    '/harness/fixtures.mjs',
    '/run/job/cert.pem',
    '/run/job/key.pem',
  ]);
  await new Promise((ready) => {
    fixtures.stdout.on('data', (data) => data.includes('"ready"') && ready());
  });
  const config = {
    listen: [GATEWAY4, GATEWAY6],
    port: PROXY_PORT,
    origins: DECLARED,
    platform: [ADDRESSES.platform4, ADDRESSES.platform6],
    resolver: RESOLVER,
  };
  const filter = helper('filter', 'setpriv', [
    `--reuid=${FILTER_UID}`,
    `--regid=${FILTER_UID}`,
    '--clear-groups',
    '--bounding-set=-all',
    '--no-new-privs',
    '--',
    'node',
    '/harness/filter.mjs',
    JSON.stringify(config),
  ]);
  return [fixtures, filter];
}

/** Writes at most CONSOLE_BYTES of a stream to a file and counts all of it. */
function keepBounded(stream, path) {
  const log = createWriteStream(path);
  const stats = { total: 0, kept: 0 };
  stream.on('data', (data) => {
    stats.total += data.length;
    if (stats.kept < CONSOLE_BYTES) {
      const part = data.subarray(0, CONSOLE_BYTES - stats.kept);
      stats.kept += part.length;
      log.write(part);
    }
  });
  return stats;
}

/** Keeps a bounded copy of the guest console and calls `onLine` for each line. */
function readConsole(stream, onLine) {
  const stats = keepBounded(stream, '/out/console.log');
  let pending = '';
  stream.on('data', (data) => {
    const lines = (pending + data.toString('latin1')).split('\n');
    pending = lines.pop().slice(0, LINE_BYTES);
    for (const line of lines) onLine(line.trimEnd());
  });
  return () => ({ consoleBytes: stats.total, consoleKept: stats.kept });
}

/** Runs the VMM under the wall clock and the worker's heartbeat, until it has ended. */
async function superviseVmm(disks) {
  const marks = {};
  const started = now();
  const vmm = startVmm(options.vmm, disks, options.guestSeconds);
  let reason = 'guest-exit';
  const stop = (why) => {
    reason = why;
    vmm.kill('SIGKILL');
  };
  let peak = { peakKib: 0, cpuSeconds: 0 };
  const sampler = setInterval(() => (peak = sample(vmm.pid, peak)), 50);
  let guestLines = 0;
  const consoleStats = readConsole(vmm.stdout, (line) => {
    const mark = /^::(ready|test-end|done|results-truncated)/.exec(line)?.[1];
    if (mark && marks[mark] === undefined) {
      marks[mark] = now() - started;
      if (mark === 'ready' && options.state) printState(vmm.pid);
    }
    if (guestLines < 400 && /^(::|PROBE|SEE|LIMIT)/.test(line)) {
      guestLines += 1;
      console.log(`guest: ${line.slice(0, 400)}`);
    }
  });
  keepBounded(vmm.stderr, '/out/vmm.stderr');
  report({ vmmPid: vmm.pid, netns: run('readlink', ['/proc/self/ns/net']).trim() });

  const wall = setTimeout(() => stop('wall-clock'), options.wallMs);
  let lastBeat = now();
  process.stdin.on('data', () => (lastBeat = now()));
  process.stdin.on('end', () => stop('worker-lost'));
  // After a stall of this process the timer fires before the waiting beats are read, so it looks
  // again once they have been.
  const silent = () => now() - lastBeat > HEARTBEAT_MS;
  const watchdog = setInterval(
    () => silent() && setImmediate(() => silent() && stop('worker-lost')),
    500,
  );

  const exit = await new Promise((resolve) =>
    vmm.on('exit', (code, signal) => resolve({ code, signal })),
  );
  const endedMs = now() - started;
  clearTimeout(wall);
  clearInterval(watchdog);
  clearInterval(sampler);
  if (exit.signal === 'SIGKILL' && reason === 'guest-exit') reason = 'vmm-killed';
  return { end: reason, exit, marksMs: marks, endedMs, ...peak, ...consoleStats() };
}

function sample(pid, peak) {
  try {
    const current = usage(pid);
    return current.peakKib >= peak.peakKib ? current : peak;
  } catch {
    // The process is already gone; the last sample stands.
    return peak;
  }
}

function printState(pid) {
  report({ supervisorState: processState('/proc/self/status') });
  for (const state of threadStates(pid)) report({ vmmThread: state });
  // What the VMM's own user can see and open, should the guest take over the VMM.
  const view = run('setpriv', [
    `--reuid=${VMM_UID}`,
    `--regid=${VMM_UID}`,
    '--clear-groups',
    '--bounding-set=-all',
    '--',
    'sh',
    '-c',
    'echo processes: $(cat /proc/[0-9]*/comm 2>/dev/null); ' +
      'echo images: $(find / -xdev \\( -name "*.img" -o -name docker.sock \\) 2>/dev/null); ' +
      'echo disks: $(ls /dev/sd* /dev/nvme* 2>/dev/null); ' +
      'head -c1 /proc/1/root/etc/shadow >/dev/null 2>&1 && echo shadow: readable || echo shadow: refused; ' +
      `node -e '${REACH}' && echo sink from the VMM user: reached || echo sink from the VMM user: refused`,
  ]);
  report({ vmmView: view.trim().split('\n') });
  // The same connection as the supervisor's own user, so that a refusal above means something.
  report({ supervisorReachesSink: spawnSync('node', ['-e', REACH]).status === 0 });
}

async function main() {
  // A worker that died closes this pipe; teardown must still run to its end.
  process.stdout.on('error', () => {});
  const job = await readJob();
  setUpNetwork({ owner: VMM_UID, filtered: options.filtered });
  const disks = prepareDisks(job);
  const helpers = await startHelpers();
  report({ control: await controlSinks() });
  // The fixtures' last control lines may still be in their pipe.
  await new Promise((settled) => setTimeout(settled, 300));
  // Only the guest's traffic may appear in the sink log from here on.
  const controlEntries = readFileSync('/out/sinks.jsonl', 'utf8').split('\n').length - 1;

  const vm = await superviseVmm(disks);
  for (const child of helpers) child.kill('SIGKILL');

  let results = null;
  try {
    results = extractResults({
      image: '/run/job/results.img',
      destination: '/out/results',
      limitBytes: RESULTS_BYTES,
      uid: RESULTS_UID,
    });
  } catch (error) {
    results = { error: error.message.split('\n')[0] };
  }
  const summary = {
    vmm: options.vmm,
    ...vm,
    containerPeakBytes: Number(readFileSync('/sys/fs/cgroup/memory.peak', 'utf8')),
    droppedPackets: options.filtered ? droppedPackets() : null,
    controlEntries,
    results,
  };
  writeFileSync('/out/summary.json', JSON.stringify(summary));
  // So the worker can read and remove what it was given back.
  run('chown', ['-R', options.owner, '/out']);
  report({ summary });
  process.exit(0);
}

await main();
