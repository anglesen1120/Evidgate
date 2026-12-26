# Processing impact dossier (Evidgate's own)

**This document is a draft and is not in force.** It must be approved by a Vietnamese lawyer before use.

| Field | Value |
|---|---|
| Version | 0.1.0 |
| Status | draft |
| Date | 2026-12-26 |
| Notice | not legal advice, not reviewed by counsel. Not filed with any authority. |

## Changelog

| Version | Date | Change | Counsel |
|---|---|---|---|
| 0.1.0 | 2026-12-26 | First draft, prefilled from data-map.md. Headings follow Decree 356/2025/ND-CP Art. 19.3 and Law 91/2025/QH15 Art. 21. | not reviewed |

Sources, read 2026-12-26: Law 91/2025/QH15 Art. 21 (https://congbao.cdnchinhphu.vn/CongBaoCP/VanBan/2025/6/45578/57730-1-2025971-97291-2025-qh15.pdf); Decree 356/2025/ND-CP Art. 19, unofficial English translation ⚠️ (https://static3.luatvietnam.vn/uploaded/vietlawfile/2026/1/356_2025_nd_cp_160126121401.pdf).

Marks: ⚠️ unverified. `[INFERENCE]` our reading. `[OPEN]` undecided. `[COUNSEL Qn]` question in counsel-pack.vi.md.

## 0. How this dossier is used

- A controller, or a controller and processor, prepares it from the first day of processing, keeps it available and sends one original within 60 days (Art. 21.1; Decree Art. 19.1, 19.4). A processor prepares and keeps it as agreed with the controller (Art. 21.3).
- Filing is made with Form 10 (report) and Form 02a or 02b, a copy of the processing contract and the protection policies (Decree Art. 19.2, 19.4). The forms are not reproduced here.
- It cannot be filed before [[COMPANY_NAME]] is registered.
- Evidgate provides a processing service, so we assume the small-business relief of Art. 38 does not apply (Decree Art. 41) `[INFERENCE]` `[COUNSEL Q20]`.

## 1. Parties and contacts (Art. 19.3.a)

| Party | Role | Name and contact |
|---|---|---|
| Evidgate operator | Controller of account data; processor of users' test content `[COUNSEL Q3]` | [[COMPANY_NAME]], [[COMPANY_ADDRESS]], tax code [[TAX_CODE]], representative [[LEGAL_REP]], [[PRIVACY_EMAIL]] |
| Self-registered users | Data subjects for their account data; controller of the test content they upload `[COUNSEL Q27]` | per account |
| AWS | Processor (hosting, database, object storage, backups), planned | contract terms not read ⚠️ |
| Anthropic | Processor (AI calls) | provider terms not read ⚠️ |
| Resend | Processor (e-mail) | terms not read ⚠️ |
| Google, Microsoft (sign-in) | Act for their own purposes `[INFERENCE]` | n/a |

## 2. Data protection personnel (Art. 19.3.b)

[[DPO_NAME]], [[PRIVACY_EMAIL]]. Nobody is designated yet. A written designation is needed (Decree Art. 13). A hired person or organisation is the alternative (Art. 15, 16). Third parties' contacts: [OPEN].

## 3. Purposes, data types, activities and flow (Art. 19.3.c)

### 3.1 Purposes

| Purpose | Data | Legal basis we rely on `[COUNSEL Q3, Q27, Q34]` |
|---|---|---|
| Create and keep an account; sign in | name, e-mail, identity-provider subject, last login | contract with the user |
| Run the service: requirements, test cases (including AI drafts), manual runs, reports | content the user enters or uploads; executor and author ids | contract with the user |
| Security, abuse limits, audit | session IP and user agent, hashed client address, audit actor id | legal duty and contract |
| E-mail notices and invites | e-mail address | contract |
| Legal duties (logs, authority requests) once confirmed | login and logout time, IP, source port, phone number (not collected today) `[COUNSEL Q30]` | legal duty |

Consent is not the basis for the core service. Where consent is used, it is per purpose and explicit (Law Art. 9.4).

### 3.2 Data types

Account data, sign-in and network data, content written or uploaded by users (may contain other people's data), audit ids. No special-category (sensitive) personal data is wanted. Users are told not to upload production or real personal data (OI-11-21). The product cannot enforce that.

### 3.3 Activities and storage

The full list of stores, fields and retention is in data-map.md §3-§7.

### 3.4 Flow

```mermaid
flowchart LR
  U[User in Vietnam] -->|sign in| G[Google or Microsoft]
  U -->|web, API| S[Evidgate app and database, AWS Singapore planned]
  S --> O[Object storage, AWS Singapore planned]
  S --> B[Backups, AWS, place not decided]
  S -->|redacted text, after two-person opt-in| A[Anthropic API]
  S -->|recipient address| R[Resend]
  S -.->|copy of account data, not built| V[Store in Vietnam]
```

## 4. Necessity and proportionality (Art. 21 heading)

| Question | Answer |
|---|---|
| Is each data type needed? | E-mail and identity id are needed to sign in. IP and user agent are needed for session security. Content is the product. A phone number is **not** needed for the product; it may be needed by law `[COUNSEL Q30]`. |
| Minimisation | Magic-link and invite secrets stored as keyed hashes or sealed and swept in 24 h. Audit holds ids, not e-mail or names. Logs hold ids and route templates (ADR 0012). |
| Less intrusive option considered | AI is off by default and needs two different people to turn it on; only the single active member of a workspace may approve their own request `[COUNSEL Q31]`. |
| Storage limitation | Sessions 30 days after end; e-mail addresses in the outbox cleared 30 days after sending; artifacts 14 days by default. The artifact job runs in dry run, so this is not yet effective. |

## 5. Consent, storage, deletion and destruction (Art. 19.3.d)

- Consent: nothing records it today. A sign-up screen with acceptance is not built. See consent-redaction-stance.md.
- Storage windows: data-map.md §3-§6.
- Deletion: automated cleanup for sessions, magic links, notifications and idempotency records. Artifact retention job exists in dry run. No account deletion, no tenant erasure, no deletion that reaches backups.
- Legal retention duties may stop a deletion; this needs a legal-hold rule (not built) `[COUNSEL Q17]`.
- Deletion requests: the deadlines of Decree Art. 5 (reply in 2 working days, delete in 20 days, 30 with a processor). No intake is built.

## 6. Security measures, system design and standards (Art. 19.3.dd)

| Measure | State |
|---|---|
| Sign-in through an identity provider (PKCE for Google); no passwords stored | built |
| Tenant isolation in the database (row-level security) and role permissions | built; `docs/security/authorization-model.md` |
| Tamper-evident audit log | built; `migrations/0015_identity_audit_log.sql` |
| Secret scan and pattern redaction before AI calls | built; `docs/security/ai-boundary.md` |
| Object access by short-lived presigned URL | built; 900 s default |
| Encryption in transit | required by design; production not provisioned |
| Encryption at rest | provider setting, not provisioned |
| Backups and restore drill | planned, not done (10.5.1) |
| Penetration test | required before real pilot data (OI-11-23), not done |
| Breach runbook | `docs/runbooks/breach.md`, partial |

System design: the flow in §3.4 and `plans/11-security-compliance.md`. Threats: `docs/security/threat-model-v1.md`. No external standard or certification is claimed.

## 7. Compliance self-assessment (Art. 19.3.e)

Self-assessment, not an audit. Current position per duty: legal-register.md §3-§8. Summary: contract with the user before processing is not yet possible; rights handling is not built; impact and transfer dossiers are not filed; no data protection person.

## 8. Risk assessment and mitigation (Art. 19.3.g)

Likelihood and severity are our own scale `[INFERENCE]`: low, medium, high.

| # | Risk | Likelihood | Severity | Mitigation now | Mitigation planned |
|---|---|---|---|---|---|
| R1 | A user uploads real personal or secret data in test content | high | medium | secret scan, sensitive classes, `artifact:read_sensitive` | upload warning, terms prohibition, deletion request path |
| R2 | Data kept longer than promised | high (retention in dry run) | medium | none | switch retention on; test it |
| R3 | Cross-tenant access | low | high | row-level security, tests | penetration test |
| R4 | Data leaks through the AI call | medium | medium | two-person opt-in, redaction, delimiting | provider terms, zero-retention `[COUNSEL Q25]` |
| R5 | Foreign transfer not filed | high now | medium | none | file within 60 days (transfer-dossier-process.md) |
| R6 | Staff access to user data | low | high | support grant approved by the customer, 72 h cap | staff records window |
| R7 | Account takeover | medium | medium | identity provider, session revocation | [OPEN] |
| R8 | Authority request not answered in time (24 h, 3 h urgent) | medium | high | none | police-request procedure `[COUNSEL Q19]` |

## 9. Update

Update every 6 months from the first filing if anything changed, and within 10 days for the cases of Art. 20.2 (Decree 356 Art. 20), with Form 03a or 03b. Sign-off: [[LEGAL_REP]], date [[EFFECTIVE_DATE]].
