# Creator Studio trials

These are local, disposable experiments and regression checks. Run the prototypes on a separate loopback origin.
Never load user files, live credentials or published saves into them. See [compatibility](compatibility.md)
for release checks. Browser emulation is useful for layout and interaction regressions. Leave the human and
physical-device columns open until someone actually performs the trials.

## Starting material

Run `node --test test/creation/starters.test.mjs`. The [inventory](starters.json) pins all six original SDK story
folders, including their SVG art, the [Lantern](../../sdk/lantern/) and [Ember](../../sdk/ember/)
starters and winning replays, and the example web game's source. The [repository notice](../../NOTICE)
covers those directories. Retain the Apache license, original SDK notice, attribution and a record of changes
when redistributing them. Preserve both OFL texts beside any packaged reader fonts. Review a changed component
before bumping its revision and digest. This inventory only covers the listed source directories. The test
prototypes and production site branding are excluded from the starter set.

| Input | Decision for the trial |
| --- | --- |
| Bundled templates | Use only the reviewed revisions, with their notices. A defective revision can be withdrawn from the chooser without deleting existing work. |
| Future bundled art, sound, fonts, voices and code | Record author, source, license, derivative and commercial rights, required credit, dependencies and revision. Hold any item with missing evidence. |
| Other catalogs, user work and downloads | Exclude unless individual reuse rights are documented. Access to play or purchase does not convey remix permission. |
| Recordings and uploads | Use synthetic fixtures. Require rights and consent for identifiable contributors before sharing real material. |
| AI providers | No external requests in the baseline. Require operator configuration, verified terms covering commercial use, retention, training and eligibility, disclosure of selected inputs, and a positive installation budget before live use. |

## Run the trial

At the [baseline revision](compatibility.md), the form required a name before showing the editor,
story examples appeared after creation and games required an external build. Compare that workflow
with the current starter previews and native kits. A saved draft is shared among workspace editors.
An MCP save creates a separate release. Record the first blocked step in each workflow.

1. Use synthetic materials and reset the workspace between attempts. Give the same goal to eight first-time
   participants per priority workflow. Alternate which interface each tries first. Include narrow screens and
   keyboard-only attempts. Separately rehearse switching between an external assistant and an active draft.
2. Ask each creator to change a scene or rule, preview the result, and reopen their version. Start the timer when
   the task is read and stop at the correct reopened version. Mark intervention as assisted and timeout at 15 minutes.
   Report unfinished attempts in the denominator. Invite a voluntary return within seven days.
3. Compare manual and optional assisted paths using matched briefs. Have reviewers judge coherence, preserved
   intent and usability without knowing the authoring method. Report daily aggregate attempt counts and median
   completion times alongside completion rates. Record operator time and total provider costs per completed work.
4. For games test a modest Android device and an iPhone. Measure foreground frame intervals over five minutes,
   restarting after each finish. Track accidental inputs, loss and recovery, camera visibility and touch reach.
   Record the hardware, browser and rendering mode. Exclude background intervals.

| Owner | Proposed threshold to expand | Status at baseline |
| --- | --- | --- |
| Product operator | Six of eight finish unaided within 15 minutes and three return in seven days | Human trial pending |
| Product operator | Assistance improves completion or reduces median time by at least 25% with no loss in blinded quality | Pending |
| Play reviewer | Six of eight finish the tutorial, four replay voluntarily, at least 95% of measured frame intervals at most 33.34 ms on each target phone | Physical devices and players pending |
| Installation operator | Start with zero provider spend. Before live calls set positive hard limits. Pause expansion if pilot support exceeds two hours a week or a cost limit is exceeded. | Live inference off |
| Independent reviewer | No data loss, unauthorized access, silent publication, spend bypass, paid leakage or inaccessible critical path | Repeat for each wave |

Use only an anonymous session number, interface, device class, outcome, elapsed time, intervention count and
coarse failure category. Collect voluntary returns by anonymous tally. No prompts, titles, user identifiers,
creative output or analytics events. Keep session notes local and discard after aggregation. Record only
aggregate results. Engineering can advance on reproducible automated checks while unmet field criteria
continue to block public rollout.

## Pre-expansion installation snapshot

Use the [configuration matrix](../../docs/configuration.md), [workspace limits](../../docs/workspaces.md#limits)
and [draft contract](../../docs/contracts.md#drafts) when repeating these tests on a different install.

| Area | Rehearsal settings and design decision |
| --- | --- |
| Capabilities | The default catalog allows game and story. Story uploads and reading have separate switches, off by default. For the API rehearsal explicitly enable game, story, poem, image and track, story uploads, discovery and reading, isolated local processing, local storage, a disposable PostgreSQL database and a test Accounts issuer. |
| Access | Stand-in Accounts grants publishing to the workspace. Exercise Owner, Member, Viewer and anonymous access separately. Editors can still edit existing drafts with lapsed publishing rights. Check creation, version saves, inference and publication independently. Never authorize a draft through an external assistant key. |
| Capacity | The test issuer sets null limits. Confirmed titles consume a slot even while private. Browse before creation. Uploads still have a 256 MiB ZIP ceiling. Check retained bytes before copying sources. Connected previews can consume monthly delivery. Use disposable playtests for iteration. |
| Conflicts | An editor shares one revisioned draft per title. A version can arrive separately, even out of upload order. Check local edits, draft revision and a release-change counter under lock. Offer comparison before replacing another editor’s changes. |
| Private input | Keep private suggestions out of team autosaves, release packages, logs and telemetry. Limit outgoing context to a reviewed selection. Budget and authorization failures leave the manual editor usable. |
| Origins | Existing app and per-launch game hosts remain separate. New quick tests use only a pinned kit on an isolated origin with disposable saves. Check origin, frame and nonce. No scripts on the editor origin. |
| Upgrade | Fresh title checks cannot establish retained-title compatibility. Preserve the upgrade exercise in compatibility.md as a release requirement. |

### Writing pilot decision

Keep live inference off pending creator trials and provider review. Rehearse the two tasks
below in separate empty drafts, with and without suggestions. Alternate the order. Include
a reader of the language for the right-to-left task. Have a second reader rate the finished
piece against the brief without seeing which condition produced it.

| Task | Success |
|---|---|
| Rewrite one verse of a short poem while preserving the first and last lines and a verbatim excerpt | Reopen the draft, verify spacing and direction, undo a later change without losing an independent edit |
| Turn one opening scene into two different endings. Offer just the first path to visitors | Read both endings privately and inspect the standalone reader as a visitor. Unapproved scenes, captions, recordings and choices must be absent |

Record completion, median time, interventions, intent rating, attempts, billed tokens and
operator cost per success in aggregate. No prompts, draft text or account identifiers belong
in this report. Require a higher completion rate or at least 25% less median time without a
drop in blind quality. A simulated provider verifies the mechanics only. It cannot establish
creative quality, human completion, real cost or safety of a particular model.
