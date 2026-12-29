---
title: Plan for migrating item enforcement
description: "How to transfer item decisions to Administration without releasing restricted Ayrport content."
---

This is a migration plan. Today `ReportableContent` accepts title, comment and collection reports. Accounts records
the decision and Ayrport applies `HiddenAt`. Gamelets inherit their parent title's decision. Delegating editorial work
does not transfer this authority or grant access to hidden content.

## Decision ownership

1. Keep reporting in Ayrport and resolve each subject and item against the caller's current rights. Submit only the
   durable instance ID, resource kind, item ID, reported revision, authorized evidence references and an idempotent
   intake ID to Administration. Restrict operator review to a named case. Recheck the subject, separate decision and
   appeal reviewers and record the authority, reason, deadline and notice receipts there.
2. Replace the direct assignment to `HiddenAt` with an Ayrport restriction store keyed by installation, instance,
   kind, item ID and independent ground ID. Retain the latest revision and a release tombstone per ground. The
   effective block remains active while any ground remains. Appeals can release only the ground under review.
   Preserve owner withdrawals and creator moderation independently.
3. Consume the authenticated item feed separately from billing, admission and identity events. Validate its scope,
   epoch, sequence and schema before applying a whole page. Commit rows, effective visibility, cursor and an
   invalidation outbox together. An exact replay has no effect. Stop and alert on a gap, fork or changed epoch.
   Rebuild from a signed complete snapshot in a staging table and reconcile before allowing any releases. Retain
   known restrictions through an outage. For urgent restrictions require an expedited delivery and a verified
   public denial even if normal polling has stalled.
4. Acknowledge the applied version per resource only after invalidation succeeds. Use a durable removed-object
   receipt when applicable. Require a new, explicit approval to release a restored or reused ID. Never open access
   on receipt of an unknown release.

## Serving checks and proof

| Resource | Enforcement and synthetic checks |
|---|---|
| Title and release | Reuse `GameReadService` for new access, existing launch tickets, renewals, sessions, game files, private previews and native editions. Recheck every file and range request. Revoke open sockets. Exercise direct links and embed origins |
| Gamelet | Retain the parent gate and add a child gate for cards, launch, completion, awards, project files and parent embeds. A child restriction must leave unrelated works unchanged |
| Discovery | Apply effective visibility before counting and paging results, including search, Explore, featured selections, jams, saved cards, public profiles, recommendations, sitemap and social previews. Hide stale selections without erasing their history |
| Media | Gate originals, derived art, audio, captions and collection covers on every request. Invalidate output caches and CDN variants and deny stale validators. Record purge proof and distinguish a fresh denial from an already downloaded copy |
| Comment and collection | Cover direct links, replies, likes, counts, public and unlisted collections, forwarding and notifications. Suppress comments when a parent title is blocked. Offer the owner only the permitted status, appeal and withdrawal actions |
| Creator | Apply the identity feed on top of item restrictions. Check role and membership again when addressing a notice. Losing a role must end access even if the old session remains valid |

An effective release must pass current publication, audience, admission, plan, founding catalog, safety and
profile checks again. Never turn an old hidden entry public by changing an operator assignment.

## Evidence and cutover

- Store evidence separately from the content database with restricted, expiring case access. Capture only necessary
  material. Review text and inert renditions on a separate locked-down origin. Never execute packages, gamelets,
  embeds or remote scripts in the operator's session. Log retrieval by reference. Check holds before purge, account
  erasure, workspace loss or backup restore. Reconcile holds before allowing restored workers to delete anything.
- Migrate with a read-only baseline. Compare scope, kind, ID, status, grounds and version for every hidden item.
  Exercise a populated and an empty installation. Then freeze old writers, drain pending decisions and notices,
  import the delta, reconcile receipts and invalidate affected caches. Require zero missing or broadened restrictions
  before switching authority. Keep the staffed emergency contact available during the freeze.
- Before the first new write, roll back by restoring the old authority with its complete snapshot. After the first
  write, keep the former authority read-only. Freeze decisions and reconcile every new revision before any recovery.
  Test replays, concurrent blocks, stale releases, changed owners, held deletions, feed outage and a full restore.
  An independent reviewer must reproduce denials and an authorized appeal without disclosing unrelated private work.
