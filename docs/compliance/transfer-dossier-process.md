# Cross-border transfer: process and draft dossiers

**This document is a draft and is not in force.** It must be approved by a Vietnamese lawyer before use.

| Field | Value |
|---|---|
| Version | 0.1.0 |
| Status | draft |
| Date | 2026-12-26 |
| Notice | not legal advice, not reviewed by counsel. Nothing has been filed. |

## Changelog

| Version | Date | Change | Counsel |
|---|---|---|---|
| 0.1.0 | 2026-12-26 | First draft: process plus prefilled report contents for AWS Singapore, Anthropic and Resend (11.8.1 AC5). | not reviewed |

Sources, read 2026-12-26: Law 91/2025/QH15 Arts. 20, 22 (https://congbao.cdnchinhphu.vn/CongBaoCP/VanBan/2025/6/45578/57730-1-2025971-97291-2025-qh15.pdf); Decree 356/2025/ND-CP Arts. 7, 17, 18, 20, unofficial English translation ⚠️ (https://static3.luatvietnam.vn/uploaded/vietlawfile/2026/1/356_2025_nd_cp_160126121401.pdf).

## 1. What counts as a transfer

Law Art. 20.1: (a) personal data stored in Vietnam moved to storage abroad; (b) a person or organisation in Vietnam sends data to one abroad; (c) a platform outside Vietnam is used to process data collected in Vietnam. Art. 20.6.c exempts a data subject moving his own data. Whether a self-registered user's own sign-up falls in that exemption is not clear `[COUNSEL Q7]`. We plan as if it does not. `[INFERENCE]`

| Flow | Provider and place | Art. 20.1 case `[INFERENCE]` |
|---|---|---|
| F1 Database and object storage | AWS, Singapore | c |
| F2 Backup replication (place not decided) | AWS | c, and a second foreign copy if cross-region |
| F3 AI calls | Anthropic, United States ⚠️ | b and c |
| F4 E-mail | Resend, place not verified ⚠️ | b and c, if abroad |
| F5 Sign-in | Google or Microsoft | provider acts for itself; `[COUNSEL Q7]` |

## 2. Clock and steps

1. The first transfer starts a **60-day** clock (Law Art. 20.2; Decree Art. 18.4). Do not start a transfer without a dated record of it.
2. Before the first transfer: sign the transfer agreement with each recipient. It holds the contents of Decree Art. 7; for sensitive data add the measures of Art. 7.2.
3. Prepare the dossier: Form 09 report, copy of the transfer contract, protection policies (Art. 18.2).
4. File one original online, in person or by post, with Form 01a or 01b, within 60 days (Art. 18.4). The authority answers within 15 days (18.5); if incomplete, complete within 30 days (18.6).
5. Keep the dossier always available for inspection (Art. 18.4).
6. It is done once for the operating life and then updated (Law Art. 20.3, 22): every 6 months when something changed, and within 10 days for the cases of Decree Art. 20.2 (Forms 03a, 03b).
7. A new provider or new flow is a change.
8. File only after [[COMPANY_NAME]] is registered. Because the public offer starts the clock, registration comes first (legal-register.md §12).

Open: who files (we or the customer), and one dossier per provider or one in total `[COUNSEL Q8]`. We plan one dossier listing all flows.

Outside the 60-day filing, AI calls also record one row per sent attempt (`public.cross_border_transfer_evidence`, `migrations/0142_healing_optin.sql`). That record is not a dossier.

## 3. Report contents (Art. 18.3 a-i)

One table below covers all flows, in place of the one file per flow that plan task 11.8.1-T5.2 names.

Common values: transferor [[COMPANY_NAME]], [[COMPANY_ADDRESS]], tax code [[TAX_CODE]], representative [[LEGAL_REP]]; protection contact [[DPO_NAME]], [[PRIVACY_EMAIL]].

| Art. 18.3 | F1-F2 AWS (Singapore) | F3 Anthropic | F4 Resend (place not verified ⚠️) |
|---|---|---|---|
| a. Transferor, recipient, processor, other parties | Transferor as above. Recipient and processor: AWS entity and contact [OPEN]. Other: none. | Transferor as above. Recipient and processor: Anthropic entity and contact [OPEN]. | Transferor as above. Recipient and processor: Resend entity and contact [OPEN]. |
| b. Protection department and personnel, both sides | [[DPO_NAME]]; AWS contact [OPEN]. No person is designated yet. | [[DPO_NAME]]; Anthropic contact [OPEN]. | [[DPO_NAME]]; Resend contact [OPEN]. |
| c. Purpose, data types, activities, flow diagram | Hosting and storage of all data in data-map.md §3-§6. Flow: processing-impact-dossier.md §3.4. | Draft test cases and healing suggestions. Data: requirement title and body or document text, role-profile text, run note, failure context and locators, after pattern redaction. Flow: §3.4 of the impact dossier. | Send invitations, sign-in links and notices. Data: recipient address, message content, delivery events. |
| d. Consent and storage, deletion policy | Contract with the user; consent only where used. Windows in data-map.md. Artifact deletion is in dry run; no account deletion yet. | Two-person opt-in per organisation, for all or listed projects; acknowledgement that only test data is sent. Provider retention not verified ⚠️. | Contract with the user. Addresses blanked 30 days after a message is finished; rows deleted 90 days after creation. Provider retention not verified ⚠️. |
| dd. Security after transfer, measures, standards | Row-level security, role permissions, presigned URLs, audit log. Encryption at rest and in transit to be provisioned. No standard or certification claimed. | Redaction, secret scan, delimited customer text, output schema check, kill switch, spend cap (`docs/security/ai-boundary.md`). | Transport protection and access control [OPEN]. |
| e. System diagram and functions after receipt | AWS managed database (PostgreSQL), object storage, backups. Diagram: impact dossier §3.4. Exact services [OPEN]. | Provider API, text in and text out; no tool or repository access. Provider internals unknown ⚠️. | E-mail sending API. |
| g. Recipient's onward transfer procedure | From provider terms [OPEN] ⚠️. | From provider terms [OPEN] ⚠️. | From provider terms [OPEN] ⚠️. |
| h. Self-assessment results | legal-register.md §3-§4, as of 2026-12-26. | Same, plus: OI-11-21 does not require a provider agreement, transfer assessment or zero-retention terms before the first call. | legal-register.md §3-§4. |
| i. Recipient's protection level, risks, damage, mitigation | Recipient level: provider's published assurances, not reviewed ⚠️. Risks: foreign authority access, outage, deletion not reaching backups. Mitigation: encryption, contract, Vietnam copy of listed account data if counsel requires `[COUNSEL Q16]`. | Recipient level: not reviewed ⚠️. Risks: personal data in prompts (patterns do not catch names), provider retention, training use. Mitigation: redaction, opt-in, terms, user warning `[COUNSEL Q25]`. | Recipient level: not reviewed ⚠️. Risks: address disclosure, unknown place of storage. |

F5 (Google, Microsoft sign-in) is not in the table because the provider probably acts for itself `[COUNSEL Q7]`.

## 4. Customer test data and the AI provider

Customers are told to send test data only. That does not remove the transfer if personal data is sent anyway. Whether a transfer dossier is still needed when users may send only test data is open `[COUNSEL Q25]`.

## 5. Open before the first transfer

- Recipient legal entities and contacts for AWS, Anthropic, Resend.
- Transfer agreements (none signed).
- Data protection person designated.
- Vietnam copy decision.
- Date and record of the first transfer.
