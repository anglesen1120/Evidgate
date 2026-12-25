// What comes back from a job is an archive the guest wrote, on a raw disk. Root in the guest can put
// any bytes there, so it is listed and unpacked as hostile input.
import { execFileSync } from 'node:child_process';
import { chownSync, closeSync, mkdirSync, openSync, rmSync } from 'node:fs';

const TAR_MS = 60_000;
// Bounds the listing, and with it the number of entries an archive may hold.
const LISTING_BYTES = 1024 * 1024;
// Charged per path component: a tree of empty directories fills a disk too.
const COMPONENT_BYTES = 4096;

/** Runs GNU tar with the archive on stdin, where it does not decompress by itself. */
function tar(image, args, options) {
  const disk = openSync(image, 'r');
  try {
    return execFileSync('tar', args, {
      stdio: [disk, 'pipe', 'pipe'],
      timeout: TAR_MS,
      maxBuffer: LISTING_BYTES,
      ...options,
    }).toString();
  } finally {
    closeSync(disk);
  }
}

/** Unpacks regular files and directories only, inside the size cap, as an unprivileged user. */
export function extractResults({ image, destination, limitBytes, uid }) {
  // Numeric owners: a name the guest chose could hold spaces and move the size column.
  const user = { uid, gid: uid };
  const listing = tar(image, ['--numeric-owner', '--quoting-style=escape', '-tvf', '-'], user)
    .split('\n')
    .filter(Boolean);
  let bytes = 0;
  let charged = 0;
  for (const line of listing) {
    const [mode, , size, date, time, ...name] = line.split(/ +/);
    const path = name.join(' ');
    const parts = path.split('/').filter(Boolean);
    // A time tar cannot format prints as one column and would move the name.
    const plain =
      '-d'.includes(mode[0]) &&
      /^\d+$/.test(size) &&
      /^\d{4}-\d\d-\d\d$/.test(date) &&
      /^\d\d:\d\d$/.test(time);
    if (!plain || path.startsWith('/') || parts.includes('..')) {
      throw new Error(`results: refused entry ${mode[0]} ${path.slice(0, 200)}`);
    }
    bytes += Number(size);
    charged += Number(size) + parts.length * COMPONENT_BYTES;
  }
  if (charged > limitBytes) throw new Error(`results: ${charged} bytes exceed ${limitBytes}`);
  mkdirSync(destination, { recursive: true });
  chownSync(destination, uid, uid);
  try {
    tar(image, ['-xf', '-', '-C', destination, '--no-same-owner', '--no-same-permissions'], user);
  } catch (error) {
    rmSync(destination, { recursive: true, force: true });
    throw error;
  }
  return { entries: listing.length, bytes };
}
