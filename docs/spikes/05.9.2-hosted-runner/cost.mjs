// Price per runner minute from public list prices. Arithmetic only: no measurement feeds it
// except the job's size (2 vCPU, 3 GiB container limit) and the 4 GiB a host keeps free.
const HOURS_PER_MONTH = 730;
const JOB = { vcpu: 2, gib: 3 };
const HOST_RESERVE_GIB = 4;
const USE = [1, 0.25];
const CONCURRENT_JOBS = [2, 8, 32];

// Read 2026-12-25; list prices, without tax, storage, traffic or public addresses.
const AWS = 'https://compute.info/seller/aws/';
const HETZNER = 'https://www.hetzner.com/_resources/app/data/app/live_data_finder.md';
const MACHINES = [
  [
    'AWS c8i.xlarge (Frankfurt, on demand)',
    'USD',
    4,
    8,
    0.214 * HOURS_PER_MONTH,
    0,
    `${AWS}c8i-xlarge/`,
  ],
  [
    'AWS c8i.2xlarge (Frankfurt, on demand)',
    'USD',
    8,
    16,
    0.428 * HOURS_PER_MONTH,
    0,
    `${AWS}c8i-2xlarge/`,
  ],
  [
    'AWS c8i.4xlarge (Frankfurt, on demand)',
    'USD',
    16,
    32,
    0.856 * HOURS_PER_MONTH,
    0,
    `${AWS}c8i-4xlarge/`,
  ],
  ['Hetzner AX42 (dedicated)', 'EUR', 16, 64, 99, 49, HETZNER],
  ['Hetzner AX102 (dedicated)', 'EUR', 32, 128, 259, 129, HETZNER],
  ['Hetzner AX162 (dedicated)', 'EUR', 96, 128, 614, 304, HETZNER],
].map(([name, currency, vcpu, gib, month, setup, source]) => ({
  name,
  currency,
  source,
  // The one-time set-up fee is spread over a year.
  month: month + setup / 12,
  jobs: Math.min(Math.floor(vcpu / JOB.vcpu), Math.floor((gib - HOST_RESERVE_GIB) / JOB.gib)),
}));

const row = (cells) => console.log(`| ${cells.join(' | ')} |`);

row([
  'Machine',
  'Per month',
  'Jobs at once',
  ...USE.map((u) => `Per runner minute, ${u * 100} % used`),
]);
row(['---', '---', '---', ...USE.map(() => '---')]);
for (const m of MACHINES) {
  const perMinute = m.month / (HOURS_PER_MONTH * 60) / m.jobs;
  row([
    `[${m.name}](${m.source})`,
    `${m.month.toFixed(0)} ${m.currency}`,
    m.jobs,
    ...USE.map((u) => `${(perMinute / u).toFixed(5)} ${m.currency}`),
  ]);
}

console.log('');
row(['Jobs at once', ...MACHINES.map((m) => m.name.split(' (')[0]), 'Customer-run agent']);
row(['---', ...MACHINES.map(() => '---'), '---']);
for (const tier of CONCURRENT_JOBS) {
  row([
    tier,
    ...MACHINES.map((m) => {
      const count = Math.ceil(tier / m.jobs);
      return `${count} × = ${(count * m.month).toFixed(0)} ${m.currency}/month`;
    }),
    '0 (their machine)',
  ]);
}
