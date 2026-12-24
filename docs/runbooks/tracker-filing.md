# Tracker bug filing

Filing creates one Jira Cloud or Linear issue from a failed result. It needs the write consent of the project's tracker connection.

## A filing reads `refused` with `provider_refused`

The tracker answered the create with a 4xx. The source is free again: fix the cause and file it again.

Causes in Jira Cloud:

- The selected project has no issue type named `Bug`. A renamed or translated type counts as missing.
- The create screen of that type has no `Labels` field. The label is how a lost answer is found again.
- A field that the project requires on create is one Evidgate does not send.
- The person who gave the consent may not create issues in that project.

In Linear, check that the team still exists and that the person who gave the consent is a member of it.

## A filing stays `unknown`

The answer to the create was lost, or the process stopped before it could tell whether anything was sent. Evidgate never sends it again, so the source stays held.

Filing the same source looks the issue up by its marker and finishes the filing when it finds it. The lookup runs only while the connection still has write consent. When the issue does not exist in the tracker, the filing stays `unknown`.

## The preview answers `tracker_provider_unavailable`

`EVIDGATE:Login:PublicBaseUrl` is missing or is not an https origin. Every issue links back to Evidgate, so nothing is sent without it.

## Stopping writes

Withdraw the write consent on the connection. Later filings send nothing, and the stored write tokens are erased, so reading needs a new consent too.
