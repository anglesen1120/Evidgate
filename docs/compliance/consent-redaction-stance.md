# Consent and redaction: our position

**This document is a draft and is not in force.** It must be approved by a Vietnamese lawyer before use.

| Field | Value |
|---|---|
| Version | 0.1.0 |
| Status | draft |
| Date | 2026-12-26 |
| Notice | not legal advice, not reviewed by counsel. |

## Changelog

| Version | Date | Change | Counsel |
|---|---|---|---|
| 0.1.0 | 2026-12-26 | First draft, one page (11.8.1 AC7). | not reviewed |

## 1. Roles and consent

- For test content, Evidgate is the **processor** and the user (or the user's organisation) is the controller. Consent duties for people whose data appears in that content sit with the controller (Law 91/2025/QH15 Art. 9.2, 9.4: voluntary, informed, per purpose, no bundling, silence is not consent). `[COUNSEL Q3]`
- For account data, Evidgate is the controller. Sign-up must inform the user and record acceptance. **Not built today.** `[COUNSEL Q27, Q29]`
- Consent to use of data is never a condition of the contract beyond what the service needs (Law 19/2023/QH15 Art. 25.14). `[COUNSEL Q27]`

## 2. What users may send

Test data only. No production or real personal data in test environments (owner decision OI-11-21). The product cannot enforce this.

## 3. Redaction: what is built

| Where | What | Default |
|---|---|---|
| Server, stored artifacts | Secret scan for three patterns: AWS access key id, private-key header, bearer token (`src/Modules/Evidgate.Modules.Evidence/Domain/SecretPatternScanner.cs`). Matches are counted; a project can reject such files. | scan on |
| Server, before any AI call | Pattern redaction of secrets, e-mail addresses, phone numbers and similar (`src/Modules/Evidgate.Modules.Healing/Application/RedactionRules.cs`); text that cannot be masked safely is refused. | always on |
| Reporter at source | Error summary strips terminal codes and URL credentials and queries; the page outline masks names that look like secrets, e-mail addresses or long numbers (`packages/adapter-playwright/`). | on |
| Project rules | Header, cookie, form-field and query-parameter rules the reporter applies (`migrations/0071_evidence_redaction_rule.sql`). | per project |

Redaction is on by default for the **known patterns above only**. It does not find names, addresses or other free text, and it does not blur screenshots or video. No document may promise more.

## 4. Sensitive artifacts

By default, traces, DOM snapshots, accessibility snapshots, patches and uploaded requirement documents and images are `sensitive`; screenshots, videos and raw reports are not, unless the test marks them or the project sets it (`src/Modules/Evidgate.Modules.Evidence/Domain/Artifact.cs`). A project may lower a default, through an audited setting; accessibility snapshots always stay `sensitive`. A file with a pending scan is served as sensitive. Reading a sensitive file needs the permission `artifact:read_sensitive`.

## 5. Artifacts to the AI provider

Off by default. AI needs an opt-in by two different people: one requests, another approves (`migrations/0142_healing_optin.sql`). An organisation with exactly one active member is the exception: that member approves their own request, and the record says so (`migrations/0214_healing_optin_sole_member.sql`). Counsel has not confirmed that a single consent suffices `[COUNSEL Q31]`. Only redacted text is sent; each attempt is recorded. A transfer abroad follows transfer-dossier-process.md.

## 6. What we do not claim

No certification, no full anonymisation, no guarantee that no personal data reaches storage or the AI provider.
