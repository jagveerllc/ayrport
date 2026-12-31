---
title: Operate and recover a multimedia host
description: "Turn features on in order, check capacity and spending, and rehearse recovery of PostgreSQL and private storage."
---

## Safe installation order

Start with [manual Studio](self-hosting.md). Give the API, the workers and the processor the images of the same release,
pinned by digest. A processor of another release may refuse what this one takes.

Keep independent switches for authoring, isolated builds, [AI in Studio](configuration.md#ai-in-studio)
and each licensed media provider. Enable a paid capability only after tests of provider availability,
rights, privacy disclosures, contractual pricing, gateway limits, cancellation and verified receipts.
Use a dedicated provider project with enforced spending limits. Use private ingress, deny arbitrary
egress and require workload identity at the proxy. Never mount the database or any account,
publishing or model credential in a compiler or agent subprocess. Keep builds and AI off when these
requirements cannot be met. The editor, uploads and downloads of `.ayr` files stay available.

## Turn features on one at a time

Each step has a switch of its own in the [configuration](configuration.md). Go on when its checks pass, and repeat them after
a change of images or settings. When one fails, turn that step off again: what you turned on before it goes on working. To
try a step with a few people first, use a separate installation unless the feature takes a list of workspaces.

| Step | Check before you go on |
| --- | --- |
| Playback | A guest, a member and a buyer open what they may. A person whose access ended, and anyone who asks for a hidden title, gets 404 |
| Private Studio | Two editors change one project without losing work. Writing, the preview and opening an old version work with a keyboard and on a phone. Nobody outside the workspace gets the source |
| Free publication | A new version stays inactive until someone chooses it, and its previews come with it. Withdrawing the title, going back to the version before and a report all work |
| Sales | The [checks before payments](paid-artifacts.md#verify-before-enabling-payments), with test payments |
| Managed builds and generated media | The [isolation of the builders](../deploy/artifact-builds/README.md) holds on your own machines. Limits stop a request at the amount that you set, and the provider's receipts agree with the [ledger](media-reconciliation.md) |
| AI in Studio | One request shows in Accounts as usage of its workspace, at the price that its button said. Results are played on your builders. A workspace without `ai` on its plan, or without usage left, is told so. You have told people which provider reads their requests and files |

## Daily checks

Use a read-only PostgreSQL service and a protected command environment. The aggregate diagnostic
does not output user identities, title names, prompts, paths, tickets or credentials.

```sh
psql -X -q 'service=ayrport_monitor' -v fail_on_alert=1 \
  -v installation_micros="$DAILY_MICROS" -f tools/artifacts/operations.sql
```

Use zero for `DAILY_MICROS` when no operator-funded providers are configured. Without
`fail_on_alert` this reports the same numbers without failing for an alert. Run every five minutes.
An unavailable database is a monitoring failure. The following thresholds are starting points
for a small installation. Review them against representative load before changing them.

| Signal | Initial response |
| --- | --- |
| Build over 15 minutes old, three failures in an hour, or a stale media job | Pause new jobs, check worker health, runner isolation and quota. Cancel stuck work. Retry only with new approval. |
| At least 80% of daily spend or unresolved charge older than a day | Pause funded calls, inspect the [settlement ledger](media-reconciliation.md) and check proxy receipts. |
| Of 20 or more plays, at least 5% with errors, or at least 20% that never loaded | Check the hosts of the titles, their cookies and the CDN. Compare with the version that worked last. Somebody who leaves early also counts as not loaded. |
| Test lease expired over 24 hours ago | Inspect retention worker status and backlog. Revocation must still deny use before physical cleanup. |
| Storage rising unexpectedly | Compare release, project and asset bytes over time with bucket inventory, lifecycle settings, retained versions, upload quotas and deletion lag. Reported bytes are logical sizes. |

Inspect the `Ayrport.Delivery` meter and `ayrport.delivery.requests` with its bounded action
and result labels. Treat failed access checks separately from server errors. The SQL shows
load timing for recorded plays today and yesterday UTC. Measure time to the first working input
separately using the same browser, device and example before and after a release. Do not send
draft content, test addresses, signed URLs, project paths, prompts or model answers to telemetry.
Check managed build latency, resource limits, failed compilers and cancellations on the isolated
runner. Cancel a private test before changing the underlying draft. Keep a browser-only static
example ready to separate compiler outages from delivery failures.

## Offline recovery exercise

1. Stop all writers including API, processors, scheduled jobs, lifecycle changes, queues and
   payment callbacks. Record the freeze time and the external callback cursor. Freeze the
   corresponding Accounts snapshot and export the current entitlement and erasure checkpoints.
   Preserve the database and private objects at the same point. Keep the last compatible images.
2. From an authorized backup role take a PostgreSQL custom-format dump. Capture versioned objects
   for every storage prefix, including source, releases and media. Encrypt both backups, restrict
   access and retain the keys separately. Restore to an **empty isolated** database and fresh
   storage location. Keep queues, outbound network and callback processing disabled.
3. Mount independent copies of the original and restored object trees read-only. Configure separate
   read-only libpq services for the two databases. From the repository root run

   ```sh
   tools/artifacts/check-restore.sh frozen_snapshot restored_copy /snapshots/source /snapshots/restored
   ```

   The script rejects a shared directory, incompatible formats, dangling pointers, altered release
   bytes, changed database fingerprints, mismatched object trees or non-regular files. It expects a
   populated installation. For a fresh empty system use `check-catalog.sql` and explicit
   `verify-storage.py --allow-empty`, as the [API guide](artifact-api.md#check-what-is-stored) says.
   The fingerprint covers the migration history, access flags and active pointers, previews, releases,
   file digests, drafts, project records, local grants, media jobs, charges and erasure checkpoints
   that exist in the snapshot. It does not establish the state of external systems.
4. Reapply all later deletions and holds before anyone can sign in. Compare purchase, refund,
   seller and revocation state with Accounts and the payment provider. Reconcile unconfirmed
   reservations, queued jobs and callbacks by their original IDs. Never resubmit a provider job to
   find out whether it was billed. Wait for old sessions and test tickets to expire or invalidate
   them before reopening access.
5. Start a compatible reader with the isolated copies. Verify authorization, a public launch, private
   preview, a hidden item, an entitled purchase and a revoked purchase with dedicated test accounts.
   Recheck retention and active revisions. Record elapsed time, recovery point and discrepancies.
   Keep traffic stopped on any mismatch. Revert to the frozen compatible pair and repeat the check.
   Never let an older version of Ayrport write to the new data. Once writes resume, reconcile intervening
   changes before considering rollback.

Then [turn features on again](#turn-features-on-one-at-a-time) in the same order.
