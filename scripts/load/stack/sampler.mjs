// One-second sampler for a load run. Every tick records, as one JSON line and one CSV row:
// PostgreSQL activity by state, wait event and role, task and outbox depth; Api and Worker
// RSS, threads and CPU from /proc; the two containers' memory from the cgroup; host load,
// memory and I/O pressure; and the Api's runtime meters (thread pool, GC) from its management
// /metrics when that endpoint answers. Read-only against the database (one persistent psql
// session as the superuser, so no row-level-security cost and no extra connection per tick).
//
// usage: node sampler.mjs --out <dir> --pids <dir> [--interval-ms 1000]
//   [--pg-container evidgate-dev-postgres] [--seaweed-container evidgate-dev-seaweedfs]
//   [--metrics-url http://127.0.0.1:8082/metrics]
import { execFileSync, spawn } from 'node:child_process';
import { appendFileSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { setTimeout as sleep } from 'node:timers/promises';

const args = parseArgs(process.argv.slice(2));
const outDir = required('out');
const pidDir = required('pids');
const intervalMs = Number(args['interval-ms'] ?? 1000);
const pgContainer = args['pg-container'] ?? 'evidgate-dev-postgres';
const seaweedContainer = args['seaweed-container'] ?? 'evidgate-dev-seaweedfs';
const metricsUrl = args['metrics-url'] ?? 'http://127.0.0.1:8082/metrics';
const clockTicks = Number(execFileSync('getconf', ['CLK_TCK']).toString().trim());
const MARK = '--tick-end--';

const PG_SQL = `select json_build_object(
  'activity', (select coalesce(json_agg(a), '[]') from (
      select usename as role, state, wait_event_type as wtype, wait_event as wevent, count(*) as n
        from pg_stat_activity where datname = 'evidgate' and pid <> pg_backend_pid()
       group by 1, 2, 3, 4) a),
  'maxConnections', current_setting('max_connections')::int,
  'tasks', (select coalesce(json_object_agg(k, n), '{}') from (
      select queue || '/' || state as k, count(*) as n from public.task
       where state in ('queued', 'active', 'retry', 'dead_letter') group by 1) t),
  'outboxUndispatched', (select count(*) from public.outbox where dispatched_at is null),
  'inserted', (select coalesce(json_object_agg(relname, n_tup_ins), '{}') from pg_stat_user_tables
       where relname in ('event', 'event_batch', 'case_attempt', 'evaluation', 'evidence_revision')),
  'runs', (select coalesce(json_object_agg(state, n), '{}') from (
      select state, count(*) as n from public.run group by 1) r))`;

const CSV_COLUMNS = [
  'ts',
  'tick_ms',
  'load1',
  'mem_available_kb',
  'io_some_avg10',
  'io_full_avg10',
  'api_rss_kb',
  'api_threads',
  'api_cpu_pct',
  'worker_rss_kb',
  'worker_threads',
  'worker_cpu_pct',
  'worker_children_rss_kb',
  'pg_container_mb',
  'seaweed_container_mb',
  'pg_conn_total',
  'pg_max_connections',
  'pg_active',
  'pg_idle_in_tx',
  'pg_wait_lock',
  'pg_wait_lwlock',
  'pg_wait_io',
  'pg_wait_client',
  'conn_evidgate_app',
  'conn_evidgate_worker',
  'conn_evidgate_worker_sched',
  'conn_evidgate_operator',
  'conn_evidgate_operator_auth',
  'task_backlog',
  'task_dead_letter',
  'outbox_undispatched',
  'event_inserted',
  'case_attempt_inserted',
  'evaluation_inserted',
  'tp_threads',
  'tp_queue',
  'gc_gen2_collections',
  'gc_pause_seconds',
];

function parseArgs(argv) {
  const out = {};
  for (let i = 0; i < argv.length; i += 2) {
    if (!argv[i]?.startsWith('--') || argv[i + 1] === undefined) {
      throw new Error(`bad argument ${argv[i]}`);
    }
    out[argv[i].slice(2)] = argv[i + 1];
  }
  return out;
}

function required(name) {
  const value = args[name];
  if (!value) throw new Error(`--${name} is required`);
  return value;
}

function readText(path) {
  try {
    return readFileSync(path, 'utf8');
  } catch {
    return null;
  }
}

// One long-lived psql; queries are answered one at a time, delimited by a marker line.
class Psql {
  constructor() {
    this.lines = [];
    this.pending = null;
    this.buffer = '';
    this.dead = false;
    this.proc = spawn(
      'docker',
      ['exec', '-i', pgContainer, 'psql', '-X', '-At', '-U', 'postgres', '-d', 'evidgate'],
      { stdio: ['pipe', 'pipe', 'inherit'] },
    );
    this.proc.stdout.on('data', (chunk) => this.onData(chunk));
    this.proc.stdin.on('error', () => {});
    this.proc.on('error', () => {
      this.dead = true;
      this.pending?.reject(new Error('psql could not start'));
    });
    this.proc.on('exit', () => {
      this.dead = true;
      this.pending?.reject(new Error('psql exited'));
    });
  }

  onData(chunk) {
    this.buffer += chunk.toString();
    let nl;
    while ((nl = this.buffer.indexOf('\n')) >= 0) {
      const line = this.buffer.slice(0, nl);
      this.buffer = this.buffer.slice(nl + 1);
      if (line === MARK) {
        const lines = this.lines;
        this.lines = [];
        this.pending?.resolve(lines);
        this.pending = null;
      } else {
        this.lines.push(line);
      }
    }
  }

  query(sql) {
    if (this.dead) return Promise.reject(new Error('psql is not running'));
    return new Promise((resolve, reject) => {
      this.pending = { resolve, reject };
      this.proc.stdin.write(`${sql};\nselect '${MARK}';\n`);
    });
  }

  close() {
    this.proc.stdin.end();
  }
}

function procStat(pid) {
  const raw = readText(`/proc/${pid}/stat`);
  if (!raw) return null;
  const fields = raw.slice(raw.lastIndexOf(')') + 2).split(' ');
  return { cpuTicks: Number(fields[11]) + Number(fields[12]) };
}

function procStatus(pid) {
  const raw = readText(`/proc/${pid}/status`);
  if (!raw) return null;
  const pick = (key) => Number(new RegExp(`^${key}:\\s+(\\d+)`, 'm').exec(raw)?.[1] ?? NaN);
  return { rssKb: pick('VmRSS'), threads: pick('Threads') };
}

function childrenRssKb(pid) {
  const kids =
    readText(`/proc/${pid}/task/${pid}/children`)?.trim().split(' ').filter(Boolean) ?? [];
  return kids.reduce((sum, kid) => sum + (procStatus(kid)?.rssKb ?? 0), 0);
}

const lastCpu = new Map();

function sampleProcess(name) {
  const pid = Number(readText(`${pidDir}/${name}.pid`)?.trim());
  const status = pid ? procStatus(pid) : null;
  const stat = pid ? procStat(pid) : null;
  if (!status || !stat) return null;
  const now = process.hrtime.bigint();
  const prev = lastCpu.get(name);
  lastCpu.set(name, { now, ticks: stat.cpuTicks, pid });
  let cpuPct = null;
  if (prev && prev.pid === pid) {
    const seconds = Number(now - prev.now) / 1e9;
    cpuPct = ((stat.cpuTicks - prev.ticks) / clockTicks / seconds) * 100;
  }
  return { pid, ...status, cpuPct, childrenRssKb: childrenRssKb(pid) };
}

const containerIds = new Map();

// cgroup v2 first (systemd driver layout), then the v1 path.
function containerMemoryMb(name) {
  let id = containerIds.get(name);
  if (!id) {
    try {
      id = execFileSync('docker', ['inspect', '-f', '{{.Id}}', name], {
        stdio: ['ignore', 'pipe', 'ignore'],
      })
        .toString()
        .trim();
      containerIds.set(name, id);
    } catch {
      return null;
    }
  }
  const raw =
    readText(`/sys/fs/cgroup/system.slice/docker-${id}.scope/memory.current`) ??
    readText(`/sys/fs/cgroup/docker/${id}/memory.current`) ??
    readText(`/sys/fs/cgroup/memory/docker/${id}/memory.usage_in_bytes`);
  return raw ? Number(raw) / 1048576 : null;
}

function sampleHost() {
  const mem = readText('/proc/meminfo') ?? '';
  const pressure = readText('/proc/pressure/io') ?? '';
  const avg10 = (kind) =>
    Number(new RegExp(`^${kind} avg10=([\\d.]+)`, 'm').exec(pressure)?.[1] ?? NaN);
  return {
    load1: Number((readText('/proc/loadavg') ?? '').split(' ')[0]),
    memAvailableKb: Number(/^MemAvailable:\s+(\d+)/m.exec(mem)?.[1] ?? NaN),
    ioSomeAvg10: avg10('some'),
    ioFullAvg10: avg10('full'),
  };
}

// Prometheus text to { "name{labels}": value } for the series worth keeping.
async function sampleRuntime() {
  try {
    const response = await fetch(metricsUrl, {
      signal: AbortSignal.timeout(800),
      headers: { connection: 'close' },
    });
    if (!response.ok) return null;
    const out = {};
    for (const line of (await response.text()).split('\n')) {
      if (!/^(dotnet_|db_client_|kestrel_)/.test(line)) continue;
      const cut = line.lastIndexOf(' ');
      out[line.slice(0, cut)] = Number(line.slice(cut + 1));
    }
    return out;
  } catch {
    return null;
  }
}

function metricSum(runtime, prefix, labelPart = '') {
  if (!runtime) return null;
  let found = false;
  let sum = 0;
  for (const [key, value] of Object.entries(runtime)) {
    if (key.startsWith(prefix) && key.includes(labelPart)) {
      sum += value;
      found = true;
    }
  }
  return found ? sum : null;
}

async function samplePostgres(psql) {
  try {
    const lines = await psql.query(PG_SQL);
    // json_agg puts each element on its own line.
    return JSON.parse(lines.join('\n'));
  } catch (error) {
    return { error: String(error.message ?? error) };
  }
}

function sumWhere(activity, predicate) {
  return activity.filter(predicate).reduce((sum, row) => sum + Number(row.n), 0);
}

// A failed query is no reading: its columns stay blank, never zero.
function pgColumns(pg) {
  if (pg.error !== undefined) return {};
  const act = pg.activity ?? [];
  const role = (name) => sumWhere(act, (row) => row.role === name);
  const wait = (type) => sumWhere(act, (row) => row.wtype === type);
  const tasks = Object.entries(pg.tasks ?? {});
  const countTasks = (isDead) =>
    tasks
      .filter(([k]) => k.endsWith('/dead_letter') === isDead)
      .reduce((sum, [, n]) => sum + Number(n), 0);
  return {
    pg_conn_total: sumWhere(act, () => true),
    pg_max_connections: pg.maxConnections,
    pg_active: sumWhere(act, (row) => row.state === 'active'),
    pg_idle_in_tx: sumWhere(act, (row) => row.state?.startsWith('idle in transaction')),
    pg_wait_lock: wait('Lock'),
    pg_wait_lwlock: wait('LWLock'),
    pg_wait_io: wait('IO'),
    pg_wait_client: wait('Client'),
    conn_evidgate_app: role('evidgate_app'),
    conn_evidgate_worker: role('evidgate_worker'),
    conn_evidgate_worker_sched: role('evidgate_worker_sched'),
    conn_evidgate_operator: role('evidgate_operator'),
    conn_evidgate_operator_auth: role('evidgate_operator_auth'),
    task_backlog: countTasks(false),
    task_dead_letter: countTasks(true),
    outbox_undispatched: pg.outboxUndispatched,
    event_inserted: pg.inserted?.event,
    case_attempt_inserted: pg.inserted?.case_attempt,
    evaluation_inserted: pg.inserted?.evaluation,
  };
}

function toCsvRow(s) {
  const values = {
    ts: s.ts,
    tick_ms: s.tickMs,
    load1: s.host.load1,
    mem_available_kb: s.host.memAvailableKb,
    io_some_avg10: s.host.ioSomeAvg10,
    io_full_avg10: s.host.ioFullAvg10,
    api_rss_kb: s.api?.rssKb,
    api_threads: s.api?.threads,
    api_cpu_pct: s.api?.cpuPct,
    worker_rss_kb: s.worker?.rssKb,
    worker_threads: s.worker?.threads,
    worker_cpu_pct: s.worker?.cpuPct,
    worker_children_rss_kb: s.worker?.childrenRssKb,
    pg_container_mb: s.pgContainerMb,
    seaweed_container_mb: s.seaweedContainerMb,
    ...pgColumns(s.pg),
    tp_threads: metricSum(s.runtime, 'dotnet_thread_pool_thread_count'),
    tp_queue: metricSum(s.runtime, 'dotnet_thread_pool_queue_length'),
    gc_gen2_collections: metricSum(s.runtime, 'dotnet_gc_collections_total', 'gen2'),
    gc_pause_seconds: metricSum(s.runtime, 'dotnet_gc_pause_time_seconds_total'),
  };
  return CSV_COLUMNS.map((column) => {
    const value = values[column];
    return value === undefined || value === null || Number.isNaN(value) ? '' : String(value);
  }).join(',');
}

async function main() {
  mkdirSync(outDir, { recursive: true });
  const jsonlPath = `${outDir}/samples.jsonl`;
  const csvPath = `${outDir}/samples.csv`;
  writeFileSync(csvPath, `${CSV_COLUMNS.join(',')}\n`);
  let psql = new Psql();
  let stopping = false;
  let namesWritten = false;
  const stop = () => {
    stopping = true;
  };
  process.on('SIGTERM', stop);
  process.on('SIGINT', stop);
  let next = Date.now();
  while (!stopping) {
    const started = Date.now();
    if (psql.dead) psql = new Psql();
    const runtime = await sampleRuntime();
    if (runtime && !namesWritten) {
      writeFileSync(`${outDir}/runtime-metric-names.txt`, `${Object.keys(runtime).join('\n')}\n`);
      namesWritten = true;
    }
    const sample = {
      ts: new Date(started).toISOString(),
      host: sampleHost(),
      api: sampleProcess('api'),
      worker: sampleProcess('worker'),
      pgContainerMb: containerMemoryMb(pgContainer),
      seaweedContainerMb: containerMemoryMb(seaweedContainer),
      runtime,
      pg: await samplePostgres(psql),
    };
    sample.tickMs = Date.now() - started;
    appendFileSync(jsonlPath, `${JSON.stringify(sample)}\n`);
    appendFileSync(csvPath, `${toCsvRow(sample)}\n`);
    next = Math.max(next + intervalMs, Date.now());
    await sleep(Math.max(0, next - Date.now()));
  }
  psql.close();
}

await main();
