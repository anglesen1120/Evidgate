# Data Processing Agreement (DPA) - Evidgate

**This document is a draft and is not in force.** It must be approved by a Vietnamese lawyer before use.

- Version: 0.1.0
- Status: draft
- Date: 2026-12-26
- This document is not legal advice and has not been reviewed by counsel. It is a draft for a Vietnamese lawyer.
- This agreement cannot be accepted or signed before [[COMPANY_NAME]] is registered. Until then, no personal data may be accepted under it.
- The Vietnamese version (`dpa-template.vi.md`) is the main text. Clause numbers are the same in both versions.
- Form of acceptance: this DPA is an annex to the Terms of Service or the Pilot Agreement. The Customer accepts it by click, together with the Terms, before the account is opened. A company may also sign a copy (signature block at the end).

## Changelog

| Version | Date | Change | Counsel |
|---|---|---|---|
| 0.1.0 | 2026-12-26 | First draft | not reviewed |

Legal sources (read 2026-12-26):

- PDPL: [Law 91/2025/QH15 on personal data protection](https://congbao.cdnchinhphu.vn/CongBaoCP/VanBan/2025/6/45578/57730-1-2025971-97291-2025-qh15.pdf), in force 2026-01-01.
- Decree 356: [Decree 356/2025/ND-CP](https://static3.luatvietnam.vn/uploaded/vietlawfile/2026/1/356_2025_nd_cp_160126121401.pdf) (English translation by LuatVietnam, not official ⚠️).
- [Law 116/2025/QH15 on cybersecurity](https://congbaocdn.chinhphu.vn/180507251028987904/2026/1/23/116signed-1769163678477753319408.pdf) and [Decree 333/2026/ND-CP](https://congbaocdn.chinhphu.vn/180507251028987904/2026/9/4/470335-1787890927_v1_1788486330_signed.pdf).
- [Law 24/2023/QH15 on telecommunications, Art. 3.10-3.11: the official answer of the Telecommunications Authority](https://mst.gov.vn/hoi-dap/dien-toan-dam-may-18189.htm) (published 2026-09-27) says that whether a service is cloud computing depends on its function, whether it is IaaS, PaaS or SaaS.
- [Law 19/2023/QH15 on consumer protection](https://datafiles.chinhphu.vn/cpp/files/vbpq/2026/12/180-vbhn-vpqh.signed.pdf) (consolidated text 180/VBHN-VPQH).
- [Law 122/2025/QH15 on e-commerce](https://congbaocdn.chinhphu.vn/180507251028987904/2026/1/27/122signed-17694826033991158478619.pdf).

That these provisions apply to Evidgate in the way this DPA says is our own reading `[INFERENCE]`, for counsel.

## 1. Parties and definitions

1.1 This DPA is between the person or organisation that opened an account ("Customer") and [[COMPANY_NAME]], address [[COMPANY_ADDRESS]], tax code [[TAX_CODE]], phone [[SUPPORT_PHONE]], e-mail [[SUPPORT_EMAIL]], represented by [[LEGAL_REP]] ("Evidgate"). The Customer may be an individual or a company. An individual who registers alone is treated as a consumer `[INFERENCE]`. [COUNSEL Q27]

1.2 "Personal data", "processing", "controller", "processor" and "data subject" have the meaning they have in the PDPL. "Terms" means the Terms of Service or the Pilot Agreement the Customer accepted. "Service" means the Evidgate service described in the Terms. "Evidence" means everything the Customer or its CI system sends to the Service, or that the Customer's users type in it: test results, logs, traces, screenshots, DOM snapshots, videos, request bodies, requirement content, test cases, manual run notes, bug reports and similar content, whether uploaded, sent by CI or typed in the Service.

1.3 This DPA starts on [[EFFECTIVE_DATE]] or on the day the Customer accepts it, whichever is later. Evidgate must not receive Evidence from a Customer before the Customer has accepted this DPA (PDPL Art. 37.2.a: a processor may receive personal data only after a contract exists). [COUNSEL Q4, Q5]

1.4 At sign-up, Evidgate shows this DPA before acceptance, lets the Customer download the accepted version, and keeps the version and the time of acceptance (Law 19/2023/QH15, Art. 26, 38.1). Evidgate keeps the accepted contract while it is in force and gives a copy within 7 working days of a request (Art. 26.2). Where online ordering exists, contract data stays accessible for at least 3 years, or at least 1 year for a micro business (Law 122/2025/QH15, Art. 16.2.b-c). [COUNSEL Q29]

## 2. Roles of the parties

2.1 For Evidence, the Customer is the controller and Evidgate is the processor. [COUNSEL Q3]

2.2 For the Customer's own account data (name, e-mail, sign-in data, session data), Evidgate is a controller. That processing is described in the Evidgate privacy notice and is not covered by this DPA. [COUNSEL Q3]

2.3 If the Customer is an individual who uploads only test data he or she invented, this DPA still applies, in case real personal data gets into the Evidence by mistake. How the controller duties apply to such a person is a question for counsel. [COUNSEL Q3, Q27]

2.4 Evidgate's person in charge of personal data protection: [[DPO_NAME]], e-mail [[PRIVACY_EMAIL]] (Decree 356 Art. 12.2.a, 12.3.a).

## 3. Subject matter, duration and purposes

3.1 Subject matter: Evidgate receives, stores, reads (parses), evaluates and shows the Evidence so that the Customer can see completeness and a release decision for its test runs.

3.2 Duration: from the start in clause 1.3 until the Evidence is deleted or returned under clause 14.

3.3 Purposes. Evidgate processes Evidence only to:
- store and show the Evidence to the Customer's own users;
- read the files, check their type and size, and compute the run result and decision;
- keep an audit record of who did what in the Customer's organisation;
- send Evidence-derived text to an AI provider, only when the Customer has switched AI on (clause 15.5);
- give support, only under a support grant the Customer approved (clause 7.2);
- keep the Service secure and find and fix faults.

3.4 Operations: collection, storage, reading, redaction of known secret patterns before an AI call, display, export, deletion.

## 4. Data and data subjects

4.1 Data subjects: people whose data may appear in Evidence, that is the Customer's staff and testers, and users or customers of the Customer's own system under test, if their data is present in test data.

4.2 Data types: whatever the Evidence contains. Evidgate does not look for personal data and does not know what the files hold. Expected: basic personal data only, such as names, e-mail addresses, phone numbers, ids or IP addresses in test data. The Customer must not upload sensitive personal data (PDPL Art. 2.3). [COUNSEL Q6]

4.3 Redacted test results: whether they are still personal data is open. [COUNSEL Q6]

## 5. Customer duties

5.1 The Customer has a lawful basis for the Evidence it sends, and gives data subjects the notices and obtains the consent the PDPL requires (PDPL Art. 9; Art. 37.1.a-b). Consent duties stay with the Customer.

5.2 The Customer sends only test or staging data. The Customer does not upload production data or real personal data of customers, users or staff to the Service. This is also a rule of the Terms.

5.3 Before upload the Customer masks, replaces or removes real personal data in its test data, for example with invented names and addresses. Evidgate hides some secret-shaped values in its own logs and before AI calls (Annex A, items A8 and A12). It does not promise to find personal data in Evidence and the Customer remains responsible.

5.4 If the Customer breaks clause 5.2, Evidgate may stop processing and delete the affected files, and tells the Customer. The Customer then deals with the data subjects and the authority as the law requires. Evidgate's own duties under this DPA continue.

5.5 The Customer gives lawful instructions, and answers data subjects' requests about Evidence (clause 11).

5.6 The Customer uses AI features only for data it is allowed to send to an AI provider, and only after the opt-in step of the Service (clause 15.5).

## 6. Instructions

6.1 Evidgate processes Evidence only on the Customer's documented instructions: this DPA, the Terms, and the Customer's use of the Service (web app, API, CLI). It does not use Evidence for its own purposes (PDPL Art. 37.2.b).

6.2 Evidgate tells the Customer if it thinks an instruction breaks the law, and may suspend that instruction until the Customer confirms.

6.3 Evidgate does not sell Evidence and does not share it, except with the sub-processors in clause 9 and as clause 12 allows.

## 7. Confidentiality

7.1 Everyone at Evidgate who can reach Evidence is bound by a confidentiality duty, by contract or by employment, and gets access only if needed for the Service. This duty continues after the work ends.

7.2 Through the product, Evidgate staff can read the content of a customer organisation only while a support grant is valid. An administrator of the Customer's organisation approves the grant. For Evidence it is read-only; a grant may also allow staff to change the billing plan or a usage limit. It has an expiry and can be revoked (Annex A, item A7). Without a grant, staff can see only a list of organisation identifiers and their status. The people who run the servers and the database can technically reach stored data; they do so only when needed to run the Service or to handle a security incident, and are bound by clause 7.1.

7.3 Evidgate asks for no access to the Customer's CI systems, repositories or production systems.

## 8. Security

8.1 Evidgate applies the measures in Annex A. Annex A lists only measures that exist in the product. On request, Evidgate shows evidence for each measure.

8.2 Cloud storage must be encrypted at rest and in transit, with strict access control (Decree 356 Art. 12.4). Evidgate will not accept Evidence into an environment in which encryption at rest and in transit is not in place and recorded in Annex A. [COUNSEL Q2]

8.3 Evidgate reviews and updates the measures when needed and does not lower the level of protection during the term (PDPL Art. 37.1.c, 37.2.c).

8.4 Evidgate prevents unauthorised collection of personal data from its systems and cooperates with the Ministry of Public Security and the competent authorities (PDPL Art. 37.2.d-e).

8.5 Once a year Evidgate assesses its own compliance with personal data protection rules and gives the Customer a short summary on request (Decree 356 Art. 12.3.d, if it applies to Evidgate as a cloud service provider). [COUNSEL Q2]

## 9. Sub-processors

9.1 The Customer agrees in general that Evidgate uses the sub-processors listed in Annex B and in `sub-processors.md` (the list has a version and a date).

9.2 Evidgate gives 30 days' notice before it adds or replaces a sub-processor, by e-mail to the Customer's account address and on the sub-processor list. [COUNSEL Q13]

9.3 The Customer may object within those 30 days on reasonable data protection grounds. Evidgate does not send the Customer's Evidence to the new sub-processor while the objection is open. If no solution is found within 30 days of the objection, either party may end the Service or the affected part of it, and clause 14 applies. The Customer then pays no cost for ending it and gets back any prepaid amount for the unused period. [COUNSEL Q13]

9.4 Evidgate may replace a sub-processor without 30 days' notice only if this is needed to protect security or because the provider stops the service. It then informs the Customer as soon as possible and clause 9.3 still applies.

9.5 Evidgate requires each sub-processor to follow personal data protection rules (Decree 356 Art. 12.3.b) and answers to the Customer for the sub-processor's acts (PDPL Art. 37.2.d). Annex B shows for each sub-processor whether a written data protection agreement is signed. "Not signed" means no such agreement exists yet and Evidgate relies on the provider's published terms, about which it makes no statement. [COUNSEL Q13, Q25]

## 10. Personal data breach

10.1 Evidgate tells the Customer without undue delay and at the latest 24 hours after Evidgate becomes aware of a personal data breach that affects the Customer's Evidence (PDPL Art. 23.1: the processor tells the controller promptly). The Customer's own 72-hour duty to notify the authority (PDPL Art. 23.1) therefore keeps most of its time. [COUNSEL Q12]

10.2 The notice contains what Evidgate knows (Decree 356 Art. 28.1): what happened (time, place, acts, parties, types and amount of data); contact of the person in charge of data protection; likely consequences; measures taken or proposed. If Evidgate does not know everything yet, it sends the notice in parts.

10.3 Evidgate helps the Customer to write the record of the breach and the notice to the authority (PDPL Art. 23.2; Decree 356 Art. 28.2, Form 08), and gives the ids, times and logs that it has.

10.4 The Customer decides whether and how to notify the authority and the data subjects. Evidgate notifies the authority itself only if the law requires this of Evidgate.

10.5 Evidgate acts at once to stop the breach and reduce its harm (PDPL Art. 23.4). Notices go to the security contact the Customer gives in the account or in the signature block; if none is given, to the account e-mail. A written breach procedure exists (Annex A, item A15).

## 11. Data subject requests

11.1 If a data subject asks Evidgate about Evidence, Evidgate does not answer on the merits. It forwards the request to the Customer within 1 working day. [COUNSEL Q10]

11.2 Evidgate helps the Customer to meet the deadlines of Decree 356 Art. 5. The Customer answers the data subject within 2 working days. When the Customer must ask a processor to act, it sends Evidgate a written instruction within 2 working days, stating the date it received the request. Evidgate carries out the instruction within these periods, counted from the day the Customer received the data subject's request:

| Request | Customer's own period | Period when Evidgate (processor) must act |
|---|---|---|
| withdraw consent, restrict, object | 15 days | 20 days |
| view, correct, provide | 10 days | 15 days for correction; 30 days for provision |
| delete | 20 days | 30 days |
| other protection measures | 15 days | 15 days |

[COUNSEL Q10]

11.3 The Decree allows one extension: 15 days for withdrawal, restriction, objection or protection measures; 10 days for access or correction; 20 days for deletion, provision or restriction. The Customer must give the data subject the reasons. Evidgate tells the Customer early if it needs more time.

11.4 Identity checks and the reply to the data subject are the Customer's job. Evidgate carries out these actions on the Customer's written instruction; it may do them by hand.

11.5 Evidgate keeps only the request id, the outcome and a ticket reference, without personal data. [COUNSEL Q11]

## 12. Requests from authorities

12.1 If the police or another authority asks Evidgate for Evidence, Evidgate checks that the request is genuine (in writing, by e-mail, by phone or in another confirmed form), comes from a body with power, and is limited to what the law requires. It tells the Customer first and gives only what is required, unless the law forbids telling the Customer. [COUNSEL Q19]

12.2 Evidgate is probably a cloud computing service, which is a value-added telecom service `[INFERENCE]`. If so, Law 116/2025/QH15, Art. 25.2.a-b, and Decree 333/2026/ND-CP, Art. 16, probably apply: user information to the specialised cybersecurity police unit within 24 hours of a confirmed request (3 hours in an urgent case), and blocking or removal within 24 hours (6 hours). Evidgate may then have to act without telling the Customer first. [COUNSEL Q19, Q30]

12.3 Evidgate cooperates with the competent authorities on personal data protection (PDPL Art. 37.2.e) and tells the Customer what it may.

## 13. Audit

13.1 Evidgate gives the Customer the information needed to check this DPA: Annex A, on request the evidence for each measure, the sub-processor list, and the summary under clause 8.5.

13.2 For an account without a paid plan or a signed agreement, the audit is a written questionnaire and the documents in clause 13.1, once a year. For other Customers: the Customer may audit once a year, or after a breach, with 30 days' notice, in working hours, itself or through an independent auditor bound by confidentiality. The audit does not reach other customers' data. A written questionnaire comes first. The Customer pays its costs, unless the audit finds a material breach by Evidgate.

13.3 The Customer can read its organisation's audit log in the Service (Annex A, item A5).

13.4 Evidgate cooperates with inspections by the competent authority.

## 14. Deletion and return

14.1 When the Service ends, or when the Customer asks in writing, Evidgate makes the Evidence available to the Customer for 30 days, in the format in which it holds it. Where the Service has no function to download all of it, Evidgate produces it by hand.

14.2 Evidgate deletes the Evidence from live systems within 30 days after the period in clause 14.1 ends, or within 30 days of the Customer's deletion instruction. Copies in backups expire at the end of the backup cycle, at most 30 more days later. Evidgate confirms in writing what was deleted and what was kept under clause 14.3. The confirmation never says "deleted everywhere". Evidgate may delete by hand. [COUNSEL Q14, Q17]

14.3 Legal hold. Evidgate keeps data it must keep by law or by an authority's order, only for that period and only for that purpose, and then deletes it. This includes the record of acceptance (clause 1.4). Decree 333/2026/ND-CP probably applies to Evidgate, to be confirmed by counsel. If so, it also includes: account data listed in Art. 19.1 (Art. 20.1: at least 24 months from a request) and the log of account, login and logout time, IP address and source port (Art. 16.6, 20.3: at least 12 months). [COUNSEL Q16, Q17, Q18, Q30]

14.4 Audit records are not erased one by one. They carry an opaque id of the actor, not a name, e-mail or IP address. They are kept as long as Evidgate keeps the audit log. [COUNSEL Q6, Q14]

## 15. Cross-border transfers and location

15.1 Location. Evidgate plans to run production in Amazon Web Services, region Singapore. The production environment and the copy in Vietnam are only planned. Annex C gives details.

15.2 A copy in Vietnam. Decree 333/2026/ND-CP, Art. 19.1-19.2, requires domestic enterprises that provide such services to store users' personal information and account data in Vietnam. This probably covers Evidgate, to be confirmed by counsel. As a cautious working design Evidgate plans a regular copy of the listed account data in Vietnam while production runs in Singapore. Whether such a copy is enough is open. [COUNSEL Q16, Q30]

15.3 Transfer dossier. Storing or processing data on a platform outside Vietnam is a cross-border transfer (PDPL Art. 20.1). The dossier has to be filed within 60 days of the first transfer (PDPL Art. 20.2; Decree 356 Art. 18.4, Form 01a/01b and 09). The Customer gives Evidgate the information it needs for the dossier. Evidgate plans to file one dossier for all flows in Annex C; a Customer that must also file gets the information it needs from Evidgate. Small-business relief does not apply to this filing. [COUNSEL Q8, Q20]

15.4 Evidgate does not move Evidence to another country except as Annex C says. Any other country needs the procedure in clause 9.

15.5 AI provider. Evidence-derived text goes to Anthropic (United States) only when the Customer's organisation has switched AI on through the opt-in step of the Service. That step needs a request by one member, approval by a different member and an acknowledgement that only test data may be sent. In an organisation with exactly one active member, that member may approve their own request [COUNSEL Q31]. Accepting this DPA does not switch AI on. AI is off by default. The provider is not live yet. Annex B shows whether a written data protection agreement with the AI provider is signed. Evidgate updates Annex B before the first AI call. [COUNSEL Q21, Q25]

## 16. Liability

16.1 Each party's liability under this DPA follows the Terms, including the cap in [[LIABILITY_CAP]]. Nothing in this DPA or the Terms limits or excludes a liability that the law does not allow to be limited, and nothing limits the right of a consumer to complain or sue (Law 19/2023/QH15, Art. 25.1-25.2). A processor answers to the controller for damage caused by the processing (PDPL Art. 37.2.d). [COUNSEL Q23]

16.2 The Customer answers for Evidence uploaded against clause 5.2 and for the data subjects' claims about it, to the extent the law allows.

## 17. Term, precedence and language

17.1 This DPA lasts as long as Evidgate holds Evidence, and ends when clause 14 is complete. The clauses on confidentiality, liability and deletion continue.

17.2 For personal data, this DPA prevails over the Terms. The law prevails over both.

17.3 Language. The Vietnamese version is the main text. If the Customer is a consumer and the versions differ, the version better for the consumer applies (Law 19/2023/QH15, Art. 23.2). For a company, the Vietnamese version prevails. [COUNSEL Q24]

17.4 Acceptance. The Customer accepts this DPA by click before the account opens (Law 122/2025/QH15, Art. 11.4). The Customer can read it before accepting, and can take a copy. If a term is read in two ways, it is read in the way better for a consumer (Law 19/2023/QH15, Art. 24). [COUNSEL Q4, Q29, Q24]

17.5 Changes. Changes to this DPA follow clause 14 of the Terms: a change that reduces the Customer's rights or adds duties applies only when the Customer accepts it. Annexes B and C change under clause 9.

17.6 Governing law: Vietnam. Disputes: [[COURT_OR_ARBITRATION]]. A consumer may also use the other routes the law gives (Law 19/2023/QH15, Art. 25.2). [COUNSEL Q35]

## 18. Annex A: Security measures

18.1 Measures in force today.

| Id | Measure |
|---|---|
| A1 | Tenant isolation in the database: every tenant table has row-level security tied to the organisation; a build check rejects a table without it; the database policies are checked again at start-up. |
| A2 | Request handlers declare the permission they need, apart from a short listed set of exceptions (such as creating an organisation or access with a token); an automated test fails otherwise. |
| A3 | Sign-in with Google, and with Microsoft only if switched on, using the authorization-code flow with PKCE, state and nonce. |
| A4 | Sessions are an opaque reference to a server-side record; the cookie is `__Host-` prefixed, HttpOnly, Secure, SameSite=Lax; idle and absolute lifetimes; a request-forgery token on changes. |
| A5 | Audit log per organisation, hash-chained; the application's database role cannot update or delete rows; a verification task checks the chain every six hours; the organisation can read its log. |
| A6 | Audit records hold an opaque actor id; the writer refuses fields such as e-mail, name, IP address and free text. |
| A7 | Support access: through the product, staff can read an organisation's content only under a grant approved by an administrator of that organisation; content access is read-only; the grant expires and can be revoked. |
| A8 | Secrets come from a secret provider, not from configuration files; secret-shaped values are masked in logs; a check rejects secret literals in the repository. |
| A9 | Web app policy: no inline script, Trusted Types, no framing. |
| A10 | Uploads: signed upload URLs that expire within 900 seconds; declared file type checked against the first bytes of the file; XML read with DTD processing off. |
| A11 | Ingest tokens are stored only as a keyed hash. |
| A12 | AI boundary: the model gets text only, with no tools or database access; secret redaction runs before a call; the answer must fit a fixed schema; AI needs the organisation's opt-in and a credit budget. |
| A13 | Unhandled and framework errors are answered with a fixed code and a secret-free message. |
| A14 | Build checks on dependencies: licence scan, vulnerability gate, SBOM, pinned CI actions. |
| A15 | A written breach procedure exists. |
| A16 | Limits on request size and rate. |
| A17 | The database set-up script for staging and production requires TLS to the database unless set otherwise. |

18.2 Only the measures in 18.1 are promised. Evidgate accepts no Evidence before encryption at rest and in transit, backups and a deletion procedure are in place and added to 18.1.

## 19. Annex B: Sub-processors

19.1 Full list with version and date: `sub-processors.md`. Summary at version 0.1.0:

| Sub-processor | Function | Location | Data | DPA status |
|---|---|---|---|---|
| Amazon Web Services | hosting, database, object storage (planned) | Singapore | Evidence, account data | not signed |
| Anthropic | AI model, only when AI is on (not live) | United States | redacted text derived from Evidence | not signed |
| Resend | e-mail sending (only when e-mail is switched on) | provider's location, to be confirmed | recipient address, message | not signed |
| Google | sign-in | provider's location, to be confirmed | sign-in identity | not signed |
| Microsoft | sign-in, only if switched on | provider's location, to be confirmed | sign-in identity | not signed |

19.2 Change process: clause 9.

19.3 Cloudflare is used only for the review stack and carries no customer Evidence. It is listed in `sub-processors.md`.

## 20. Annex C: Processing location and transfers

20.1 Processing in Singapore: all production processing (planned). Processing in Vietnam: a copy of listed account data (planned). Processing in the United States: AI calls, only if AI is on.

20.2 Instruction: the Customer instructs Evidgate to process Evidence in these places. Evidgate prepares the information for the transfer dossier (clause 15.3).

20.3 The Customer may not send production data or real personal data (clause 5.2). [COUNSEL Q25]

## Signature block (optional, for companies)

| | Customer | [[COMPANY_NAME]] |
|---|---|---|
| Name | | [[LEGAL_REP]] |
| Position | | |
| Date | | [[EFFECTIVE_DATE]] |
| Security contact for breach notices | | [[SECURITY_EMAIL]] |
