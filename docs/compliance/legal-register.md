# Legal register: laws, duties, what exists, gaps

**This document is a draft and is not in force.** It must be approved by a Vietnamese lawyer before use.

| Field | Value |
|---|---|
| Version | 0.1.0 |
| Status | draft |
| Date | 2026-12-26 |
| Notice | not legal advice, not reviewed by counsel. No row states that a duty is met. |

## Changelog

| Version | Date | Change | Counsel |
|---|---|---|---|
| 0.1.0 | 2026-12-26 | First draft for counsel (11.8.1). Covers data protection, cybersecurity, telecom, AI, consumer and e-commerce law. | not reviewed |

Marks: ⚠️ unverified or secondary source. `[INFERENCE]` our own reading. `[OPEN]` undecided. `[COUNSEL Qn]` question in counsel-pack.vi.md. All sources read 2026-12-26.

## 1. Where we stand

- No company is registered. No data protection person, contact e-mail, pilot customer or lawyer exists. Placeholders such as [[COMPANY_NAME]] stay.
- Owner direction of 2026-12-26: the service will be advertised on social media and individual people will sign up themselves. The main path is click-through acceptance, not a signed contract. Treat such users as consumers. `[INFERENCE]` `[COUNSEL Q27]`
- Working assumption for the company: a one-member limited liability company, Vietnamese users only.
- Our advice: register the company before any public sign-up. An unregistered person who runs the service answers with his own property. `[INFERENCE]` `[COUNSEL Q26]`
- Before any outside user, the product may be shown only with the owner's own projects and invented data.
- The owner plans to take the data protection role after training. Whether the owner meets the Decree 356 Art. 13 conditions is for counsel. Evidence of qualifications is kept outside the repository. `[COUNSEL Q2]`
- OpenCode Go is used only for the owner's own trial with invented data (owner decision, 2026-12-26). It is not a sub-processor and no customer data may go there: its terms, item 14, forbid making the service available to third parties (https://opencode.ai/legal/terms-of-service). The AI provider for real users stays Anthropic.
- Code state: no self sign-up, no acceptance record, no account deletion, retention job in dry run (see data-map.md).

### 1.1 What changes if the service is free (trial for about 100 people, nothing sold)

| Law | Effect of "free" `[INFERENCE]` |
|---|---|
| Data protection (Law 91/2025, Decree 356) | None found. It does not turn on price. 100 people is far below the 100,000 line of Decree 356 Art. 41. |
| Telecom (Law 24/2023) | Art. 10.1.a defines telecom service business as providing for profit (nhằm mục đích sinh lợi). A free trial may fall outside. A trial meant to lead to paid plans may not. `[COUNSEL Q33]` |
| Cybersecurity (Law 116/2025, Decree 333) | No exception for a free service found: a text search of Decree 333 for free or non-profit wording found none. The duties name enterprises. `[COUNSEL Q30, Q33]` |
| E-commerce (Law 122/2025) | Art. 14.1 notification needs online ordering. Whether a free click-through sign-up counts is open. `[COUNSEL Q28]` |
| Consumer protection, AI | Treat as applying. `[COUNSEL Q27, Q33]` |

Q30 and Q33 decide whether public sign-up may open.

## 2. How to read the tables

Applies: **yes**, **no**, or **counsel** (we cannot decide). Receiver: a task id or `owner`. "Exists today" names a real file or says "nothing".

## 3. Personal data: Law 91/2025/QH15 (in force 2026-01-01)

Source: https://congbao.cdnchinhphu.vn/CongBaoCP/VanBan/2025/6/45578/57730-1-2025971-97291-2025-qh15.pdf

