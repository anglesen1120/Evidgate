// Splits the Api's Npgsql client spans into the event batch insert, the per-org audit
// advisory lock and the quota gate, per request (trace) and per span, from a Jaeger-API trace
// store (VictoriaTraces from `up.sh --observability`). A span's duration is the statement's
// whole time on the client, so an advisory-lock span's duration is the time spent waiting for
// that lock. Run it for a separate, traced burst: tracing adds overhead to the run it watches.
//
// usage: node spans-report.mjs --start <ISO> --end <ISO> [--url http://127.0.0.1:10428]
//   [--service evidgate-api] [--limit 1000] [--out spans.json]
// The store answers at most 1000 traces; a window that fills the limit is refused as truncated.
// It also prints the span names and tag keys it found, because the statement text tag name
// (db.query.text or db.statement) is read from what the store holds, not assumed.
import { writeFileSync } from 'node:fs';

const args = {};
for (let i = 0; i < process.argv.length - 2; i += 2) {
  args[process.argv[i + 2].replace(/^--/, '')] = process.argv[i + 3];
}
const base = args.url ?? 'http://127.0.0.1:10428';
const service = args.service ?? 'evidgate-api';
// The store returns at most this many traces, so a full answer may be a truncated one.
const limit = '1000';
if (!args.start || !args.end) throw new Error('--start and --end (ISO times) are required');

const CLASSES = [
  ['event_batch_insert', /insert\s+into\s+public\.event(\s|$)/i],
  ['audit_advisory_lock', /pg_advisory_xact_lock\s*\(\s*hashtext/i],
  ['quota_gate', /quota_counter/i],
  ['case_attempt_write', /insert\s+into\s+public\.case_attempt/i],
];
const STATEMENT_TAGS = ['db.query.text', 'db.statement'];

function microseconds(iso) {
  const ms = Date.parse(iso);
  if (Number.isNaN(ms)) throw new Error(`not a time: ${iso}`);
  return ms * 1000;
}

function tagMap(span) {
  return new Map((span.tags ?? []).map((tag) => [tag.key, tag.value]));
}

function percentile(sorted, q) {
  if (sorted.length === 0) return null;
  return sorted[Math.min(sorted.length - 1, Math.ceil(q * sorted.length) - 1)];
}

function summarize(valuesMs) {
  const sorted = [...valuesMs].sort((a, b) => a - b);
  const round = (v) => (v === null ? null : Math.round(v * 100) / 100);
  return {
    count: sorted.length,
    p50_ms: round(percentile(sorted, 0.5)),
    p95_ms: round(percentile(sorted, 0.95)),
    p99_ms: round(percentile(sorted, 0.99)),
    max_ms: round(sorted.at(-1) ?? null),
    total_ms: round(sorted.reduce((sum, v) => sum + v, 0)),
  };
}

async function fetchTraces() {
  const query = new URLSearchParams({
    service,
    limit,
    start: String(microseconds(args.start)),
    end: String(microseconds(args.end)),
  });
  const response = await fetch(`${base}/select/jaeger/api/traces?${query}`, {
    headers: { connection: 'close' },
  });
  if (!response.ok) {
    throw new Error(`trace store answered ${response.status}: ${await response.text()}`);
  }
  const traces = (await response.json()).data ?? [];
  if (traces.length >= Number(limit)) {
    throw new Error(`the window holds ${limit} traces or more; narrow --start/--end`);
  }
  return traces;
}

function classify(span, tags) {
  const text = STATEMENT_TAGS.map((key) => tags.get(key)).find(Boolean) ?? span.operationName;
  return CLASSES.find(([, pattern]) => pattern.test(text))?.[0] ?? null;
}

function isNpgsql(tags) {
  return (
    tags.has('db.system') ||
    tags.has('db.system.name') ||
    STATEMENT_TAGS.some((key) => tags.has(key))
  );
}

function analyse(traces) {
  const perSpan = new Map(CLASSES.map(([name]) => [name, []]));
  const perTrace = new Map(CLASSES.map(([name]) => [name, []]));
  const names = new Map();
  const tagKeys = new Set();
  let npgsqlSpans = 0;
  for (const trace of traces) {
    const sums = new Map();
    for (const span of trace.spans) {
      const tags = tagMap(span);
      if (!isNpgsql(tags)) continue;
      npgsqlSpans += 1;
      names.set(span.operationName, (names.get(span.operationName) ?? 0) + 1);
      for (const key of tags.keys()) tagKeys.add(key);
      const kind = classify(span, tags);
      if (!kind) continue;
      perSpan.get(kind).push(span.duration / 1000);
      sums.set(kind, (sums.get(kind) ?? 0) + span.duration / 1000);
    }
    for (const [kind, total] of sums) perTrace.get(kind).push(total);
  }
  return { perSpan, perTrace, names, tagKeys, npgsqlSpans };
}

const traces = await fetchTraces();
const found = analyse(traces);
const report = {
  window: { start: args.start, end: args.end },
  service,
  traces: traces.length,
  npgsqlSpans: found.npgsqlSpans,
  perSpan: Object.fromEntries([...found.perSpan].map(([name, v]) => [name, summarize(v)])),
  perRequest: Object.fromEntries([...found.perTrace].map(([name, v]) => [name, summarize(v)])),
  spanNames: Object.fromEntries([...found.names].sort((a, b) => b[1] - a[1]).slice(0, 25)),
  tagKeys: [...found.tagKeys].sort(),
};
if (args.out) writeFileSync(args.out, `${JSON.stringify(report, null, 2)}\n`);
console.log(JSON.stringify(report, null, 2));
if (found.npgsqlSpans === 0) {
  console.error(
    'no Npgsql spans in the window: the split between insert and lock wait cannot be seen from traces',
  );
  process.exitCode = 3;
}
