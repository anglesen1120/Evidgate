# Evidgate compliance bundle

Version 0.1.0 · Status: draft · Date 2026-12-26

This is not legal advice. It has not been reviewed by counsel.

**This bundle is a draft and is not in force.**

Changelog

| Version | Date | Change | Counsel |
|---|---|---|---|
| 0.1.0 | 2026-12-26 | First draft bundle for counsel review. | not reviewed |

Nothing here is approved, and nothing here shows that Evidgate complies with any law. Legal readings marked `[INFERENCE]` or `[COUNSEL Qn]` are ours and unconfirmed. Questions are in `counsel-pack.vi.md`; the law list is `legal-register.md`.

## 1. What must exist before any signature or acceptance

1. A registered company. There is none today. Working assumption: a one-member limited liability company, customers in Vietnam only. No customer document may be signed or accepted before `[[COMPANY_NAME]]` is registered `[COUNSEL Q26]`.
2. Contact e-mails and a phone number: `[[SUPPORT_EMAIL]]`, `[[PRIVACY_EMAIL]]`, `[[SECURITY_EMAIL]]`, `[[SUPPORT_PHONE]]`.
3. A data protection person, `[[DPO_NAME]]`. Decree 356/2025 Art. 13 sets conditions for this person; whether the owner meets them after training is for counsel `[COUNSEL Q2]`.
4. Counsel review. No counsel is engaged today. Start with Q30 (scope) and Q33 (free trial), which decide whether public sign-up may open, then Q16 (copy of data in Vietnam) and Q27 (are self-registered testers consumers).
5. Every other placeholder filled: `[[COMPANY_ADDRESS]]`, `[[TAX_CODE]]`, `[[LEGAL_REP]]`, `[[EFFECTIVE_DATE]]`, `[[COURT_OR_ARBITRATION]]`, `[[LIABILITY_CAP]]`, `[[FREE_PLAN_LIMITS]]`.

## 2. Who these documents are for

