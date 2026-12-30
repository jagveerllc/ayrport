# W0.1 · Compare a first story edit

**Human trials pending.** This disposable prototype tests whether showing editable text before asking for a title helps writers reach a preview. It has no Accounts, uploads, publishing, providers, analytics or production routes. The original sample and cover are for this test only. Use disposable text. One draft survives refresh in the same tab via session storage. Close the isolated browser context between trials.

From this directory run `python3 -m http.server 8041 --bind 127.0.0.1` and open [the starter](http://127.0.0.1:8041/). For a physical phone, use a trusted development tunnel to the loopback server or serve this folder locally on the device.

## Existing flow at 4b02ea7

Source walkthrough only. The [stack scenario](../../e2e/specs/stack/stories.spec.ts) exercises the empty-scene path. The items below are places to observe, without assuming anyone struggled.

1. [Creator studio](../../../spa/ayrport/src/app/features/studio/studio.page.ts) requires edit and publish rights and an enabled kind to start. On narrow screens **New draft** jumps to the form beneath the title list. Observe whether people find it.
2. Select Story if needed. [Create draft](../../../spa/ayrport/src/app/features/studio/studio-draft.ts) needs a nonblank title and creates a workspace record before examples appear. Watch for hesitation over naming.
3. On the [work page](../../../spa/ayrport/src/app/features/studio/studio-game.page.ts), choose **Open the story editor**. In the [editor](../../../spa/ayrport/src/app/features/story-editor/story-editor.page.ts), start empty or open the Interactive fiction example. Change the opening text. Watch for confusion between scene and title fields.
4. Workspace autosave alone does not unlock a new reader preview. Resolve checks, **Save version**, wait for package validation, then **Read the private preview**. Reopen the title and editor. Record waiting time separately from navigation. The prototype bypasses this processing, so total time differences cannot isolate the effect of the starter.

## Automated rehearsal

Run `CHROMIUM=/usr/bin/chromium python3 rehearse.py` with Python Playwright installed, or omit CHROMIUM to use Playwright's installed Chromium. The script serves this folder on an ephemeral loopback port. One run with Chromium 156.0.8078.79 gave the following results. Times include automation from a loaded starter through the edited text appearing in the reader.

| Browser profile | Completed | Preview | Reopened | Page errors | Human help |
|---|---|---|---|---|---|
| Desktop 1366 × 768, dark | Yes | 0.74 s | Yes | 0 | N/A |
| Touch emulation 390 × 844, light | Yes | 1.01 s | Yes | 0 | N/A |

Both paths passed both endings, literal markup, empty-scene prevention, selected ending recovery, return focus and unavailable storage. These checks provide no physical phone or participant timing evidence.

## Paired observation sheet

Recruit at least three first-time writers for the existing flow and repeat with the same people on the starter. Alternate device order. Include a real phone and a desktop for each person. Cover an explicitly story-enabled self-hosted installation and a separate returning MCP creator. Record the returning cohort separately. Verify edit, create, version, quota and preview access up front. Keep blocked attempts and record the gate. Use fresh test workspaces and browser sessions. Never publish.

Read the same prompt each time. “Start a story from an example. Change the opening to mention a bell. Read your change as a reader. Leave and open the story for editing again. Show where you would change the sentence.” Start the clock with the task visible on the loaded studio or starter. Stop the preview timer when the changed sentence appears in the reader. Check reopen independently by returning to the editor after a same-tab reload. Record pauses before helping. If asked, give one navigation hint and mark the attempt assisted.

Use one row per attempted condition, including abandoned runs. Record anonymous pair codes only, with no content, URLs, account details or recordings. Keep completed observations outside the repository.

| Pair / cohort | Install / device / order | Current or starter | Edit s | Preview s / validation wait s | First pause or block | Errors / hints | Reopened | Completed unaided |
|---|---|---|---|---|---|---|---|---|

Compare each person's pauses and successful reopens per device. Report completed without help over all attempts per condition alongside assisted and blocked counts. Flag order effects. Leave W0.1 open until the observations and independent review are complete.