| Art. | Duty | Applies | Exists today | Gap | Receiver | Trigger |
|---|---|---|---|---|---|---|
| 9 | Consent is voluntary, informed, per purpose, explicit; silence is not consent. | yes | nothing (sign-in only) | No notice, no consent screen, no record. | owner (no task yet) | Public sign-up |
| 14 | Delete on request and when the purpose ends, unless an exception applies. | yes | `src/Modules/Evidgate.Modules.Identity/Sessions/SessionCleanupTask.cs`, `src/Modules/Evidgate.Modules.Evidence/Application/Deletion/ArtifactRetentionTask.cs` (dry run) | No account or tenant deletion. | 11.9.2 | Each request |
| 17 | Transfer to a processor or third party under the law's cases. | yes | `docs/compliance/data-map.md` §7 | No signed processor terms with providers. | owner | Before real data |
| 20 | Cross-border transfer: impact dossier, filed within 60 days of the first transfer, once, then updated. | yes (AWS, Anthropic abroad; Resend once e-mail is on) `[INFERENCE]` | `migrations/0142_healing_optin.sql` (per-attempt record for AI) | Dossier not filed. | owner | 60 days after first transfer |
| 21 | Processing impact assessment, filed within 60 days of first processing; processor keeps it per contract. | yes | `docs/compliance/processing-impact-dossier.md` (draft) | Not filed; no company to file. | owner | 60 days after first processing |
| 22 | Update the dossiers every 6 months when changed; at once in the listed cases. | yes | nothing | No review calendar. | owner | 6 months; on change |
| 23 | Controller notifies the authority within 72 h when a violation may harm national security, public order, or a subject's life, health, honour or property; processor tells the controller promptly; make a record. | yes | `docs/runbooks/breach.md` (T2.4 open) | No named people, no rehearsal. | 11.9.1 | On a breach |
| 33.2 | Appoint a qualified data protection person or hire a service. | yes `[COUNSEL Q20]` | nothing | Nobody designated. | owner | Before real data |
| 37.1 | Controller duties: contract, breach notice, suitable processor, rights, liability. | yes (account data) | nothing (no contract in product) | No terms accepted by users. | owner | Public sign-up |
| 37.2 | Processor duties: contract before any data; process only as agreed; protect; cooperate with police. | yes (test evidence) `[COUNSEL Q3]` | nothing (no accepted processing terms) | No acceptance record. | owner | Before first data |
| 38 | Small and start-up firms may skip Arts. 21, 22, 33.2 for 5 years; not firms that provide processing services. | no `[INFERENCE]` `[COUNSEL Q20]` | nothing | We assume no relief. | owner | Now |
| 8 | Penalties: cross-border breaches up to 5% of last year's revenue; other breaches up to VND 3 billion; individuals half. | yes | nothing | Risk item. | owner | Ongoing |

## 4. Decree 356/2025/ND-CP (in force 2026-01-01; unofficial English translation ⚠️)

Source: https://static3.luatvietnam.vn/uploaded/vietlawfile/2026/1/356_2025_nd_cp_160126121401.pdf

| Art. | Duty | Applies | Exists today | Gap | Receiver | Trigger |
|---|---|---|---|---|---|---|
| 5 | Answer a request in 2 working days; view, correct or provide 10 days (with a processor: correct 15, provide 30); withdraw, restrict or object 15 (20); delete 20 (30); protective measures 15. All count from the controller's receipt of the request. | yes | nothing | No request intake or clock. | 11.9.2 | Each request |
| 7 | Transfer agreement holds the listed contents. | yes | nothing | No agreements. | owner | Before transfer |
| 12 | Cloud: contract duties; data encrypted at rest and in transit; strict access; provider self-assesses yearly; sub-contractors bound. | yes `[COUNSEL Q20]` | `src/BuildingBlocks/ObjectStorage/`, sealed columns in `migrations/0139_tracker_connection.sql` | Database and object-store encryption at rest is a provider setting that is not provisioned. No yearly assessment. | 10.5.1 / owner | Before real data; yearly |
| 13, 15, 16 | Qualification of the data protection person: degree, 2 years (13) or hired (15, 16). | yes | nothing | No written designation, no training. | owner | Before real data |
| 18 | Transfer dossier: Form 09, transfer contract copy, policies; Forms 01a/01b; 60 days. | yes | `docs/compliance/transfer-dossier-process.md` (draft) | Not filed. | owner | 60 days after first transfer |
| 19 | Impact dossier: Form 10, processing contract copy, policies; Forms 02a/02b; 60 days. | yes | `docs/compliance/processing-impact-dossier.md` (draft) | Not filed. | owner | 60 days after first processing |
| 20 | Update every 6 months in listed cases; within 10 days for others; Forms 03a/03b. | yes | nothing | No calendar. | owner | 6 months; 10 days |
| 28 | Breach notice contents; Form 08. The text also names a "third-party processor" among those who submit it (unofficial translation; check the Vietnamese text). | yes | `docs/runbooks/breach.md` | Form 08 mapping not checked by counsel. | 11.9.1 | On a breach |
| 41 | Relief (Art. 38) excluded for processing-service providers and from 100,000 or more data subjects (accumulated). | no relief now `[INFERENCE]` `[COUNSEL Q20]` | nothing | Count subjects from the start. | owner | Ongoing |

