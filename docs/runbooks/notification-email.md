# Turning outbound email on

Status: written with the channel; ⚠️ no live send has ever been made (no provider account or key exists). Owner of the design: task [02.10.1](../../plans/features/02-identity-tenancy/02.10.1-one-outbound-email-channel.md).

## What is off today

Mail is off in every environment. While it is off, notification rows stay `pending`, nothing is sent, nothing retries, and no invite token is stored.

## Before turning it on

- [ ] The deployed web build serves the invite page (`/invite`) and the sign-in link page (`/sign-in/magic`). Both read their token from the URL fragment, so a locale redirect in front of them must not drop or rewrite the fragment.
- [ ] ⚠️ After turning mail on, sign in once from a real sign-in mail and accept one real invite: neither has been done in a browser against the real API.
- [ ] A Resend account with a verified sending domain (SPF, DKIM, DMARC) and an API key. A key limited to sending is enough for the deployment setting; a key that staff [publish](#provider-settings-published-by-staff) needs Full access.
- [ ] ⚠️ Open and click tracking are off on the sending domain: click tracking rewrites the sign-in link through the provider and can record the token.
- [ ] `EVIDGATE__LOGIN__PUBLICBASEURL` holds the public origin of the web app. Links are built from it and from nothing else.
- [ ] The [provider webhook](#provider-webhook) is registered, so bounces and complaints stop further mail.

## Settings (API and Worker, same values)

| Setting                                        | Value                                                                                                              |
| ---------------------------------------------- | ------------------------------------------------------------------------------------------------------------------ |
| `EVIDGATE__NOTIFICATIONS__EMAILENABLED`        | `true`                                                                                                             |
| `EVIDGATE__NOTIFICATIONS__FROM`                | `address` or `Name <address>` on the verified domain                                                               |
| `EVIDGATE__NOTIFICATIONS__RESENDAPIKEY`        | secret, **API and Worker** (the API sends the sign-in link), from the deployment's secret store; read at each send |
| `EVIDGATE__NOTIFICATIONS__SUPPRESSIONPEPPER`   | secret, `openssl rand -base64 32`; the boot fails without it                                                       |
| `EVIDGATE__NOTIFICATIONS__RESENDWEBHOOKSECRET` | secret, the `whsec_…` value of the webhook; without it the webhook route answers 503                               |

Restart API and Worker. A host that runs in `Development` never calls the provider: it captures messages in memory. The API needs outbound HTTPS to the provider.

## Provider settings published by staff

Staff publish the sender and the provider key without a restart, in the operator console under **Customer sign-in and mail → Outgoing mail** (`mail.provider` group on `/internal/operator/settings/mail.provider`). The first publish needs the key, even when the deployment supplies one. Once a key is published, every send takes the sender and the key from that one revision, and the deployment's `FROM` and `RESENDAPIKEY` are no longer used. Publishing does **not** turn mail on: `EMAILENABLED` still decides.

| Setting (API and Worker)                        | Value                                                                                   |
| ----------------------------------------------- | --------------------------------------------------------------------------------------- |
| `EVIDGATE__NOTIFICATIONS__ALLOWEDSENDERDOMAINS` | comma-separated sending domains a published sender may use; empty refuses every publish |
| `EVIDGATE__NOTIFICATIONS__DIAGNOSTICRECIPIENT`  | the one address the mail test sends to; empty refuses the test                          |

- Every publish and every test needs an operator sign-in from the last 15 minutes.
- ⚠️ **The key must have Full access to publish.** The check asks Resend for its [domain list](https://resend.com/docs/api-reference/domains/list-domains), the call that proves the sender domain is verified without sending anything, and a sending-only key is refused there with [`restricted_api_key`](https://resend.com/docs/api-reference/errors). A sending-only key can still be the deployment's `RESENDAPIKEY`. Not exercised against a live account.
- A refused publish leaves the previous revision sending. The unused key is removed by the hourly secret sweep.
- In the console, **Send test message** follows the result by itself for about 30 seconds, then waits for **Check now**. It never shows the recipient. Leaving the screen loses the test's id, so look in the diagnostic mailbox instead.
- The same screen holds **Email sign-in link default** (`signin.magic_link`): it decides only what organizations created after publishing start with.
- Mail test: `POST /internal/operator/mail/diagnostics` with `If-Match` set to the revision read from the settings view, then `GET .../{id}`. States: `queued`, `provider_accepted` (the provider took it; this is not proof of delivery), `failed` (with `failure_code`), `suppressed`. At most 3 tests per hour for the whole platform. A test queued under a revision that has since changed ends `failed` / `configuration_changed`.

## Sign-in link mail

The API sends it at once from a queue in memory; it is not a notification row and nothing about it is stored. A restart, a full queue, a provider error or a timeout loses the mail: the person asks again in a new window. Watch `evidgate_magic_link_mail_total{result}`; `failed` or `dropped` rising means people are not receiving links.

## Invite mail cap

At most 3 invite mails per invited address and 50 per organisation in any 24 hours, counted in the database. Past a cap the invite or resend still succeeds, the answer carries `mail_queued: false` and nothing is sent. A resend still replaces the token, so a link mailed earlier stops working: hand the person the `invite_token` from the answer, or resend after the window.

## Provider webhook

In the provider dashboard add the endpoint `<public base URL>/v1/webhooks/email-provider` for `email.bounced` and `email.complained`, then store its signing secret. A permanent bounce or a complaint suppresses the address; a temporary bounce and every other event are ignored. Signature scheme: [Resend](https://resend.com/docs/webhooks/verify-webhooks-requests), [Svix](https://docs.svix.com/receiving/verifying-payloads/how-manual) (read 2026-12-23, ⚠️ not exercised against a live account). The route spends the anonymous per-address request budget, so a burst of events is answered 429 and the provider retries.

## Suppressed addresses

No mail of any kind, the sign-in link included, goes to a suppressed address, for every organisation. The table holds an HMAC of the address under the pepper, so it cannot be listed back into addresses, and **changing the pepper silently un-suppresses every address**.

To lift one after the person confirms the address works, run as the database owner, with the address trimmed and lower-cased:

```bash
key=$(printf '%s' "$EVIDGATE__NOTIFICATIONS__SUPPRESSIONPEPPER" | base64 -d | xxd -p -c 1000)
hash=$(printf '%s' 'person@example.com' | openssl dgst -sha256 -mac HMAC -macopt "hexkey:$key" | awk '{print $NF}')
psql "$OWNER_CONNECTION" -c "select evidgate.email_suppression_lift(decode('$hash', 'hex'), '<your operator id>')"
```

`t` means the address was lifted and one `email.suppression.lifted` row was written to `platform_operator_audit`; `f` means it was not suppressed. Also remove it from the provider's own suppression list, or the provider will not deliver.

## What happens at the switch

- A waiting row younger than its usefulness is sent: an invite until it expires, anything else for 24 hours.
- Older rows end `failed` with `expired_before_send`. There is no flood of old mail.
- A row still open 24 hours past its usefulness is ended by the hourly retention task, also while mail is off.
- Invites created or resent while mail was off end `failed` with `secret_unavailable`; an admin resends them.

## What the platform guarantees

At least once. The attempt is committed before the provider call, and every attempt at one notification carries the same `Idempotency-Key` (the notification id). Resend drops a repeat of the same key for 24 hours ([documentation](https://resend.com/docs/dashboard/emails/idempotency-keys), read 2026-12-22, not exercised ⚠️). A repeat after that window, or a provider that ignores the key, can deliver the same mail twice.

## Watching and failures

- Support grant mails (`support_grant_requested`, `support_grant`, `support_grant_expired`) and the quota warning (`quota_warning`, one per organization, metric and month) go to the active tenant administrators. A quota warning whose month has passed when the worker reaches it mails nobody.
- Metrics `evidgate_notification_sent_total{template,result}` (`suppressed`: the address is suppressed or the organisation turned quota warnings off; `last_error_code` says which), `evidgate_notification_dead_letter_total` and `evidgate_magic_link_mail_total{result}` ([catalogue](../../infra/metrics/catalogue.yaml)).
- A provider 5xx, timeout or 429 is retried with backoff (`Retry-After` is honoured up to one hour) and ends `dead_letter` after eight attempts, about 21 minutes without a provider wait. Another 4xx ends `failed` at once.
- Mail switched on without a key does not wait: every row retries and ends `dead_letter`.
- Rows ended by the retention task are **not** in these counters. Find them by `last_error_code` `outcome_unknown` or `expired_before_send`.
- `failed` and `dead_letter` notifications are final. Replaying the dead-lettered task ([dead-letter runbook](dead-letter.md)) sends nothing; for an invite, an admin resends it.
- Error codes are on the row (`last_error_code`). Logs carry the notification id, template, organisation id and recipient domain, never the address, body or link.

## Turning it off

Set `EVIDGATE__NOTIFICATIONS__EMAILENABLED=false` and restart. Unsent rows wait again.

## Kept data

`recipient_email` is blanked 30 days after a terminal state; rows are deleted 90 days after creation; a sealed invite token is deleted when the mail ends or the invite changes, and by the hourly sweep once older than 24 hours. Suppressed-address hashes are kept until lifted.
