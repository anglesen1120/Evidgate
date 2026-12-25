// The two VMMs under measurement: the same kernel, disks, memory, vCPUs and tap device for both.
import { spawn } from 'node:child_process';
import { readdirSync, readFileSync, statSync, writeFileSync } from 'node:fs';
import { GATEWAY4, GUEST4 } from './topology.mjs';

export const VMM_UID = 2000;
export const VCPUS = 2;
export const MEMORY_MIB = 2048;
const MAC = '06:00:ac:10:00:02';

const COMMON_CMDLINE = [
  'console=ttyS0',
  'reboot=k',
  'panic=1',
  'quiet',
  `ip=${GUEST4}::${GATEWAY4}:255.255.255.252::eth0:off`,
  'init=/opt/runner/init.sh',
].join(' ');

const ROOTFS = '/cache/rootfs.squashfs';

function firecracker(disks, cmdline) {
  const config = {
    'boot-source': {
      kernel_image_path: '/cache/vmlinux',
      boot_args: `${cmdline} pci=off harness.halt=reset`,
    },
    drives: [{ path: ROOTFS, readOnly: true }, ...disks].map((disk, index) => ({
      drive_id: `disk${index}`,
      path_on_host: disk.path,
      is_root_device: index === 0,
      is_read_only: disk.readOnly,
    })),
    'network-interfaces': [{ iface_id: 'eth0', host_dev_name: 'tap0', guest_mac: MAC }],
    'machine-config': { vcpu_count: VCPUS, mem_size_mib: MEMORY_MIB, smt: false },
  };
  writeFileSync('/run/job/firecracker.json', JSON.stringify(config));
  return [
    '/cache/firecracker',
    '--no-api',
    ...['--level', 'Warning'],
    ...['--config-file', '/run/job/firecracker.json'],
  ];
}

function cloudHypervisor(disks, cmdline) {
  const disk = ({ path, readOnly }) =>
    `path=${path},image_type=raw${readOnly ? ',readonly=on' : ''}`;
  return [
    '/cache/cloud-hypervisor',
    ...['--kernel', '/cache/vmlinux'],
    ...['--cmdline', `${cmdline} root=/dev/vda ro harness.halt=poweroff`],
    ...['--disk', disk({ path: ROOTFS, readOnly: true }), ...disks.map(disk)],
    ...['--net', `tap=tap0,mac=${MAC}`],
    ...['--cpus', `boot=${VCPUS},nested=off`],
    ...['--memory', `size=${MEMORY_MIB}M`],
    ...['--serial', 'tty', '--console', 'off'],
  ];
}

const BUILDERS = { fc: firecracker, ch: cloudHypervisor };

/** Starts the VMM with an unprivileged user, no capability in any set and no way to regain one. */
export function startVmm(name, disks, guestSeconds) {
  const kvmGroup = statSync('/dev/kvm').gid;
  const command = BUILDERS[name](disks, `${COMMON_CMDLINE} harness.limit=${Number(guestSeconds)}`);
  return spawn(
    'setpriv',
    [
      `--reuid=${VMM_UID}`,
      `--regid=${kvmGroup}`,
      '--clear-groups',
      '--inh-caps=-all',
      '--bounding-set=-all',
      '--no-new-privs',
      '--',
      ...command,
    ],
    { stdio: ['ignore', 'pipe', 'pipe'] },
  );
}

const STATE_KEYS =
  /^(Name|Uid|Gid|Groups|CapPrm|CapEff|CapBnd|CapAmb|NoNewPrivs|Seccomp|Seccomp_filters):/;

export function processState(path) {
  return readFileSync(path, 'utf8')
    .split('\n')
    .filter((line) => STATE_KEYS.test(line))
    .map((line) => line.replace(/\s+/g, ' ').trim());
}

/** The state of every thread of the VMM, as the kernel reports it. */
export function threadStates(pid) {
  return readdirSync(`/proc/${pid}/task`).map((thread) =>
    processState(`/proc/${pid}/task/${thread}/status`).join(' | '),
  );
}

/** Peak resident memory (KiB) and CPU time (s) of the whole VMM process, all threads. */
export function usage(pid) {
  const status = readFileSync(`/proc/${pid}/status`, 'utf8');
  const stat = readFileSync(`/proc/${pid}/stat`, 'utf8');
  const fields = stat.slice(stat.lastIndexOf(')') + 2).split(' ');
  return {
    peakKib: Number(/^VmHWM:\s+(\d+)/m.exec(status)?.[1] ?? 0),
    cpuSeconds: (Number(fields[11]) + Number(fields[12])) / 100,
  };
}
