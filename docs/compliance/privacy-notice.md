# Privacy notice - Evidgate

**This document is a draft and is not in force.** It must be approved by a Vietnamese lawyer before use.

- Version: 0.1.0
- Status: draft
- Date: 2026-12-26
- This document is not legal advice and has not been reviewed by counsel.
- Nothing can be agreed or signed under this notice before [[COMPANY_NAME]] is registered. No account is opened to outside users before then.
- The Vietnamese version (`privacy-notice.vi.md`) is the main text. If you are a consumer and the two differ, the version better for you applies.
- Effective date: [[EFFECTIVE_DATE]]

## Changelog

| Version | Date | Change | Counsel |
|---|---|---|---|
| 0.1.0 | 2026-12-26 | First draft | not reviewed |

This notice is for people who use Evidgate and visit its pages. It is information, not a request for consent. Accepting the Terms does not give consent to anything listed in clause 4.

Sources, read 2026-12-26: [Law 91/2025/QH15 on personal data protection](https://congbao.cdnchinhphu.vn/CongBaoCP/VanBan/2025/6/45578/57730-1-2025971-97291-2025-qh15.pdf) ("PDPL"); [Decree 356/2025/ND-CP](https://static3.luatvietnam.vn/uploaded/vietlawfile/2026/1/356_2025_nd_cp_160126121401.pdf) (unofficial English translation ⚠️); [Decree 333/2026/ND-CP](https://congbaocdn.chinhphu.vn/180507251028987904/2026/9/4/470335-1787890927_v1_1788486330_signed.pdf); [Law 19/2023/QH15 on consumer protection](https://datafiles.chinhphu.vn/cpp/files/vbpq/2026/12/180-vbhn-vpqh.signed.pdf). How they apply to Evidgate is our reading `[INFERENCE]`.

## 1. Who we are

1.1 The controller of your account data is [[COMPANY_NAME]] ("we"), [[COMPANY_ADDRESS]], tax code [[TAX_CODE]], represented by [[LEGAL_REP]].

1.2 Personal data contact: [[DPO_NAME]], [[PRIVACY_EMAIL]]. Phone: [[SUPPORT_PHONE]]. General support: [[SUPPORT_EMAIL]]. Security reports: [[SECURITY_EMAIL]].

1.3 This notice covers your account and your visits. It does not cover the test files you upload or the test cases and notes you type. For those, you decide what is processed and we act for you under the data processing agreement (`dpa-template.md`). [COUNSEL Q3]

1.4 Please upload only test data you made up. Do not upload real personal data of other people or data from a live system. The Terms forbid it.

## 2. What we collect

2.1 When you sign in with Google (or, if offered, Microsoft or a link sent to your e-mail): your e-mail address, your account identifier and your display name. We do not receive your password with that provider. If you sign in without an invitation, access is refused, but we keep these three items so that a later invitation can be linked to you. You can ask us to delete them (section 8).

2.2 When you sign in: your IP address, your browser name (user agent) and the times of sign-in and last activity, in a session record on our server.

2.3 When you use the Service: the organisation and projects you create, your role, invitations you send (the invited e-mail address), actions recorded in the audit log under an internal id. An organisation name can be your own name if you choose it.

2.4 To limit abuse: a fingerprint (digest) of your network address. It can still be linked to the address.

2.5 Page speed measurements from your browser, without your identity.

2.6 If the law requires it, we also collect: your Vietnamese mobile number (or, if you have none, a personal identification number or another lawful electronic identification), to verify the account; and, for each sign-in and sign-out, your account, the time, your IP address and source port. We tell you before this starts. [COUNSEL Q30]

2.7 We do not collect payment card data. The Service is free at this stage.

## 3. Why we use it, and the legal ground

| Purpose | Data | Ground (PDPL) `[INFERENCE]` |
|---|---|---|
| Open your account and provide the Service | 2.1, 2.2, 2.3 | performing the agreement with you (Art. 19.1.d) |
| Keep the Service secure and stop abuse | 2.2, 2.4, audit log | protecting rights and legitimate interests against infringement (Art. 19.1.a) |
| Send sign-in links, invitations and notices about the Service | e-mail address | performing the agreement (Art. 19.1.d) |
| Keep data the law tells us to keep | 2.6 and the account data in Decree 333 Art. 19.1 | obligation under law (Art. 19.1.đ) |
| Answer you and handle complaints | what you send us | performing the agreement (Art. 19.1.d) |

[COUNSEL Q6, Q18, Q30, Q34]

## 4. Separate choices

4.1 AI features are off by default. Turning them on is a separate step inside the Service, not part of accepting the Terms. It needs one member to ask and another to approve. In a workspace with exactly one active member, that member may approve their own request. [COUNSEL Q31]

4.2 When AI is on, the content needed for a request (for example requirements, test cases and notes) is sent to a model provider in the United States. Known secret patterns are removed first. That removal does not find every personal detail. Do not put real personal data in that content. [COUNSEL Q25]

4.3 Marketing e-mail: we send none today. If we start, we will ask you separately, with a box that is not ticked. It is never a condition of using the Service, and you can withdraw at any time.

4.4 Outputs of AI features are generated by a machine and can be wrong. Check them before you use them. [COUNSEL Q21]

## 5. How long we keep it

| Data | Kept today |
|---|---|
| Account (e-mail, Google identifier, name) | while the account exists. There is no self-service delete button; we delete by hand on request |
| Session record (IP, browser) | deleted 30 days after the session ends |
| Invitation and sign-in link secrets | cleared after 24 hours |
| E-mail address in a sent message | cleared 30 days after the message is finished; the record is deleted 90 days after it was created |
| Abuse-limit fingerprint | deleted after its time window |
| Audit log (internal id, no name, e-mail or IP) | kept; no deletion period is set yet |

5.1 The law may require longer periods, for example, under Decree 333/2026/ND-CP, at least 24 months from an authority's request for the account data it lists, and at least 12 months for sign-in logs. Where this applies to us, we keep those data for those periods. [COUNSEL Q17, Q30]

5.2 When the law requires us to keep something, we keep only that, only for as long as needed, even if you ask us to delete it, and we tell you if we are allowed to.

## 6. Who receives your data

6.1 Providers that process data for us, listed with their location in `sub-processors.md`: Amazon Web Services (hosting, planned), Google (sign-in), Microsoft (sign-in with a work account, only if switched on), Resend (e-mail, only if switched on), Anthropic (AI, only if turned on). Google also handles your sign-in under its own privacy policy.

6.2 In the product, our staff read the content of your organisation only if an administrator of your organisation approves a time-limited support access. It is read-only for your content; it may also allow a change of plan or usage limit. Without it they see only organisation identifiers and their status. Whoever runs our servers and database can technically reach stored data, and does so only when needed to run the Service or to handle a security incident.

6.3 Members of your organisation with the matching permission can see your name, e-mail address and role, and what you did.

6.4 Authorities, when the law requires it. The deadlines can be as short as 3 hours, so we may not be able to tell you first. [COUNSEL Q19]

6.5 We do not sell personal data.

## 7. Transfers out of Vietnam

7.1 We plan to host the Service in Singapore (Amazon Web Services). Google, the e-mail provider and the AI provider process data outside Vietnam.

7.2 These are cross-border transfers under PDPL Art. 20.1. We have to file an assessment dossier with the authority within 60 days of the first transfer. [COUNSEL Q7, Q8]

7.3 If Decree 333/2026/ND-CP, Art. 19, applies to us, we also have to keep some account data in Vietnam, and we plan a regular copy there. [COUNSEL Q16, Q30]

## 8. Your rights

8.1 You can: be told how your data is used; give or withdraw consent; see and correct your data; ask for a copy; ask us to delete or restrict it; object; complain or sue; claim compensation; and ask us to take protective measures (PDPL Art. 4.1).

8.2 Write to [[PRIVACY_EMAIL]]. We may ask you to prove who you are. We acknowledge within 2 working days. Then:

| Request | We act within | We may extend once by up to |
|---|---|---|
| withdraw consent, restrict, object | 15 days | 15 days |
| see, correct, get a copy | 10 days | 10 days |
| delete | 20 days | 20 days |
| protective measures | 15 days | 15 days |

These are the periods of Decree 356/2025/ND-CP, Art. 5. If a provider of ours has to act too, the law gives longer periods. If we extend, we tell you why. [COUNSEL Q10]

8.3 Withdrawing consent does not undo what was done before. Some data is needed to run your account; if you ask us to stop using it, we may have to close the account.

8.4 You can also complain to the specialised personal data protection authority (under the Ministry of Public Security), use consumer protection channels, or go to court. [COUNSEL Q35]

## 9. Cookies and browser storage

9.1 We use only cookies and storage that the Service needs. We use no analytics or advertising cookies.

| Name | What for | How long |
|---|---|---|
| `__Host-evidgate_session` | keeps you signed in | ends after 8 hours without use, at most 7 days |
| `XSRF-TOKEN`, `__Host-evidgate_af` | protects your actions against forged requests | at most 7 days |
| `__Host-evidgate_login` | protects the sign-in step | 10 minutes |
| `__Host-evidgate_invite`, `__Host-evidgate_link` | accepting an invitation or linking an account | 10 minutes |
| `__Host-evidgate_magic` | sign-in by e-mail link | 15 minutes |
| `evidgate-theme` (browser storage) | your light or dark theme | until you clear it |
| `evidgate-manual-run-shortcuts` (browser storage) | keyboard shortcuts on or off | until you clear it |

9.2 If you block these cookies you cannot sign in.

## 10. Security

10.1 Data of each organisation is separated in the database. Changes are recorded in an audit log. Staff support access in the product needs your administrator's approval (clause 6.2). The full list is in Annex A of the data processing agreement.

10.2 We will not open the Service to outside users before encryption is in place. No system is fully secure. [COUNSEL Q2]

10.3 If a breach may harm you, we notify the authority within 72 hours of finding it in the cases the law sets (PDPL Art. 23.1), and we tell you what happened and what to do.

## 11. Age

11.1 You must be at least 18 to open an account. We do not knowingly collect children's data. If you think a child gave us data, write to [[PRIVACY_EMAIL]]. [COUNSEL Q32]

## 12. Changes

12.1 We publish new versions with a date and a version number, and keep the older ones. For a change that matters to you, we tell you before it starts, and you may close your account. A new purpose that needs consent is asked separately.