The main path is an individual who finds Evidgate on social media, signs up alone and accepts `terms-of-service.vi.md` by click. We treat that person as a consumer under Law 19/2023/QH15 Art. 3.1 `[INFERENCE]` `[COUNSEL Q27]` ([consolidated text](https://datafiles.chinhphu.vn/cpp/files/vbpq/2026/12/180-vbhn-vpqh.signed.pdf), read 2026-12-26). `pilot-agreement.vi.md` is optional, for a company that asks for one.

Owner decisions of 2026-12-26: the first public offer is AI test case drafting, manual runs and reports; hosted runs come later; the company-pilot tasks leave the MVP. `[[FREE_PLAN_LIMITS]]` has to keep AI spend inside the owner's monthly budget, which is kept outside this folder.

A free trial of about 100 people with nothing sold changes little for personal data duties and may change the telecom ones `[COUNSEL Q33]`; see `legal-register.md` §1.1. Until Q30 and Q33 are answered, do not open public sign-up. Before then, show the product only with your own projects and invented data.

## 3. Before public sign-up opens

Law 24/2023/QH15 Art. 3.11 defines a cloud computing service as a telecom service, and Evidgate is SaaS that processes, stores and retrieves information. It is **probably** such a service `[INFERENCE]`. Then Law 24/2023 Art. 29.2 and Art. 41 and Decree 333/2026 Art. 16, 19 and 20 probably apply. Counsel must confirm `[COUNSEL Q30]`. Sources and the authority's answer are in `legal-register.md` §5. These duties speak of an enterprise.

1. Register or notify the service and publish its quality (Law 24/2023 Art. 29.2, 41).
2. Verify accounts at sign-up by Vietnamese mobile number, or personal ID where there is none. Not built.
3. Keep a log with account, login and logout time, IP and source port for at least 12 months. Not built: only IP and user agent are kept on the session, and the session is cleared after about 30 days.
4. Write the authority request procedure (Law 116/2025 Art. 25.2: 24 hours, 3 hours if urgent) `[COUNSEL Q19]`.
5. Decide where data lives; build the copy in Vietnam if counsel says so `[COUNSEL Q16]`.
6. Publish terms and privacy notice in Vietnamese, and build the acceptance step in §4.
7. Decide whether the website needs e-commerce notification `[COUNSEL Q22, Q28]`.
8. **AI for a single user.** Turning AI on needs two different people, except in a workspace with exactly one active member, who may approve their own request so that a person who signs up alone can use AI test case drafting. Counsel to confirm `[COUNSEL Q31]`.

The full ranked list, with filing deadlines, is `legal-register.md` §12.

## 4. Acceptance record the product must store (input for engineering)

No acceptance step exists in the product today. It needs:

- A box the person ticks; never ticked in advance. The account opens only after it (Law 122/2025 Art. 11.4).
- One record per accepted document: document id, version, language shown, SHA-256 of the exact text shown, time in UTC, user id, verified e-mail, IP address (and source port, see §3.3).
- The minimum-age declaration (18) `[COUNSEL Q32]`.
- The exact accepted text kept, viewable and downloadable by the user (Law 19/2023 Art. 38.1); a copy sent within 7 working days of a request (Art. 26).
- A new acceptance for a change that reduces rights, adds duties or adds a fee (terms clause 14.3).
- Records kept after the account is deleted. Law 122/2025 Art. 16.2 sets at least 3 years for platforms with online ordering (1 year for some small businesses) `[COUNSEL Q28]`.
- Consent to optional processing (marketing, and any consent the privacy notice relies on) is separate from acceptance of the terms.
- Law 19/2023 Art. 38.2 expects the contract to hold the consumer's name, address and phone. The product collects no address or phone `[COUNSEL Q29]`.

Sources: [Law 122/2025/QH15](https://congbaocdn.chinhphu.vn/180507251028987904/2026/1/27/122signed-17694826033991158478619.pdf), [Law 19/2023 consolidated](https://datafiles.chinhphu.vn/cpp/files/vbpq/2026/12/180-vbhn-vpqh.signed.pdf), read 2026-12-26.

## 5. What the terms rely on that the product does not do yet

| Terms clause | Today | What covers it until built |
|---|---|---|
| 1.6, 1.9, 14.3 | No acceptance step, age check or version record | Nothing. Build before sign-up opens. |
| 1.11, 9.6 | No phone verification, no source port, no sign-out log | The clauses apply only if the law requires it. |
| 2.5 | Uninvited people are refused at sign-in. No other limit exists. | Build, or restrict at the sign-in provider. |
| 4.2 | Free plan limits not decided or checked | Decide, then confirm enforcement. |
| 5.2 | No notice channel for planned stops | E-mail by hand, 3 working days ahead. |
| 8.4 | Screens say "Generated", they do not say "AI" | Add the AI notice (Decree 142/2026 Art. 16.2). |
| 9.9, 10.3, 12.4 | No delete route for account, workspace or project; no request intake | By hand on e-mail. No written deletion procedure exists. |
| 10.1 | Retention job and orphan sweeper run in dry run | The clause says so. |
| 10.2 | No whole-workspace export | Separate exports; other data on request. |
| 12.2, 14.1 | No mass notice tool | E-mail by hand. |
| 17.1 | No complaint register | Mailbox; acknowledge within 03 working days. |

## 6. Files

| File | Content |
|---|---|
| `terms-of-service.vi.md`, `.md` | Terms of service. The main document. |
| `pilot-agreement.vi.md`, `.md` | Optional company pilot: order form, success measures, data annex pointer. |
| `privacy-notice.vi.md`, `.md` | Privacy notice. |
| `dpa-template.vi.md`, `.md` | Data processing agreement template. |
| `sub-processors.vi.md`, `.md` | Sub-processor list. |
| `dpa-evidence.md` | Internal: evidence for the DPA security annex and the conditions not yet met. |
| `consent-redaction-stance.md` | Consent and redaction position. |
| `data-map.md` | What is stored, where, for how long. |
| `processing-impact-dossier.md`, `-template.md` | Processing impact dossier. |
| `transfer-dossier-process.md` | Cross-border transfer dossier process. |
| `legal-register.md` | Law by law: duty, state, gap. |
| `counsel-pack.vi.md` | Questions for counsel (Vietnamese). |
| `manifest.yaml` | Version, status and sign-off of each file. |

Customer documents exist in Vietnamese (`.vi.md`) and English with the same clause numbers.

## 7. Check

```
scripts/check-compliance-manifest.sh              # gate: fails until every required file is approved
scripts/check-compliance-manifest.sh --structure  # form only: headers, placeholders, markers, clause numbers, headings
scripts/check-compliance-manifest.sh --lint-dpa   # DPA section headings only
```

Exit 0 pass, 1 fail, 2 only an overdue review, 64 wrong usage. The gate is expected to fail today. It is not part of `scripts/verify.sh`.

To approve a file, after counsel review: fill its placeholders, close its `[COUNSEL Qn]` markers, replace the draft wording and draft status in its header, set `status: approved`, `counsel`, `approved_at` and `review_due` in `manifest.yaml`.
