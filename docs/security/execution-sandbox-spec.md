# Execution sandbox specification (agent and hosted runs)

Status: draft for review. Date: 2026-12-25. Owner: the solo founder (Tech Lead).
Tasks: 11.2.1-T4 (this file), 11.2.1-T5 ([hosted isolation evaluation](hosted-isolation-eval.md)), 05.9.2-T1 ([spike report](../spikes/05.9.2-hosted-runner.md)).
The V1 replay sandbox is a separate document (`replay-sandbox-v1.md`, 11.2.1-T6).

It states what must hold around any customer test code that runs under an Evidgate job:

- **agent**: `evidgate-agent` on the customer's own machine (05.7.4).
- **hosted**: a job on Evidgate-owned compute (13.11). The test, its dependencies and the page under test are hostile.

"Both" means the rule binds the two. A rule that names a task and no test is **not yet enforced anywhere**.

## Boundary

| Mode | Boundary | State |
|---|---|---|
| hosted | One disposable microVM per job. A container, a shared runner or a user-space kernel alone does not qualify. | `[DECISION]` owner 2026-11-27; measured in the spike report |
| agent | A disposable container per job on a machine used for nothing else; a VM boundary is required when the machine also holds anything the job must not reach. | `[OPEN]` recommendation for area plan 11 §11 question 4, for the owner |

The agent ships the container per job (05.7.4-T2, `packages/evidgate-agent/src/sandbox/`).

Why the agent recommendation: the code is the customer's own, the machine and its network are the customer's, and Evidgate holds nothing there except the agent key, which stays in the agent process (SB-03). A container escape there costs the customer its own host, not another tenant. ⚠️ That argument fails for suites fed by third parties (fork pull requests): those stay under the [CI recipe](ci-recipe.md).

Proof names used below: `harness:<script>` is a script in [`docs/spikes/05.9.2-hosted-runner/`](../spikes/05.9.2-hosted-runner/README.md), run on a prototype, not on product code. `test:<file>` is an existing test on `develop`; `test:sandbox/<file>` lives in `packages/evidgate-agent/src/sandbox/`, and `containerProof.test.ts` there runs real containers in its own verify stage. A task id is the owner of a proof that does not exist yet.

## 1. Environment

| ID | Rule (measurable assertion) | Mode | Proof | Implementation check |
|---|---|---|---|---|
| SB-01 | Every job gets a new environment; no file, process, browser profile or socket of an earlier job exists in it. | both | harness:check-teardown.sh (second job finds no marker); test:sandbox/containerProof.test.ts (nothing left of a stopped job) | 05.7.4-T2; 13.11.1-T5 |
| SB-02 | The job reaches no host file system, container engine socket or control-plane network. | both | harness:check-isolation.sh, check-network.sh; test:sandbox/containerProof.test.ts (hostile test reaches neither sockets nor host) | 05.7.4-T2; 13.11.1-T5 |
| SB-03 | No Evidgate credential, cloud role or other tenant's secret is in the job environment; a hosted guest receives neither the worker token nor the job token. Test secrets are resolved by reference for that job only. | both | test:`packages/evidgate-agent/src/leak.test.ts`, `secrets.test.ts`, sandbox/containerProof.test.ts (agent key and variables); harness:run-job.sh (hosted: the guest gets the job files only) | 05.7.4-T2; 13.11.1-T7 |
| SB-04 | The job executes only what the job document names; the document cannot carry a free-form command. A hosted job executes only the approved script revision whose hash it pins and fetches no repository. | both | test:`packages/evidgate-agent/src/jobspec.test.ts` (unknown members refused) | 05.7.4-T2; 13.11.1-T3, T5 |
| SB-05 | The image is pinned by digest, built from a reviewed recipe and scanned before use; a digest that differs from the pin does not start. | hosted | harness:scan-image.sh (size, digest, packages, licences, findings); none for refusing a digest that differs | 13.11.1-T8, T5.2 |
| SB-06 | The job process is not root in the agent mode. In the hosted mode it may be root inside its own microVM only; product images still run the browser as an unprivileged user. | both | test:sandbox/containerProof.test.ts (agent uid, no capability, `no_new_privs`, seccomp); harness:check-isolation.sh (attacks run as guest root) | 05.7.4-T2; 13.11.1-T8 |
| SB-07 | The VMM runs as an unprivileged user with no capability, `no_new_privs` and its seccomp filter on. | hosted | harness:check-isolation.sh (thread state read from outside) | 13.11.1-T5.1 |
| SB-08 | The guest has no host share (9p, virtiofs), no KVM device, no nested virtualisation and no device beyond its own disks, one network card, a serial console and an entropy source. | hosted | harness:check-isolation.sh | 13.11.1-T5.1 |
| SB-09 | The VMM's own process cannot open a connection: it sits in a namespace that holds only the guest's tap, or its user is dropped on output. Each job has its own VMM user. | hosted | harness:check-isolation.sh (output drop, with the supervisor reaching the same sink); none for the per-job user | 13.11.1-T5.1 |

