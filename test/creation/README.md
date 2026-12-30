# Creator Studio trials

These are local, disposable experiments and regression checks. Run the prototypes on a separate loopback origin.
Never load user files, live credentials or published saves into them. See [compatibility](compatibility.md)
for release checks. Browser emulation is useful for layout and interaction regressions. Leave the human and
physical-device columns open until someone actually performs the trials.

## Starting material

Run `node --test test/creation/starters.test.mjs`. The [inventory](starters.json) pins all six original SDK story
folders, including their SVG art, and the example web game's source. The [repository notice](../../NOTICE)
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

The current title-first form requires a name before showing the editor. New story examples appear after
creation. Games require an external build. A saved draft is shared among workspace editors, while an MCP save
creates a separate release. Measure the first blocked step in each path before comparing the prototypes.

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
