---
title: Studio rollout and verification
description: Rehearse a clean installation, verify the release and enable each Ayrport capability in order.
---

This release uses a single schema 3 web artifact and an optional private `artifact-v1` project. Use a **fresh catalog** or a separately prepared and verified migration. Do not point this release at an unprepared catalog. There is no automatic conversion of earlier games, books, poems, graphics or music.

## Decision record

One installation operator can own all stages. Keep a private record for each decision with the operator, time, candidate commits, API and processor image digests, effective flags, evidence, unresolved risks, rollback target and explicit go or hold decision. Keep raw project data, personal details, tickets, secrets and provider requests out of this record. Local development results do not authorize activation.

Before enabling traffic, inventory previous publication and purchase obligations, pending refunds and reports, erasure requests, legal holds and any creator exports. Stop writers, capture matching database and object backups and rehearse [recovery](operations.md) offline. A reset requires separate approval and a resolution for every affected customer. Preserve required financial and moderation evidence and replay outstanding erasures. If anything is unresolved, keep the original deployment isolated from the new catalog and hold the transition.

## Stages

Advance one stage at a time. Repeat the checks after every relevant configuration or image change. Review the [operational alerts](operations.md#daily-checks) at each stage.

| Stage | Evidence required to advance | Hold or reverse when |
| --- | --- | --- |
| Readers | Apply migrations to the offline target. Verify `ArtifactProtocol__Version=3`, the processor digest, `--artifact-protocol`, discovery, isolation headers and approved public playback. Check a guest, a member, a revoked user, a hidden work and a restored instance. | Schema mismatch, access drift, storage mismatch, unexpected requests, broken input or missing saves |
| Private authoring | Allow only the test workspace to write. Exercise autosave, concurrent edits, import, export, restore, private test, cancellation, keyboard use and a real phone. Confirm other users cannot retrieve source. Keep paid publication and model access off. | Lost edits, stale version approval, quota bypass, private file exposure or an inaccessible essential action |
| Approved free publication | Check an inactive version against its source, activate separately, review the listing and independent preview, withdraw it and test moderation and reporting. Validate a second version and rollback. | Stale preview, wrong audience, an unreviewed release going live or inconsistent removal |
| Paid publication | Follow the [paid checklist](paid-artifacts.md) with test payments. Verify the exact replacement, guest sample, purchase, duplicate event, buyer access, dispute, refund, denial and reapproval. Confirm policies, seller permissions, receipts and external provider settings. | Any charge, entitlement, preview or approval mismatch. Suspend checkout and reconcile external sessions |
| Optional builds and AI | Verify sandbox isolation and limits under the actual cluster policy. Use an approved provider and a disposable project. Check consent, selected text, diffs, cancellation, undo, spending limits, retention and provider reconciliation. | Unapproved data leaves the workspace, an unsafe tool executes, costs diverge or a limit fails. Disable the affected integration |
| Broader eligibility | Repeat the creation matrix, client checks, deployment tests and restore drill. Compare budgets and input times on real devices and the target network. Review support and accessibility outcomes after each cohort. | Any unresolved critical or high issue, skipped mandatory check, performance regression beyond the agreed budget or missing owner decision |

Where a host lacks a cohort switch, run the trial on a separate restricted instance. Start with local exports until the build service passes its isolation checks. Do not enable a provider to complete a manual Studio trial.

## Stop and recover

Pause new writes, release activations, jobs, paid checkout and affected integrations. Preserve access for existing buyers through a verified compatible reader when safe. Keep a record of accepted writes and provider events. Roll back only to binaries compatible with the current database, files and wire contract. Never attach pre-cutover binaries to the new store. Restore a matched pair offline and reconcile access, payments, erasures and legal holds before reopening. Repeat the drill after the first two stable releases and before retiring recovery copies under the retention policy.

## Review evidence

Three independent reviews used Ayrport `f7fa22e` as their base, with Accounts `9945f3f`, connectors `56f25bf`, infrastructure `8959645` and marketing `89b3e8c`. They inspected the source and candidate fixes. Engineering ran the checks on disposable PostgreSQL, local storage, Chromium and a test Accounts service. Live cluster and payment systems were outside the exercise.

| Review | Reproducer and effect | Remediation and regression check |
| --- | --- | --- |
| Creator and accessibility | High. Switch theme or open a video on a narrow screen. Text could lose contrast and playback controls could collapse. Medium. Interrupt a save, replace a draft with the keyboard or compile against a changed release. | Studio uses theme colors, scrolling media controls, named confirmation dialogs, guarded imports and an explicit comparison or retry. Angular tests cover 409 responses including ZIP responses, undo, focus and failed saves. |
| Runtime and privacy | High impact on playback. Request linked assets concurrently, cancel during a read, or redeem a ticket without loading the document. A valid test could lose files or a failed launch could be mistaken for delivery. | The delivery service waits in a bounded queue, rechecks access and expiry and records successful entry delivery. Saving also asks the creator to confirm playback. Check the artifact delivery tests, private browser test and migration. |
| Data and commerce | High. A removed release could block restoration, while changes to some records could escape comparison. Medium. A replacement listing could show the old public release. Saving against an obsolete external revision could strand a draft. | Compare full record fingerprints and object bytes. Distinguish inactive tombstones from invalid active pointers. Review the exact [paid release](paid-artifacts.md) offline. Require explicit reconciliation and both revisions for connector edits. Check restoration, SQL rejection cases and connector integration tests. |

The three reviewers rechecked the fixes. See the [creation matrix](../test/creation/artifact-baseline.md) for commands. The initial local recovery rehearsal copied 30 release files (51,281 bytes) and checked the reader could serve a public entry and deny private access. The check detected changed ledger data. A synthetic 80% provider budget alert fired. The post-review rehearsal copied 64 release files (85,735 bytes), matched the database fingerprints and verified HTTP 200 for public launch and 404 for private launch from a restored reader. All eight targeted integration scenarios passed in Chromium, including reruns of Explore and the two-browser statistics check. The optional assistant used a test response. The browser suites with simulated API responses also exercised the five paid categories, preview access, purchase history, navigation, labels and collections. Repeat with the deployment candidate and real operational controls.

## Checks after removing older formats

Three reviewers rechecked the cleanup against Ayrport `5df7e0d`. Verify direct title, featured list, media and moderation routes after clearing a test release manifest. None should expose the work to a guest. A draft without an active release must still be editable. Confirm public artwork requests allow only the live selection while an editor can preview a staged image. Check Recently Played with more offline entries than the list limit and confirm a valid earlier work remains reachable. Finally, disconnect the checkout verifier in the test fixture. Catalog and title details must suppress the offer and existing purchase rights must remain intact.

Historical database columns, migration history, erasure safeguards and the `game` storage identifier are retained. Publication uses the validated release profile for presentation and commerce. No pre-cutover format has a separate editor or player.

## Remaining launch gates

- Test builds on the target runtime, including network denial, processor parity, quota enforcement, cross-origin isolation and cancellation. Shared builds and AI remain opt-in. The assistant proposes changes to selected text. Browser tests substitute model responses, and the OpenCode integration exercise used a simulated provider.
- Repeat on physical touch devices and supported browsers. An instrumented 2D export accepted the first keyboard jump in about 10 seconds under concurrent local load. A separate Godot exit probe reported an allocator diagnostic. Investigate with `STRICT_GODOT_EXIT=1` before approving that runtime for production.
- Run complete clean CI and the full deployment suite on the final revisions. Targeted and emulated checks cannot substitute for full staging, policy approval, payment reconciliation, or a live restore rehearsal.
