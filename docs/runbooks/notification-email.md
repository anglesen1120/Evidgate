# Turning outbound email on

Status: written with the channel; ⚠️ no live send has ever been made (no provider account or key exists). Owner of the design: task [02.10.1](../../plans/features/02-identity-tenancy/02.10.1-one-outbound-email-channel.md).

## What is off today

Mail is off in every environment. While it is off, notification rows stay `pending`, nothing is sent, nothing retries, and no invite token is stored.

## Before turning it on

- [ ] ⚠️ The web app must serve the invite accept page at `/invite` (it reads `#invite_token=…` and posts it to `POST /v1/auth/invite-token`). **It does not exist yet: an invite mail sent today links to a page that cannot accept it.**
- [ ] A Resend account with a verified sending domain (SPF, DKIM, DMARC) and an API key limited to sending.
- [ ] A cap on invite mail per recipient and per organisation. **None exists:** an admin who repeats resend or cancel-and-invite can fill another person's inbox.
- [ ] `EVIDGATE__LOGIN__PUBLICBASEURL` holds the public origin of the web app. The link is built from it and from nothing else.

## Settings (API and Worker, same values)

| Setting | Value |
|---|---|
| `EVIDGATE__NOTIFICATIONS__EMAILENABLED` | `true` |
| `EVIDGATE__NOTIFICATIONS__FROM` | `address` or `Name <address>` on the verified domain |
| `EVIDGATE__NOTIFICATIONS__RESENDAPIKEY` | secret, **Worker only** (the API sends nothing), from the deployment's secret store; read at each send |

Restart API and Worker. A host that runs in `Development` never calls the provider: it captures messages in memory.

## What happens at the switch

- A waiting row younger than its usefulness is sent: an invite until it expires, anything else for 24 hours.
- Older rows end `failed` with `expired_before_send`. There is no flood of old mail.
- A row still open 24 hours past its usefulness is ended by the hourly retention task, also while mail is off.
- Invites created or resent while mail was off end `failed` with `secret_unavailable`; an admin resends them.

## What the platform guarantees

At least once. The attempt is committed before the provider call, and every attempt at one notification carries the same `Idempotency-Key` (the notification id). Resend drops a repeat of the same key for 24 hours ([documentation](https://resend.com/docs/dashboard/emails/idempotency-keys), read 2026-12-22, not exercised ⚠️). A repeat after that window, or a provider that ignores the key, can deliver the same mail twice.

## Watching and failures

- Metrics `evidgate_notification_sent_total{template,result}` and `evidgate_notification_dead_letter_total` ([catalogue](../../infra/metrics/catalogue.yaml)).
- A provider 5xx, timeout or 429 is retried with backoff (`Retry-After` is honoured up to one hour) and ends `dead_letter` after eight attempts, about 21 minutes without a provider wait. Another 4xx ends `failed` at once.
- Mail switched on without a key does not wait: every row retries and ends `dead_letter`.
- Rows ended by the retention task are **not** in these counters. Find them by `last_error_code` `outcome_unknown` or `expired_before_send`.
- `failed` and `dead_letter` notifications are final. Replaying the dead-lettered task ([dead-letter runbook](dead-letter.md)) sends nothing; for an invite, an admin resends it.
- Error codes are on the row (`last_error_code`). Logs carry the notification id, template, organisation id and recipient domain, never the address, body or link.

## Turning it off

Set `EVIDGATE__NOTIFICATIONS__EMAILENABLED=false` and restart. Unsent rows wait again.

## Kept data

`recipient_email` is blanked 30 days after a terminal state; rows are deleted 90 days after creation; a sealed invite token is deleted when the mail ends or the invite changes, and by the hourly sweep once older than 24 hours.
