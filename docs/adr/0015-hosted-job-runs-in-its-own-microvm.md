# ADR-0015 — A hosted job runs in its own disposable microVM

Legend: ✅ verified with link · ⚠️ unverified · `[INFERENCE]` — mark every external claim with one of these.

## Status

proposed

## Date

2026-12-25

## Context

13.11 runs an approved Playwright script on Evidgate's own compute (D-HOSTED-RUN). The script is tenant content and is treated as hostile. D4 and area plan 11 §4.4 require a VM, a microVM or an equivalent verified boundary before any multi-tenant execution. The owner fixed the starting defaults on 2026-11-27: one disposable microVM per job, a small scanned image pinned by digest, HTTPS only to at most 10 declared origins per project, two concurrent jobs per customer, 15 minutes of wall clock, and a guest that never uploads, never fetches a repository and holds no Evidgate credential. Spike 05.9.2 had to show on a real machine whether such a boundary can hold a customer's test.

## Decision

1. Boundary: one microVM per job. The VMM is **Firecracker**; Cloud Hypervisor is the fallback that passed the same checks. The guest, its disks, its network and its VMM are created for one job and destroyed with it.
2. Guest: a read-only image built from the Playwright image the repository pins (Chromium only) plus a fresh writable layer. The job goes in on a read-only block device and results come out on another. No file share with the host. The guest's network addresses are final before the job starts.
3. Network: the guest's link reaches one filter, in the worker's trusted part, which knows the job's declared origins, resolves names itself and checks the address it connects to. The host forwards and translates nothing for the guest.
4. The VMM process runs unprivileged with its seccomp filter on.
5. The rules that any executor has to meet are in [the execution sandbox specification](../security/execution-sandbox-spec.md) (SB-01 to SB-34); this record does not repeat them.
6. Job document: `jobspec.v1` requires `repo` and `commit`, which a hosted run does not have (FR-13-13). Recommended `jobspec.v2`: a `source` member that is either `{"kind": "repository", "repo", "commit"}` or `{"kind": "script_revision", "script_revision_id", "sha256"}`, and, for the second, `allowed_origins` (at most 10), so that the policy the worker enforces is part of the hashed document. `jobspec.v1` is not changed by this record. 13.11.1-T2 writes the new document, 13.11.1-T3 hands it to the worker and 13.11.1-T5 executes it; whether `suite_revision_id` and `app_digest` stay required for a script-revision job is decided in 13.11.1-T2.
7. Run creation and claim: today a run queues an agent job when `POST /v1/projects/{p}/runs` names one of the organization's pools (`agent: {pool_key}`); the job document is `jobspec.v1`, built from the pool's `execution_profile`, and only that pool's agent token claims it. A hosted run does not go through a tenant pool: the tenant can edit its profile and holds its tokens. Decided (13.11.1-T2): a hosted run has its own route, `POST /v1/projects/{p}/hosted-runs`, under its own permission `hosted_run:create` (signed-in members only), and writes a `jobspec.v2` document naming the approved script revision and a declared origin. This replaces the recommendation of a member on the run-create route: that route is open to CI and API tokens under `run:create`, so sharing it would put two permissions and two sets of accepted credentials behind one body. The job uses the same job, lease and epoch rules (`job.executor` = `hosted`, no pool); only Evidgate's hosted worker identity (13.11.1-T3) may claim it. A pool's `concurrency_cap` is per pool, so the two-jobs-per-customer limit and the rotation between customers are 13.11.1-T12's work. The claim's wire shape is decided in 13.11.1-T3.

`[DECISION]` here means the coordinator's choice for the spike; the record stays `proposed` until the owner accepts it and picks a provider (O3).

## Alternatives rejected

- **Container per job.** The host kernel stays shared; D4 excludes it. It remains the recommendation only for the customer-run agent on a dedicated machine (specification, open decision).
- **gVisor.** A user-space kernel without a device model, not a virtual machine ✅ [security model](https://gvisor.dev/docs/architecture_guide/security/). Accepting it would mean reopening D4; not measured.
- **Kata Containers.** The same hardware boundary with a container runtime and a guest agent in front ✅ [virtualisation](https://kata-containers.github.io/kata-containers/design/virtualization/). Nothing here needs a container runtime, and it widens the trusted code `[INFERENCE]`.
- **A disposable cloud VM per job.** A strong boundary, but each job pays a full VM boot and the provider's billing minimum ⚠️; rejected as the default for jobs that last seconds to minutes.
- **A long-lived VM per customer.** Cheaper per job, but one job's leftovers reach the next; the default is one VM per job.

## Consequences

- Hosted workers need KVM: bare metal, or a provider with nested virtualisation (AWS offers it on listed Intel families ✅ [EC2 nested virtualisation](https://docs.aws.amazon.com/AWSEC2/latest/UserGuide/amazon-ec2-nested-virtualization.html); Hetzner Cloud does not ✅ [FAQ](https://docs.hetzner.com/cloud/servers/faq)). This narrows O3.
- The worker host kernel is pinned to a line Firecracker validates (6.18) ✅ [kernel policy](https://github.com/firecracker-microvm/firecracker/blob/main/docs/kernel-policy.md).
- Evidgate now maintains a guest image, a guest kernel and a VMM version: pins, scans and an update deadline (13.11.1-T8).
- The filter is own security code (a CONNECT proxy). The agent's proxy (squid, addresses pinned once per step, IPv4 only, private ranges allowed per entry, plain HTTP accepted) does not meet the hosted rules as it is. The product either reuses it with those differences closed or keeps a second one with a reason: it must match exact host and port, check every resolved address at connect time and refuse the platform's own public addresses.
- A refused connection is recorded by the worker; turning it into the case attempt's `egress_refused` (13.11.1-AC3) is work for 13.11.1-T6.
- The customer's script sees the staging application's certificate through a tunnel; the prototype's filter does not terminate TLS and does not check that the tunnel carries TLS or which server name it names, so the owner's HTTPS-only default is not yet enforced (SB-15, 13.11.1-T6.2).

## Evidence

- Measurements, checks and their printed output: [spike report](../spikes/05.9.2-hosted-runner.md) ✅.
- Options and conditions: [hosted isolation evaluation](../security/hosted-isolation-eval.md).
- Production constraints Firecracker asks for ✅ [production host setup](https://github.com/firecracker-microvm/firecracker/blob/main/docs/prod-host-setup.md).

## Revisit trigger

The host fleet cannot stay on a kernel Firecracker validates; a job needs a device Firecracker does not offer; workers move to Kubernetes; the chosen provider has no KVM; the spike's checks fail on the chosen machine type; or an unfixed escape through the VMM is published.
