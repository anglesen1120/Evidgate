// Hostile result archives against host/results.mjs, with the same GNU tar the supervisor uses.
// One plain archive must come through, else a refusal proves nothing.
import { execFileSync } from 'node:child_process';
import { chmodSync, existsSync, mkdirSync, mkdtempSync, symlinkSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { extractResults } from './host/results.mjs';

const work = mkdtempSync(join(tmpdir(), 'results-'));
chmodSync(work, 0o755);
const source = join(work, 'source');
mkdirSync(source);
writeFileSync(join(source, 'report'), Buffer.alloc(2 * 1024 * 1024));
writeFileSync(join(source, 'small'), 'ok\n');
symlinkSync('/etc/passwd', join(source, 'link'));
execFileSync('mkfifo', [join(source, 'pipe')]);
writeFileSync(join(source, 'second'), 'ok\n');
const deep = `deep/${'d/'.repeat(300)}`;
mkdirSync(join(source, deep), { recursive: true });
writeFileSync(join(source, deep, 'f'), '');

const LIMIT = 1024 * 1024;
const CASES = [
  ['plain file', ['small'], 'accepted'],
  ['larger than the cap', ['report'], 'refused'],
  // Listed by name, the size column of this entry would read 0 and pass the cap.
  ['owner name with spaces', ['--owner=x 0 y:0', 'report'], 'refused'],
  ['compressed', ['-z', 'report'], 'refused'],
  ['symbolic link', ['link'], 'refused'],
  ['named pipe', ['pipe'], 'refused'],
  ['parent directory', ['-P', '--transform=s,^,../,', 'small'], 'refused'],
  ['absolute path', ['-P', '--transform=s,^,/tmp/,', 'small'], 'refused'],
  // One empty file whose missing parents alone pass the cap.
  ['deep tree of directories', ['--no-recursion', `${deep}f`], 'refused'],
  ['unprintable time', ['--mtime=@99999999999999999', 'small'], 'refused'],
  // The second entry sits below the first, a file, so unpacking fails half way.
  ['fails while unpacking', ['--transform=s,^second$,small/below,', 'small', 'second'], 'refused'],
];

let failures = 0;
for (const [index, [label, args, expected]] of CASES.entries()) {
  const image = join(work, `${index}.tar`);
  execFileSync('tar', ['-C', source, '-cf', image, ...args]);
  const destination = join(work, `out-${index}`);
  let got = 'accepted';
  let why = '';
  try {
    extractResults({ image, destination, limitBytes: LIMIT, uid: 2002 });
  } catch (error) {
    got = 'refused';
    why = error.message.split('\n')[0].replaceAll(work, '');
  }
  const leftFiles = got === 'refused' && existsSync(destination);
  const ok = got === expected && !leftFiles;
  if (!ok) failures += 1;
  console.log(`${ok ? 'PASS' : 'FAIL'}\t${label}\t${got}\t${why}`);
}
console.log(`results failures: ${failures}`);
process.exit(failures === 0 ? 0 : 1);