## 5. Cybersecurity, telecom: scope first

First question for counsel `[COUNSEL Q30]`: are these duties ours? Our reading: **probably yes**. `[INFERENCE]`

1. Law 24/2023/QH15 Art. 3.11: a cloud computing service is a telecom service that processes, stores and retrieves information through cloud computing. Evidgate is SaaS that does this.
2. The Telecommunications Authority answered on 2026-09-27 that Decree 163/2024/ND-CP Art. 5.2 makes it a value-added telecom service, decided by function, with no difference between IaaS, PaaS and SaaS: https://mst.gov.vn/hoi-dap/dien-toan-dam-may-18189.htm . The decree itself was not read ⚠️.
3. Decree 333 Art. 3.3 counts telecom services and telecom application services as services on telecom networks.
4. These duties speak of an enterprise. This is one more reason to have the company before public sign-up.

Every row below stays **applies: counsel**, with a cautious working design, never a settled duty.

### 5.1 Law 116/2025/QH15, cybersecurity (in force 2026-07-01)

Source: https://congbaocdn.chinhphu.vn/180507251028987904/2026/1/23/116signed-1769163678477753319408.pdf

| Art. | Duty | Applies | Exists today | Gap | Receiver | Trigger |
|---|---|---|---|---|---|---|
| 25.2.a | Verify identity at account registration; give user information to the police unit within 24 h (3 h urgent). | counsel `[COUNSEL Q19, Q30]` | Google or Entra sign-in: `src/Modules/Evidgate.Modules.Identity/Login/Google/GoogleLoginOptions.cs` | No phone or ID check; no request procedure. | owner | Each request |
| 25.2.b | Block or remove content within 24 h (6 h urgent); keep system logs. | counsel `[COUNSEL Q19, Q30]` | `docs/runbooks/kill-switch.md` | No takedown procedure for user content. | owner | Each request |
| 25.2.d | Store users' data, including IP, after service ends, for the period set by law. | counsel `[COUNSEL Q17, Q30]` | `migrations/0041_identity_user.sql` (`ip`) | Deleted 30 days after the session ends. | owner | Account closure |
| 25.3 | Store data in Vietnam for the period set by Government. | counsel `[COUNSEL Q16, Q30]` | nothing | No Vietnam copy. | owner | Before public sign-up |
| 26 | Data security measures, including cross-border checks. | counsel | `docs/security/threat-model-v1.md`, `docs/security/authorization-model.md` | No cross-border check procedure. | owner | Ongoing |

### 5.2 Decree 333/2026/ND-CP (gazette 499, 2026-09-04)

Source: https://congbaocdn.chinhphu.vn/180507251028987904/2026/9/4/470335-1787890927_v1_1788486330_signed.pdf

