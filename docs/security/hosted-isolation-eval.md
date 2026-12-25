# Hosted multi-tenant isolation evaluation

Status: draft for review. Date: 2026-12-25. Task: 11.2.1-T5. Rules it is judged against: [execution sandbox specification](execution-sandbox-spec.md). Measurements: [spike report](../spikes/05.9.2-hosted-runner.md). Proposed decision: [ADR-0015](../adr/0015-hosted-job-runs-in-its-own-microvm.md).

Legend: ✅ read at the link on the date above · ⚠️ not verified · `[INFERENCE]` · `[DECISION]` · `[OPEN]`.

## Question

Which boundary may hold a hostile customer test on Evidgate-owned compute? D4 and area plan 11 §4.4 already require a VM, a microVM or an equivalent verified boundary; a single container or a shared runner does not qualify. This evaluation picks among the options.

## Options

| Option | Trust boundary against a hostile test | Evidence | Verdict |
|---|---|---|---|
| Firecracker microVM | Hardware virtualisation (KVM) plus a minimal device model in one VMM process per guest | measured, spike report | recommended |
| Cloud Hypervisor microVM | Same class; larger device model (PCI and an entropy device in the spike's guest) | measured, spike report | qualifies; second choice |
| Kata Containers | Same hardware boundary: a container runtime that puts each pod in a VM run by QEMU, Cloud Hypervisor, Firecracker or its own Dragonball ✅ [Kata virtualisation](https://kata-containers.github.io/kata-containers/design/virtualization/). Its Firecracker backend has no shared file system and no hotplug ✅ (same page) | documents only | not needed without Kubernetes; it adds a runtime and a guest agent to the trusted code `[INFERENCE]` |
| gVisor | A user-space kernel ("Sentry") intercepts the application's system calls; the host kernel stays shared and no device model is emulated ✅ [gVisor security model](https://gvisor.dev/docs/architecture_guide/security/). It does not defend against hardware side channels ✅ (same page) | documents only | not a VM boundary; accepting it would reopen D4 |
| Disposable cloud VM per job | The provider's hypervisor between tenants; strongest separation from Evidgate's own worker | documents only | rejected as the default: a whole VM per few-second job pays boot time and billing minimums ⚠️ |
| Container per job | Shared host kernel | rejected by D4; not measured | does not qualify |

Why the two microVMs were the ones measured: both run one guest as one ordinary process, so the job, its disks and its network die with that process tree and the measurements (start, memory, stop) are of exactly what would ship.

## What the measurements showed

Medians of twenty cold starts on one physical machine; details and printed output in the [spike report](../spikes/05.9.2-hosted-runner.md).

| | Firecracker 1.19.0 | Cloud Hypervisor 55.0 |
|---|---|---|
| VMM start to guest ready | 0.67 s | 0.21 s |
| Two-test Playwright file | 1.6 s | 1.9 s |
| VMM stop | 0.05 s | 0.11 s |
| Peak memory of the VMM process | 622 MiB | 774 MiB |
| Network (40 assertions), isolation, teardown (4 ways), 6 abuses | passed | passed |

## Conditions on the boundary

The recommendation holds only with all of these; none is optional.

1. The network rule is enforced outside the guest by the trusted worker (SB-09 to SB-15). The guest kernel is assumed to be under the attacker's control.
2. The VMM runs unprivileged, with no capability and its seccomp filter on (SB-07). Firecracker asks for its `jailer` or equally restrictive constraints in production ✅ [production host setup](https://github.com/firecracker-microvm/firecracker/blob/main/docs/prod-host-setup.md); the prototype used a container, dropped capabilities, `setpriv` and `no_new_privs`, not the jailer.
3. The host runs a kernel the VMM project validates. Firecracker lists host kernels 5.10, 6.1 and 6.18, the first two past their minimum support date ✅ [kernel policy](https://github.com/firecracker-microvm/firecracker/blob/main/docs/kernel-policy.md), so the host is pinned to 6.18. Cloud Hypervisor states 6.8 or newer ✅ [README](https://github.com/cloud-hypervisor/cloud-hypervisor/blob/main/README.md). The measuring machine ran 7.0, which is outside Firecracker's list.
4. A worker host holds nothing but jobs: no database, no object-store credential that can read other tenants, no control-plane network.
5. SMT, kernel samepage merging and swap are turned off or their risk is accepted in writing ✅ (recommendations in the Firecracker production host setup above).
6. Guest kernel, VMM and guest image are pinned by checksum and have an update path with a deadline for critical advisories.

## Where a boundary like this can run

| Platform | KVM for our VMM | Source |
|---|---|---|
| AWS EC2 virtual instances | Nested virtualisation on listed Intel families (C7i, C8i, M7i, M8i, R7i, R8i and others); AWS points performance-sensitive work to bare metal | ✅ [EC2 nested virtualisation](https://docs.aws.amazon.com/AWSEC2/latest/UserGuide/amazon-ec2-nested-virtualization.html) |
| Hetzner Cloud servers | Not available | ✅ [Cloud FAQ](https://docs.hetzner.com/cloud/servers/faq) |
| Dedicated or bare-metal servers | Direct | `[INFERENCE]` |

The provider is not chosen (O3). Choosing one without KVM rules out this boundary there.

## What would change the recommendation

- The host fleet cannot stay on a kernel Firecracker validates: use Cloud Hypervisor, which met the same checks.
- A job needs what Firecracker does not offer (GPU, shared file system, device hotplug): Cloud Hypervisor.
- Workers move to Kubernetes: evaluate Kata Containers with the same VMM and repeat the checks on it.
- The chosen provider offers no KVM: choose another provider for workers; do not fall back to containers.
- A published escape through the chosen VMM's device model without a fix: stop hosted admission (13.11.1-T12.2 kill switch).

## `[OPEN]`

- Cloud nested virtualisation: nothing here ran under it. Blocking condition: repeat the harness on the chosen provider's machine type before the first real customer job.
- Side channels between two guests on one machine: not measured; see condition 5.
- Area plan 11 §11 question 4 (container-only isolation for the customer-run agent): recommendation in the specification; the owner decides.
