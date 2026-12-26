# Evidgate terms of service

Version 0.1.0 · Status: draft · Date 2026-12-26

**This document is a draft and is not in force.** It must be approved by a Vietnamese lawyer before use.

This is not legal advice. It has not been reviewed by counsel.

**This document cannot be accepted or signed before [[COMPANY_NAME]] is registered.**

Effective date: [[EFFECTIVE_DATE]].

Changelog

| Version | Date | Change | Counsel |
|---|---|---|---|
| 0.1.0 | 2026-12-26 | First draft for counsel review. | not reviewed |

These are the general trading terms between **we** (the provider) and **you** (the person who registers an account). The "Service" is the Evidgate software, used through the website, the API and the command line tool. "Your Content" is the data you or your systems send into the Service. A "workspace" is the organisation you create in the Service, with its projects and members.

## 1. Parties and conclusion

1.1 Provider: [[COMPANY_NAME]]; address: [[COMPANY_ADDRESS]]; enterprise and tax code: [[TAX_CODE]]; legal representative: [[LEGAL_REP]]; phone: [[SUPPORT_PHONE]]; e-mail: [[SUPPORT_EMAIL]].

1.2 You: the individual who registers, identified by display name, the e-mail address verified by the sign-in method, and the information you give at registration. [COUNSEL Q29]

1.3 This document is written for individuals who sign up themselves. We give you consumer rights where the law treats you as a consumer. [COUNSEL Q27]

1.4 If you register for an organisation, you confirm that you have authority to do so. The organisation may also sign a pilot agreement.

1.5 The full text is published on the website before you register. You have time to read it, save it and ask us at [[SUPPORT_EMAIL]] before you agree.

1.6 You agree by ticking the acceptance box yourself (it is never ticked in advance). You accept the data processing agreement in the same step, with its own box. The account opens only after that. The contract is concluded when you confirm and the account is opened. Its term is open-ended, until a party ends it under clause 12.

1.7 The offer made by this version stays open until we publish a new version or stop accepting registrations.

1.8 On your request we send you a copy of the terms you accepted within 07 working days.

1.9 You must be at least 18 years old. [COUNSEL Q32]

1.10 One person registers one account. Registration information must be true.

1.11 If the law requires account verification, we ask you to verify with a Vietnamese mobile number or, if you have none, a personal identification number or another lawful electronic identification. We tell you before this starts and use the data only for verification, security and legal duties. [COUNSEL Q30]

## 2. Account and workspace

2.1 You sign in with one of the methods shown on the sign-in page.

2.2 You keep your mailbox, sign-in account and access tokens safe. If you suspect a leak, revoke the token and tell [[SECURITY_EMAIL]].

2.3 The person who creates a workspace is its administrator. Administrators invite members, assign roles and are responsible for inviting the right people.

2.4 A member's rights depend on the assigned role, for example viewer, QA engineer, test maintainer, release approver, administrator.

2.5 We may stop accepting new registrations or limit their number. This does not remove the rights of existing accounts.

## 3. The Service

3.1 The Service helps you write and manage test cases (including AI drafts under clause 8), record manual runs and produce reports. It also receives automated test results and evidence sent by your systems and files bugs in a tracker you connect.

3.2 The Service computes a release decision (pass, fail or inconclusive) from the evidence received and the policy configured in your workspace, including waivers and quarantined cases.

3.3 When required evidence is missing, the decision is never "pass".

3.4 A release decision is a computation. It is not a guarantee that your software is free of defects, safe or of sufficient quality. You decide whether to release and you are responsible for that decision.

3.5 Test repair ("healing") only proposes. The Service does not apply changes to your code or tests by itself.

3.6 We do not currently run tests on our servers. You run tests on your own systems.

3.7 The Service is at a trial stage. Features may be added, changed or removed. Changes that reduce your rights follow clause 14.

3.8 Third-party tools you connect work under their own terms. Your configuration and authorisation decide which data is sent to them.

3.9 Anyone with a report share link can view that report. You are responsible for choosing recipients and revoking the link when needed.

## 4. Price and free plan

4.1 The current plan is free. No card or payment method is needed. There are no delivery charges, hidden fees or payment dates.

4.2 Free plan limits: [[FREE_PLAN_LIMITS]]. When a limit is reached we may refuse further processing. You are not charged.

4.3 If paid plans are offered, price, taxes, payment method and refund terms are published first. You pay only if you choose a plan and agree. The free plan never turns into a paid plan or a payable renewal by itself.

## 5. Supply, availability and support

5.1 The Service is supplied online, from the moment the account is opened.

