# Sub-processors - Evidgate

**This document is a draft and is not in force.** It must be approved by a Vietnamese lawyer before use.

- Version: 0.1.0
- Status: draft
- Date: 2026-12-26
- This list is not legal advice and has not been reviewed by counsel.
- No contract based on this list can be accepted or signed before [[COMPANY_NAME]] is registered.
- Effective date of this version: [[EFFECTIVE_DATE]]

## Changelog

| Version | Effective date | Change | Counsel |
|---|---|---|---|
| 0.1.0 | [[EFFECTIVE_DATE]] | First draft list | not reviewed |

This list names the companies that would process personal data for [[COMPANY_NAME]]. It reflects what the code calls and what the owner has chosen. No production environment exists, so no customer data is sent to any of them today.

## 1. Sub-processors

1.1 List.

| Provider | What it does | When it receives data | Data | Location | Data protection agreement |
|---|---|---|---|---|---|
| Amazon Web Services | servers, database, file storage, backups | planned production; not in use for customer data | Evidence and account data | Singapore | not signed |
| Anthropic | AI model for test-case authoring and healing suggestions | only after an organisation turns AI on; not live | redacted text from requirements, test cases, notes and failure context | United States | not signed |
| Resend | sends invitation, sign-in and notice e-mail | only when e-mail is switched on | recipient address, message content, delivery events | to be confirmed ⚠️ | not signed |
| Google | sign-in (also used for staff sign-in) | when you sign in with Google | e-mail address, account identifier, display name | to be confirmed ⚠️ | not signed |
| Microsoft | sign-in with a work account, only if switched on | when you sign in with Microsoft | e-mail address, account identifier, display name | to be confirmed ⚠️ | not signed |

1.2 Google identifies you under its own terms. It may be an independent controller rather than a sub-processor `[INFERENCE]`. [COUNSEL Q3]

1.3 No analytics, advertising or error-reporting service is used. Telemetry is designed to go to a collector we run ourselves.

1.4 "Not signed" means there is no written data protection agreement with the provider. We make no statement about the provider's published terms. [COUNSEL Q13, Q25]

## 2. Planned, not yet chosen

2.1 A host in Vietnam for a copy of account data: not chosen, not built. [COUNSEL Q16, Q30]

2.2 A phone verification provider for public sign-up: not chosen. It would receive phone numbers. It will be added here under clause 4 before use. [COUNSEL Q30]

## 3. Not used for customer data

3.1 Cloudflare: used only to reach a review deployment of the product through a tunnel. That deployment must not hold customer data. It has been used with a review host.

## 4. Changes to this list

4.1 We give 30 days' notice by e-mail and on this page before adding or replacing a sub-processor. You may object within those 30 days (data processing agreement, clauses 9.2-9.4). [COUNSEL Q13]

4.2 Every change gets a new version number and effective date in the changelog. Older versions stay available.

4.3 Questions: [[PRIVACY_EMAIL]].