| Art. | Duty | Applies | Exists today | Gap | Receiver | Trigger |
|---|---|---|---|---|---|---|
| 16.2.a-b | Verify the user at registration with a Vietnamese mobile number; without one, personal ID or legal e-identification. | counsel `[COUNSEL Q30]` | nothing | No phone or ID field. We do not collect or promise one now. | owner | Sign-up |
| 16.2.d | Only verified accounts may post, share or use interactive features. | counsel `[COUNSEL Q30]` | `docs/security/authorization-model.md` | No "verified" state. | owner | Sign-up |
| 16.3 | Give user information on a valid request within 24 h (3 h urgent), with authenticated request and confidentiality. | counsel `[COUNSEL Q19, Q30]` | nothing | No procedure, no contact. | owner | Each request |
| 16.4, 16.5 | Block or remove illegal information within 24 h; suspend service on request. | counsel `[COUNSEL Q19, Q30]` | `docs/runbooks/kill-switch.md` | No user-content takedown path. | owner | Each request |
| 16.6 | System logs: account, login and logout time, IP, source port, posted-content log; retrievable 12 months. | counsel `[COUNSEL Q18, Q30]` | `migrations/0041_identity_user.sql` (IP, 30 days), `docs/adr/0012-observability-backend-and-retention.md` (logs 30 days) | Source port and logout not logged; windows too short. | owner | Before public sign-up |
| 18.1, 18.2 | Cooperate with the police unit; telecom, Internet, hosting, data-center and application-service firms block within 24 h. | counsel `[COUNSEL Q30]` | nothing | No procedure. | owner | Each request |
| 19.1, 19.2 | A domestic enterprise stores users' personal and account data (name, time of use, card data, e-mail, last login and logout IP, phone) in Vietnam; Art. 19.5 lets it choose the form. | counsel `[COUNSEL Q16, Q30]` | nothing | No Vietnam copy. | owner | Before public sign-up |
| 19.4 | Update the list of stored data. | counsel `[COUNSEL Q30]` | `docs/compliance/data-map.md` | None yet. | owner | On change |
| 20.1 | Keep that data at least 24 months, from a request until it ends. | counsel `[COUNSEL Q17, Q30]` | nothing | Conflicts with 30-day deletion (OI-11-10). | owner | On request |
| 20.3 | Keep system logs at least 12 months. | counsel `[COUNSEL Q17, Q30]` | nothing (ADR default 30 days) | Conflicts with 30-day logs and unbuilt 12-month audit (OI-11-11). | owner | Before public sign-up |

### 5.3 Law 24/2023/QH15, telecom (consolidated 135/VBHN-VPQH)

Source: https://datafiles.chinhphu.vn/cpp/files/vbpq/2026/9/135-vbhn-vpqh.signed.pdf . Its amendment by Law 20/2026/QH16 takes effect 2027-03-01 and was not reviewed ⚠️. Decree 163/2024/ND-CP, which details it (including the quality publication rule), was not read ⚠️.

| Art. | Duty | Applies | Exists today | Gap | Receiver | Trigger |
|---|---|---|---|---|---|---|
| 3.10-3.11 | Definitions: cloud computing and cloud computing service (a telecom service). | counsel `[COUNSEL Q30]` | nothing | Classification of a test-management SaaS unconfirmed. | owner | Before public sign-up |
| 29.2.a, 41 | Cloud service firms register or notify before providing. | counsel `[COUNSEL Q30]` | nothing | Not filed. The text names enterprises. | owner | Before providing |
| 29.2.i | Publish the quality of the service. | counsel `[COUNSEL Q30]` | nothing | No published quality statement. | owner | Before providing |
| 29.2.c, 20.4 | Register the standard-form contract under consumer law. | counsel `[COUNSEL Q30]` | nothing | Not registered. | owner | Before public sign-up |
| 29.2.b, 29.2.đ, 29.2.g | Follow cybersecurity and data-protection law; no access to or monitoring of user data without consent or lawful request. | counsel `[COUNSEL Q30]` | `docs/security/authorization-model.md`, `migrations/0115_identity_support_grant.sql` (customer-approved staff access) | No written statement of this in the terms. | owner | Public sign-up |
| 29.2.h | Store and manage user information given at contract conclusion. | counsel `[COUNSEL Q30]` | nothing | Rules in a decree not read. | owner | Sign-up |
| 42.3 | Exemption from licence, registration and notification for those who lease transmission lines to provide telecom application services. | counsel `[COUNSEL Q30]` | nothing | Not analysed. | owner | Before public sign-up |