5.2 We make reasonable efforts to keep the Service stable. At this stage we commit to no uptime percentage. It may be interrupted by incidents or force majeure. When we must stop the Service for maintenance, repair or another compelling reason, we announce the stop and the resumption time at least 03 working days before the stop, except in force majeure.

5.3 Support is by [[SUPPORT_EMAIL]]. We commit to no fixed response time, except legal deadlines and the deadlines in this document.

5.4 The Service is not a backup. Keep the originals of test results and important documents on your own systems.

## 6. Acceptable use

6.1 Do not use the Service to break Vietnamese law. Do not upload or share content that cybersecurity law forbids.

6.2 Do not use the Service to attack, scan or load-test systems you do not own or have no written permission to test.

6.3 Do not put real personal data or production data into a test environment and send it to the Service, including in screenshots, videos, traces or logs. Use synthetic data.

6.4 Do not send passwords, keys, tokens or other secrets. We may reject or mask what we detect. Detection is not guaranteed to be complete.

6.5 Do not get around limits or permissions, access other people's data, spread malware, resell the Service, or reverse engineer it except where the law allows.

6.6 Report vulnerabilities to [[SECURITY_EMAIL]]. Do not penetration-test the Service without our written consent.

## 7. Your Content

7.1 Your Content remains yours or its lawful owner's.

7.2 You give us a non-exclusive, free right to store, process and display Your Content only to supply, protect and support the Service. The right ends when the data is deleted under clause 10.

7.3 We do not use Your Content to train artificial intelligence models without your separate consent. We do not sell Your Content or use it for advertising.

7.4 You warrant that you have the right to send Your Content to the Service.

## 8. Artificial intelligence (AI) features

8.1 AI features are off by default. To turn them on, one member sends a consent request and a different authorised member must approve it. In a workspace with exactly one active member, that member may approve their own request, with the same acknowledgements. [COUNSEL Q31]

8.2 When on, the content needed for a request (for example requirements, test cases, notes) is sent to a model provider outside Vietnam. The provider under review is Anthropic (United States). The provider is named in the sub-processor list before use. [COUNSEL Q25]

8.3 Before sending, the Service masks or rejects some known secret patterns. This does not replace clauses 6.3 and 6.4.

8.4 AI features draft material, for example test cases, checklists or translations. The output is generated by AI and may be wrong or incomplete.

8.5 AI output is only a draft. A person must review it and accept or discard it. AI does not approve, waive or produce release decisions. [COUNSEL Q21]

## 9. Information and personal data protection

9.1 We protect your information under personal data protection and consumer protection law. The privacy notice explains what data is processed, why and for how long.

9.2 For your account data we are the personal data controller. For Your Content we are the processor and act on your instructions under the data processing agreement, which you accept together with this document before the account opens.

9.3 Accepting this document is not consent to use your information for anything other than supplying the Service and meeting legal duties. Any marketing consent is asked separately, is never ticked in advance and is not a condition of use.

9.4 Data is stored on cloud infrastructure outside Vietnam (planned: AWS in Singapore). This is a transfer of personal data abroad. If the law requires a copy of data to be kept in Vietnam, we must meet that duty. [COUNSEL Q16]

9.5 Measures in place include: separation of data by workspace, role-based permissions, logging of important actions, detection and masking of some secret patterns, HTTPS connections. No measure gives absolute security. We hold no information security certification.

9.6 We record the IP address and browser information of each sign-in session for security, and clear session data about 30 days after the session expires or is revoked. If the law requires a longer log, we also record the account name, sign-in and sign-out times and source port and keep the log for at least 12 months. We tell you before this starts. [COUNSEL Q18, Q30]

9.7 We do not access, exploit or use Your Content without your consent. For support, our staff read Your Content in the product only after an administrator of your workspace approves a time-limited support grant, which can be revoked at any time. You consent to access as far as needed when we must handle a security incident affecting Your Content. The people who run our servers and database can technically reach stored data; they do so only when needed to run the Service or to handle a security incident. Beyond this, we access it only on a lawful request of a competent state authority. Automated processing to supply the Service follows clause 7.2. [COUNSEL Q30] [COUNSEL Q34]

9.8 If a personal data breach concerns you, we notify you and the competent authority within the legal deadlines.

9.9 You have the rights to be informed, to consent or withdraw consent, to view, correct, request a copy, delete, restrict, object, complain, sue and the other legal rights. Send requests to [[PRIVACY_EMAIL]]. We respond within 02 working days and act within the legal deadlines. Data protection officer: [[DPO_NAME]].

## 10. Retention, export and deletion

10.1 Default settings: evidence files 14 days, metadata 90 days; a project may change them within the Service's limits. Automatic deletion at expiry is not switched on yet, so data may be kept longer. Do not rely on the Service to keep or delete data on time until we announce that it is on.