## 2. Network egress

Default deny, enforced **outside** the job environment by something the job cannot reconfigure.

| Destination | agent | hosted |
|---|---|---|
| Declared staging origins of the project (exact host and port) | allowed: configured pairs; today plain HTTP to a listed pair also passes | allowed over HTTPS only, at most 10 |
| Engine download host, package registry | allowed during `prepare` only, never during `execute` | refused: the image holds the engine and the runner |
| LLM gateway | only for a job that runs a healer, through the Evidgate gateway | refused from the guest; hosted generation reaches it from the trusted worker |
| Artifact upload host | the agent process uploads; the job process cannot | only the trusted worker, after redaction |
| Everything else | refused | refused |

| ID | Rule | Mode | Proof | Implementation check |
|---|---|---|---|---|
| SB-10 | Without a matching allow entry no packet of the job leaves: other host, other port, a plain HTTP request, address literal, direct connection, outside DNS server, UDP including 443, IPv4 and IPv6. | both | harness:check-network.sh (stand-in sinks in the same namespace: the forward path to a real uplink is not exercised); test:sandbox/containerProof.test.ts (agent: TCP, HTTP and name lookups over IPv4; no UDP attempt; its job networks have IPv6 off) | 05.7.4-T2; 13.11.1-T6.2 |
| SB-11 | The job has no resolver. The enforcer resolves the name itself and connects to the address it checked, so an answer that changes between check and connect has no effect. | both | harness:check-network.sh (rebinding names); test:sandbox/egress.test.ts (agent pins the address per step), squid.test.ts (its proxy has no name server) | 05.7.4-T2; 13.11.1-T6.2 |
| SB-12 | A name is refused when **any** of its answers is not public unicast: private, loopback, link-local, metadata, carrier-grade NAT, documentation, multicast and reserved blocks, and outside `2000::/3` for IPv6. In the agent mode a project may list private staging ranges; loopback, link-local and metadata stay refused. | both | harness:check-network.sh (private and metadata behind a declared name); test:sandbox/egress.test.ts (agent; it does not refuse documentation blocks) | 05.7.4-T2; 13.11.1-T6.2 |
| SB-13 | The platform's own public addresses (API, storage, worker hosts) are refused even behind a declared name. | hosted | harness:check-network.sh (stand-in addresses); the real address list is not defined | 13.11.1-T6.2 |
| SB-14 | A redirect or subresource is a new connection and is checked like the first. | both | harness:check-network.sh; none for the agent | 05.7.4-T2; 13.11.1-T6.2 |
| SB-15 | The tunnel carries TLS only, with a server name equal to the requested host; anything else closes it. | hosted | none: the prototype passes any bytes to a declared host and port, so plaintext on a declared port goes through and a shared front end serves another tenant's host name | 13.11.1-T6.2 |
| SB-16 | Every refusal is recorded once per destination and job as `sandbox_violation`, and the case attempt that caused it fails with `egress_refused`; the run continues. An attempt that goes round the enforcer is dropped and counted. | both | harness:check-network.sh prints the filter's decisions; the event type does not exist | type 11.1.1-T4.1; emitters 05.7.4-T2, 13.11.1-T6.2 |

`sandbox_violation` carries: organisation, project, run, job, attempt where known, class (`not_declared`, `non_public_address`, `platform_address`, `not_tunnel`, `unresolved`), destination host and port (never a path, query or header), count, time. It is a security event, not a log line with page content.

## 3. Resources and artifacts

Starting values for hosted jobs: 2 vCPU, 2 GiB, 512 processes, 1 GiB writable disk, 64 MiB of results, 15 minutes wall clock, two concurrent jobs per tenant.