## 6. Artificial intelligence: Law 134/2025/QH15 (in force 2026-03-01), Decree 142/2026/ND-CP

Sources: https://congbaocdn.chinhphu.vn/180507251028987904/2026/1/26/l134signed-176941401701024378539.pdf ; https://congbaocdn.chinhphu.vn/180507251028987904/2026/5/18/469480-1778814202_v1_1779067280_signed.pdf

| Art. | Duty | Applies | Exists today | Gap | Receiver | Trigger |
|---|---|---|---|---|---|---|
| Law 7.3 | No AI data processing against data, cybersecurity or IP law. | yes | `docs/security/ai-boundary.md` | Depends on §3-§5. | owner | Ongoing |
| Law 9, 10; D.142 6, 9 | The provider classifies the system before use. Medium or high risk must be notified. | counsel `[COUNSEL Q21]` | nothing | No classification file. Our reading: low risk (D.142 Art. 9.3.b, c) `[INFERENCE]`. | owner | Before AI is offered |
| Law 11.1; D.142 16.2 | Users know they deal with AI; give purpose, scope, conditions, limits; keep records. | yes | `apps/web/projects/console/src/app/ai-settings/ai-settings.page.html` (names Anthropic) | No in-product notice of AI output and limits. | owner | Before AI is offered |
| Law 11.3; D.142 18 | A deployer labels AI content given to the public where it can mislead. | counsel `[COUNSEL Q21]` | nothing | Internal drafts only today `[INFERENCE]`. | owner | If published |
| Law 12 | Detect and fix incidents; report serious ones. | yes | `docs/runbooks/kill-switch.md`, `docs/runbooks/healing-llm-provider.md` | No AI incident report path. | owner | On incident |
| D.142 16.6 | A provider that builds on another's model agrees with it on technical information. | counsel | nothing | No agreement read. | owner | Before AI is offered |

## 7. Consumers: Law 19/2023/QH15, consolidated 180/VBHN-VPQH (2026-12-11)

Source: https://datafiles.chinhphu.vn/cpp/files/vbpq/2026/12/180-vbhn-vpqh.signed.pdf . Parts of Arts. 23 and 37 change from 2027-07-01 (Law 27/2026/QH16) ⚠️ not reviewed. Whether self-registered users are consumers is open (Art. 3.1: use for consumption, not commercial purposes).

| Art. | Duty | Applies | Exists today | Gap | Receiver | Trigger |
|---|---|---|---|---|---|---|
| 15-20 | Protect consumer information; notify before collection; honour view, correct, delete requests. | counsel `[COUNSEL Q27]` | nothing | Titles reviewed only; contents not analysed ⚠️. | owner | Public sign-up |
| 23.2 | Vietnamese, clear. If versions differ, the one better for the consumer applies. | counsel `[COUNSEL Q24, Q27]` | nothing | Drafts exist in docs/compliance; none published. | owner | Public sign-up |
| 23.3 | Standard-form contract holds the items a to l (parties, service, price, payment, supply, rights, data duty, termination, force majeure, disputes, time and term). | counsel `[COUNSEL Q27]` | nothing | Company details and price missing. | owner | Public sign-up |
| 24 | Read ambiguity in the consumer's favour. | counsel | nothing | Drafting rule. | owner | Drafting |
| 25 | Forbidden clauses, such as cutting lawful liability, changing terms without an exit right, silent renewal, forced data consent. | counsel `[COUNSEL Q23, Q27]` | nothing | Terms must be checked line by line. | owner | Before publishing |
| 26 | Give time to study; publish on the site before signing; keep the contract; if the consumer's copy is lost or damaged, give a copy within 7 working days of a request. | counsel `[COUNSEL Q27]` | nothing | No publication, storage or copy path. | owner (no task yet) | Public sign-up |
| 37.1 | Remote sales: show name, address, phone, business number or personal tax code, fees, complaint process. | counsel `[COUNSEL Q27]` | nothing | No company. | owner | Public sign-up |
| 38.1, 38.2 | Show the contract, record agreement, let the user review and download the accepted copy; the contract names the consumer's name, address and phone. | counsel `[COUNSEL Q29]` | nothing | No acceptance flow; sign-in gives no address or phone. | owner (no task yet) | Public sign-up |
| 38.3 | If information was wrong or missing, the consumer may leave within 30 days. | counsel | nothing | Exit and refund path. | owner | Paid plans |

