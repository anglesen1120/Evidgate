# Evidgate pilot agreement (optional, for a company)

**This document is a draft and is not in force.** It must be approved by a Vietnamese lawyer before use.

Version 0.1.0 · Status: draft · Date 2026-12-26

This is not legal advice. It has not been reviewed by counsel.

**This document cannot be signed before [[COMPANY_NAME]] is registered.**

Use it only when a company wants a pilot. An individual who signs up needs only the terms of service.

Changelog

| Version | Date | Change | Counsel |
|---|---|---|---|
| 0.1.0 | 2026-12-26 | First draft for counsel review. | not reviewed |

## 1. Pilot order form

1.1 Provider ("we"): [[COMPANY_NAME]]; address: [[COMPANY_ADDRESS]]; tax code: [[TAX_CODE]]; representative: [[LEGAL_REP]]; phone: [[SUPPORT_PHONE]]; e-mail: [[SUPPORT_EMAIL]].

1.2 Customer:

| Item | Fill in |
|---|---|
| Company name | ………… |
| Address | ………… |
| Tax code | ………… |
| Representative, title | ………… |
| QA lead who signs the acceptance sheet | ………… |
| E-mail, phone | ………… |
| Project and test suite in the pilot | ………… |
| Start date | ………… |

1.3 The Evidgate terms of service are part of this agreement. If they differ, this agreement applies.

## 2. Scope

2.1 The customer uses the Service for the project in clause 1.2: test case management, manual runs, reports and, if it chooses, automated test results sent from its CI system.

2.2 AI features are off by default and are turned on only under clause 8 of the terms of service.

## 3. Duration

3.1 The agreement takes effect on the date both sides sign.

3.2 The evaluation window is 04 weeks from the first accepted run. The parties may extend it in writing.

## 4. Fees

4.1 The pilot is free. A price after the pilot, if any, applies only when both sides agree in writing.

## 5. Success measures

5.1 The measures below are used to evaluate the pilot. They are not a commitment or warranty about the quality of the Service. Measures on CI data apply only when the customer sends CI results.

| Measure | Target | How measured |
|---|---|---|
| Ingest completeness | At least 95% of CI runs end complete or explained incomplete; no run silently dropped | The Service's reconciliation result |
| No false pass | No "pass" decision where a required result part or file was missing | Review of evaluations |
| Decision usefulness | The QA lead agrees with the decision in at least 90% of the sample (20 runs) | Labelled sample |
| Time to decision | Under 60 seconds after the run is finalised in 95% of cases | Service measurements |
| Triage time | Median time from a failed run to a classified cause falls by at least 30% against the customer's own earlier level | Two work periods before compared with during |
| Flaky test visibility | Flaky cases are listed with a repeat count; at least 80% of the cases the customer already knows are flagged | Comparison with the customer's list |
| Willingness to continue | The customer asks to keep using the Service after the window, or names a price it would pay | Recorded conversation |

5.2 The pilot passes when all of the first four measures and at least two of the last three are met.

5.3 Missing a measure creates no compensation and no duty to pay.

## 6. Duties of each side

6.1 We supply the Service on a best-effort basis with support at [[SUPPORT_EMAIL]]. We commit to no uptime percentage.

6.2 The customer names a person in charge, configures the release policy, makes its own release decisions and keeps the originals of its test results.

6.3 The customer does not send real personal data, production data or secrets to the Service.

## 7. Exit

7.1 Either side may end the pilot at any time by written notice, without charge.

7.2 After it ends the customer has 30 days to export or request its data. We then delete it under clause 10 of the terms of service, including the legal retention exceptions.

## 8. Not included

8.1 The pilot does not include:
- running tests on our servers;
- automatic application of fixes to code or tests;
- an uptime commitment or a fixed response time;
- on-premise installation, or keeping all data in Vietnam;
- an information security certification;
- automatic deletion of data at expiry (not switched on yet);
- one-step export of a whole workspace;
- custom feature development.

## 9. Personal data and confidentiality (Annex A)

9.1 Annex A is a data processing agreement based on `dpa-template.md`. It must be signed before the customer sends any data containing personal data, and at the latest before the first upload.

9.2 Each side keeps the other's non-public information confidential and uses it only for this agreement. This does not apply to information that is lawfully public or must be disclosed by law.

## 10. Liability, disputes and language

10.1 Liability follows clause 13 of the terms of service. [COUNSEL Q23]

10.2 Vietnamese law applies. A dispute that negotiation does not settle goes to [[COURT_OR_ARBITRATION]].

10.3 This document exists in Vietnamese and English. If they differ, the Vietnamese version applies, unless the customer is a consumer under Law 19/2023/QH15; then the version better for the customer applies. [COUNSEL Q24]

| | Provider | Customer |
|---|---|---|
| Signature | | |
| Name | | |
| Title | | |
| Date | | |