| ID | Rule | Mode | Proof | Implementation check |
|---|---|---|---|---|
| SB-20 | CPU, memory and writable disk are capped outside the job (guest size, disk image size); a job that exceeds a cap ends or fails inside its own environment, and its results come out or are refused whole. Caps set inside the guest (process count, job memory) are a convenience that root in the guest can leave. | both | harness:check-limits.sh; test:sandbox/containerProof.test.ts (agent: CPU, memory, processes), limits.test.ts | 05.7.4-T2; 13.11.1-T5 |
| SB-21 | The wall clock is enforced outside the job and ends the whole environment, not one process. | both | harness:check-teardown.sh (wall clock); test:sandbox/containerProof.test.ts (wall clock), `packages/evidgate-agent/src/lease.test.ts` (abort on lease loss) | 05.7.4-T2; 13.11.1-T5.4 |
| SB-22 | Console and log output is bounded on the trusted side; endless output cannot fill the worker's disk or memory. | both | harness:check-limits.sh (console); the filter's log cap is not exercised; test:sandbox/containerArgs.test.ts (the agent keeps no container log) | 05.7.4-T2; 13.11.1-T5.5 |
| SB-23 | A machine that runs jobs keeps at least 4 GiB free, and two concurrent jobs do not slow each other beyond the measured bound in the spike report. | hosted | harness:check-limits.sh (memory samples, two-guest run) | 13.11.1-T12.1 |
| SB-24 | The job hands results out over a channel that is not the network. The trusted side accepts only regular files and directories with relative names inside a size cap that also charges every path component, unpacking without privilege and keeping nothing of an archive that fails. | hosted | harness:check-results.sh (hostile archives), run-job.sh (every check reads results this way) | 13.11.1-T5.5 |
| SB-25 | Only allow-listed artifact paths are collected, and they are published through the normal upload path after redaction; what cannot be made safe is withheld. The job holds no upload capability. | both | agent: `packages/evidgate-agent/src/collect/collect.test.ts` (allow list, links, pipe, swapped file, cap), `packages/evidgate-agent/src/delivery/hostileSpool.test.ts` (events redacted). File contents are not redacted or withheld; test:`packages/evidgate-agent/src/leak.test.ts` covers agent output | 05.7.4-T3; 13.11.1-T7, T9 |
| SB-26 | At most two jobs of one tenant run at once, and a project declares at most 10 origins. | hosted | none (the prototype's filter refuses to start with more than 10 origins; no check sends them) | 13.11.1-T2, T12 |

## 4. Teardown and logging

| ID | Rule | Mode | Proof | Implementation check |
|---|---|---|---|---|
| SB-30 | Normal end, timeout, kill switch, lease loss, a crashed VMM and a killed worker all leave no process, network namespace, tap device, writable disk or socket behind. | both | harness:check-teardown.sh (four of these paths); test:sandbox/containerProof.test.ts (abort at each step), cleanup.test.ts | 05.7.5-T1; 13.11.1-T5.6, T12.2 |
| SB-31 | The environment dies when its supervising worker stops confirming it is alive, without any cleanup code of that worker running. | hosted | harness:check-teardown.sh (worker killed with `SIGKILL`) | 13.11.1-T3.3 |
| SB-32 | A sweeper removes environments whose owner is gone after a restart of the host or the engine. | both | agent: test:sandbox/containerProof.test.ts (a restarted agent removes its own leftovers). Hosted: none, the prototype relies on the engine removing its container | 05.7.5-T1; 13.11.1-T5.6 |
| SB-33 | Teardown is verified and logged per job: what was destroyed, when, and any leftover, which blocks the next job on that machine. | both | harness:check-teardown.sh prints the leftover counts | 05.7.5-T1; 13.11.1-T5.6 |
| SB-34 | Escape and policy attempts are visible to an operator (SB-16) and never carry page content or credential values. | both | none | 11.1.1-T4.1; 13.11.1-T15 |

## 5. Verification

The rows above are the matrix: every rule names its proof or the task that owes it. A harness proof shows the rule is achievable on the measured machine. It is not evidence about product code: 05.7.4 and 08.4.3 (agent and replay) and 13.11.1-T14 (hosted) must repeat the assertion against what ships.

Rules with no proof today, in whole or in part: SB-05 (refusing a differing digest), SB-09 (a user per job), SB-10 (agent UDP, real uplink), SB-14 (agent), SB-15, SB-22 (filter log cap), SB-25, SB-26, SB-32 (hosted), SB-34. No hosted rule has a product proof; SB-16 and SB-33 have none in the agent either.