## 8. E-commerce: Law 122/2025/QH15 (in force 2026-07-01), Decree 248/2026/ND-CP

Sources: https://congbaocdn.chinhphu.vn/180507251028987904/2026/1/27/122signed-17694826033991158478619.pdf ; https://congbaocdn.chinhphu.vn/180507251028987904/2026/7/18/469983-1784195076_v1_1784336573_signed.pdf . Whether a free service is e-commerce (Art. 3.1: commercial activity) is open.

| Art. | Duty | Applies | Exists today | Gap | Receiver | Trigger |
|---|---|---|---|---|---|---|
| 11.1, 11.2; D.248 4-6 | Publish operator information, privacy policy, rights and duties, complaint method, in clear Vietnamese. | counsel `[COUNSEL Q22, Q28]` | drafts in docs/compliance | Not published. | owner | Public sign-up |
| D.248 5 | Privacy policy holds: purpose and scope, use, storage period, who accesses, security, how to view or correct, delete or restrict, and complain. | counsel `[COUNSEL Q28]` | draft privacy files in docs/compliance | Check against this list. | owner | Public sign-up |
| 11.4 | The user agrees to the published items before the account opens. | counsel `[COUNSEL Q28]` | nothing | Sign-up and acceptance not built. | owner (no task yet) | Public sign-up |
| 11.3 | With online ordering: publish price, payment, service supply, termination, refund. | counsel | nothing | No paid plans yet. | owner | Paid plans online |
| 14.1 | A direct platform with online ordering notifies the authority before operating. Online ordering means an e-contract is concluded on the platform (Art. 3.8). | counsel `[COUNSEL Q28]` | nothing | Not notified. A free click-through sign-up may count. | owner | Before paid online sign-up, or earlier if counsel says |
| 16.1.d | Keep information on services reachable at least 1 year. | counsel | nothing | No archive of published versions. | owner | Publishing |
| 16.2.b, c | Keep contract data reachable 3 years; 1 year for an innovative start-up or micro firm (up to 5 years from founding). | counsel `[COUNSEL Q28, Q29]` | nothing | Nothing stores the accepted contract. | owner | First acceptance |

## 9. Penalties decree

Decree 330/2026/ND-CP was not read. Only a secondary English summary is known ⚠️ secondary: https://lexdata.vn/en/legal-documents/decree-330-2026-nd-cp/ . The caps in the law (Art. 8, §3) are the only amounts used here.

## 10. Residency options (decision O3)

Owner choice of 2026-12-26: AWS, Singapore. AWS has no Vietnam region. An AWS account exists and has run a review host in Singapore (now stopped). No production environment exists. The owner must confirm that no customer data was stored there; if the review host held personal data of real reviewers, it could start the 60-day transfer clock `[COUNSEL Q8]`. `DECISIONS.md` §8 still shows O3 as open. Before any outside user, the product may be shown only with the owner's own projects and invented data.

| Option | For | Against |
|---|---|---|
| A. Singapore production plus a Vietnam copy of the Art. 19.1 account data (working design, `[INFERENCE]`) | Keeps the AWS choice and managed services; meets a cautious reading of Art. 19 without moving production. | Not designed or built; sufficiency unconfirmed `[COUNSEL Q16]`; two places to delete and secure; transfer dossier still needed. |
| B. All data with a Vietnam provider (VNG, GreenNode were named for a spike in `DECISIONS.md` §8) | Storage duty is easier to show; no cross-border storage. | Not spiked; database recovery, object-store parity and cost unmeasured (`plans/features/10-operations/10.8.1-decision-memo-no-vendor-chosen.md`); AI call still crosses the border. |
| C. Singapore only, no copy, relying on counsel saying Art. 19 does not apply | Simplest and cheapest. | If counsel says it applies, the duty is unmet; hard to add later. |

