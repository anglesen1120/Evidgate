# Processing impact dossier: template for a user of Evidgate

**This document is a draft and is not in force.** It must be approved by a Vietnamese lawyer before use.

| Field | Value |
|---|---|
| Version | 0.1.0 |
| Status | draft |
| Date | 2026-12-26 |
| Notice | not legal advice, not reviewed by counsel. A template is not a filed dossier. |

## Changelog

| Version | Date | Change | Counsel |
|---|---|---|---|
| 0.1.0 | 2026-12-26 | First draft. Fill-in version of the headings in Decree 356/2025/ND-CP Art. 19.3. | not reviewed |

Use this only if **you** decide why and how personal data is processed, for example when your test data holds real people's data. An individual who sends only invented test data may have nothing to file `[COUNSEL Q9]`. Do not upload production or real personal data to Evidgate.

Source: Decree 356/2025/ND-CP Art. 19, unofficial translation ⚠️ (https://static3.luatvietnam.vn/uploaded/vietlawfile/2026/1/356_2025_nd_cp_160126121401.pdf), read 2026-12-26. Filing uses Form 10 with Form 02a or 02b, within 60 days of starting (Art. 19.4); this file does not reproduce the official forms.

Fill every `______`. Facts about Evidgate are pre-filled; check them against the current privacy notice.

## 1. Parties and contacts (Art. 19.3.a)

| Party | Name, address, contact |
|---|---|
| You (controller) | ______ |
| Evidgate (processor) | [[COMPANY_NAME]], [[COMPANY_ADDRESS]], [[PRIVACY_EMAIL]] |
| Evidgate sub-processors | AWS (hosting), Anthropic (AI, only if you turn it on), Resend (e-mail) |
| Other third parties | ______ |

## 2. Data protection contacts (Art. 19.3.b)

| Party | Person or department | Contact |
|---|---|---|
| You | ______ | ______ |
| Evidgate | [[DPO_NAME]] | [[PRIVACY_EMAIL]] |
| Hired service, if any | ______ | ______ |

## 3. Purposes, data types, activities, flow (Art. 19.3.c)

| Item | Your answer |
|---|---|
| Why you process | ______ (for example: keep requirements, test cases and test results) |
| Whose data | ______ (for example: your testers; people who appear in your test data) |
| Data types | ______ |
| Sensitive data? | ______ (we recommend: none) |
| Activities | ______ (enter, upload, review, run, report, delete) |
| Flow | you → Evidgate (AWS Singapore) → Anthropic only if AI is on. Draw: ______ |

## 4. Consent, storage, deletion (Art. 19.3.d)

| Item | Your answer |
|---|---|
| How you obtained consent, or the other legal basis | ______ |
| How long you keep the data | ______ (Evidgate defaults: artifacts 14 days, metadata 90 days, set per project; deletion job not yet switched on) |
| How people ask for deletion | ______ |
| How you destroy data | ______ |

## 5. Security measures, design, standards (Art. 19.3.dd)

| Item | Your answer |
|---|---|
| Your own measures (accounts, access, device, test data rules) | ______ |
| Evidgate measures you rely on | Sign-in through Google or Microsoft; separation between tenants; role permissions; audit log; secret scan and redaction before AI calls. |
| System diagram | ______ |
| Standards you apply | ______ |

## 6. Your own compliance self-assessment (Art. 19.3.e)

______ (what you checked, when, by whom, what is missing)

## 7. Risks and mitigation (Art. 19.3.g)

| Risk | Likelihood | Damage | What you do about it |
|---|---|---|---|
| Real personal data put into test content | ______ | ______ | ______ |
| Someone in your team sees data they should not | ______ | ______ | ______ |
| Data leaves Vietnam (Singapore; United States for AI) | ______ | ______ | ______ |
| ______ | ______ | ______ | ______ |

Data leaving Vietnam also needs a separate transfer impact dossier (Law 91/2025/QH15 Art. 20) `[COUNSEL Q8]`.

## 8. Sign-off and updates

Signed by ______, date ______. Update when something in this dossier changes, at least every 6 months where the law requires it (Decree 356 Art. 20).