10.2 You can export at any time, according to your role: the test case catalogue (CSV, XLSX, JSON), the audit log (JSONL, CSV), and evidence files one by one. There is no whole-workspace export button yet. For other data, ask at [[SUPPORT_EMAIL]].

10.3 You can ask at any time, at [[PRIVACY_EMAIL]], for your account or workspace to be deleted. There is no self-service delete button yet; we do it by hand within the legal deadlines. A workspace deletion request must come from an administrator of that workspace. [COUNSEL Q17]

10.4 After deletion, backup copies may remain until the backup cycle ends. The audit log cannot be edited and keeps a pseudonymous identifier instead of a name or e-mail address.

10.5 We may keep necessary data despite a deletion request where the law requires it (including account information and logs), where a competent authority demands it, or to resolve a current dispute. We keep only what is needed, only as long as needed, and tell you if we are allowed to. [COUNSEL Q17, Q30]

## 11. Suspension and authority requests

11.1 We may suspend all or part of an account where: there is evidence of a serious breach of clause 6; there is a security risk to the Service or others; or the law or a competent authority requires it.

11.2 Suspension goes no further than needed. We give the reason unless the law forbids it. You may explain and complain, and access is restored when the reason ends.

11.3 Where the law requires, we provide user information, block or remove content on a lawful request of a competent authority, within the legal deadlines. [COUNSEL Q19, Q30]

## 12. Termination

12.1 You may end the contract at any time, without a reason and without charge, by writing to [[SUPPORT_EMAIL]] or by asking for deletion under clause 10.3.

12.2 We may end it when we stop the Service or the free plan, with at least 30 days' notice and a reason.

12.3 We may end it immediately for a serious breach of clause 6 or where the law requires, with reasons where allowed. You keep your right to complain.

12.4 After termination you have 30 days to export or request your data, unless you ask for immediate deletion or the law does not allow it. The data is then deleted under clause 10.

12.5 If information the law requires for a distance transaction was wrong or incomplete, you may end the contract within 30 days of its conclusion and use your other legal rights.

12.6 Clauses on content, information protection, deletion, liability and disputes survive termination as far as needed.

## 13. Liability and limits

13.1 Each party is liable under the law for damage caused by its breach of this document or of the law.

13.2 Nothing here excludes or limits any liability that the law does not allow to be excluded or limited, including liability towards consumers.

13.3 Only as far as the law allows, we are not liable for indirect damage, or for a software release that you decided on. [COUNSEL Q23]

13.4 Only as far as the law allows, our total liability for damages does not exceed [[LIABILITY_CAP]]. [COUNSEL Q23]

13.5 Using third parties to supply the Service does not remove our liability to you.

## 14. Changes to these terms

14.1 When we change the terms, we give at least 30 days' notice by e-mail and on the website, with the new version and what changed.

14.2 If you disagree, you may end the contract without charge before the change takes effect.

14.3 A change that reduces your rights, adds duties or adds a fee applies to you only when you accept again. If you do not accept, the old terms continue to apply to you. We may then end the contract with at least 30 days' notice and a reason, and you can export your data as in clause 12.4. [COUNSEL Q36]

14.4 A change required by law applies from the date the law sets; we tell you.

14.5 We keep earlier versions and send them to you on request.

## 15. Intellectual property

15.1 The Service's software, interfaces and documentation belong to us or our licensors. You get a non-exclusive, non-transferable right to use them for the term of the contract.

15.2 Open-source components are used under their own licences.

15.3 We may use your suggestions about the Service free of charge. This does not include Your Content or personal data.

## 16. Force majeure

16.1 Force majeure is determined under Vietnamese civil law.

16.2 The affected party tells the other and limits the damage. Liability is excused as far as the law provides.

## 17. Complaints and disputes

17.1 Send feedback or complaints to [[SUPPORT_EMAIL]] or [[SUPPORT_PHONE]]. We acknowledge receipt within 03 working days, then review and answer in writing or by e-mail.

17.2 The parties negotiate first. If that fails, the dispute is settled at [[COURT_OR_ARBITRATION]].

17.3 Clause 17.2 does not limit your right to complain to a consumer protection authority or to sue at the court competent under the law.

17.4 Vietnamese law governs the contract.

## 18. Language and general terms

18.1 This document exists in Vietnamese and English. If they differ: for a consumer, the version more favourable to the consumer applies; for anyone who is not a consumer, the Vietnamese version applies. [COUNSEL Q24]

18.2 Where a term can be read in different ways, the reading in favour of the consumer applies.

18.3 We do not transfer the contract or our responsibilities to another party without your consent, unless the law provides otherwise.

18.4 Notices are sent to the account's e-mail address.

18.5 If one term is invalid, the others remain in force.