## 11. Conflicts and open gaps

| ID | Gap | Receiver |
|---|---|---|
| G1 | 30-day end-to-end deletion (OI-11-10, not built) against 24-month storage (D.333 Art. 20.1) and contract data retention. Terms need a legal-hold exception; product needs a decision. `[COUNSEL Q17]` | owner |
| G2 | "No IP in logs" (OI-11-04) against login IP and source-port logs (D.333 Art. 16.6). `[COUNSEL Q18]` | owner |
| G3 | Audit window 12 months (OI-11-11) not built; `audit_log` has no purge path. | owner |
| G4 | No police-request procedure (24 h, 3 h urgent). `[COUNSEL Q19]` | owner |
| G5 | Retention job and orphan sweeper in dry run. | 06.4.1 follow-up, owner |
| G6 | No self sign-up, acceptance record, account deletion or data-request intake. | 11.9.2; owner (no task yet) |
| G7 | AI opt-in needs two different people; a workspace with exactly one active member may approve its own request. Counsel to confirm that this is enough. `[COUNSEL Q31]` | owner (product decision) |
| G8 | OI-11-21: no provider agreement, transfer assessment or zero-retention terms required before the first AI call, against Art. 20 and Art. 37.2 duties. `[COUNSEL Q25]` | owner |

## 12. Ranked action lists

### 12.1 Before the first customer data (public sign-up is the first customer data)

1. Register the company (our advice; the telecom and cybersecurity duties speak of an enterprise) `[COUNSEL Q26]`.
2. Set up contact e-mails on the company domain: [[PRIVACY_EMAIL]], [[SUPPORT_EMAIL]], [[SECURITY_EMAIL]].
3. Designate the data protection person: own, after training (Decree 356 Art. 13), or hired (Art. 15-16).
4. Get counsel review of this pack, starting with Q30 and Q33 (may sign-up open), then Q16 (residency) and Q27 (consumers).
5. Settle the telecom and Decree 333 answer. Unless counsel says otherwise: register or notify the cloud service, publish its quality, write the police-request procedure `[COUNSEL Q30, Q19]`.
6. Verify users at sign-up by Vietnamese mobile number, or personal ID where there is none `[COUNSEL Q30]`.
7. Keep a 12-month log with account, login and logout time, IP and source port `[COUNSEL Q30, Q18]`.
8. Decide residency; build the Vietnam copy if counsel says so.
9. Publish terms and privacy notice in Vietnamese. Build sign-up with acceptance before the account opens, a downloadable accepted copy, and a record of version, hash, time, account and IP `[COUNSEL Q29]`.
10. Build account deletion and data-request handling; switch the retention jobs on.
11. Decide e-commerce notification before any paid online plan `[COUNSEL Q28]`.
12. Set a minimum age rule `[COUNSEL Q32]`.
13. Add the in-product AI notice; decide solo-user AI opt-in.
14. Sign processor terms with AWS, Anthropic and Resend; switch encryption at rest on.
15. Finish the breach runbook (T2.4) and run a rehearsal; penetration test (OI-11-23).

### 12.2 Within 60 days after the first processing or transfer

1. File the processing impact dossier (Form 10, with 02a/02b).
2. File the transfer dossier (Form 09, with 01a/01b) for AWS, Anthropic and Resend (when e-mail is switched on).

### 12.3 Recurring: 6-monthly, yearly, on change

1. Every 6 months from first filing, update the dossiers if anything changed (Decree 356 Art. 20).
2. Within 10 days of an Art. 20.2 change, update the dossiers.
3. Yearly: cloud compliance self-assessment (Art. 12.3.d), breach rehearsal (our proposal), review of this register.
4. When the data-subject count nears 100,000, check the effect on duties (Art. 41).
