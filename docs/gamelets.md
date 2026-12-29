---
title: Gamelets
description: "Declare short challenges in the full game's package, preview the exact published content and launch it from Explore."
---

A gamelet is a short challenge built into your game. Choose **Explore** in the bar at the top, or at the bottom of a phone,
to play a shuffled feed of challenges from public games. The full game and all its gamelets share one discussion,
thread history and game like. Signed-in players can earn progress and optional achievements
on the full game.

To add one: [declare it in the package](#prepare-a-challenge), [start it when the launch asks for it](#route-the-launch), try it
in Studio's private preview, then [publish it](#publish). A script can do the same [through the API](#publish-through-the-api).

## Prepare a challenge

For a [paid title](creator-marketplace.md#package-a-gamelet-or-story-excerpt), include a self-contained
`gamelets/<slug>/index.html` and the free challenge's assets in that folder.

For a free title, use the same levels, assets, controls and simulation as the main game. Make the challenge
selectable by its stable slug from your game's own menu. Explore launches that same
`index.html` with the selected slug in the URL fragment. Every challenge in the release uses
the same entrypoint. New submissions cannot supply a separate HTML file, script or URL.

Declare the challenges in `ayrport-game.json` beside `index.html` in the full game's ZIP.

```json
{
  "schemaVersion": 2,
  "runtime": "web",
  "entrypoint": "index.html",
  "gamelets": [
    {
      "slug": "five-lights",
      "title": "Five lights",
      "objective": "Light five stars in ten seconds",
      "durationSeconds": 10,
      "achievementId": "first_challenge"
    }
  ]
}
```

Use up to 20 unique lowercase slugs of 1–64 ASCII letters, digits and single separating
hyphens. Use single-line text with a title of 1–80 characters and an objective of 1–200.
The duration is an integer of 5–120 seconds. Omit `achievementId` for no award. Otherwise
define it on the parent game before staging the challenge. Keep the whole manifest within
32 KiB. The `gamelets` array is optional. Existing games can keep using their ordinary
package without it.

### Route the launch

At startup, inspect the URL fragment before restoring saves, logging a play, or starting
the normal game services bridge. Match the slug against the modes in your build. Reuse
the same challenge factory that your in-game menu calls. For example, this sketch assumes
`game` provides the full game's mode lookup and startup functions.

```js
const params = new URLSearchParams(location.hash.slice(1))
if (!params.has('ayrport_gamelet')) {
  game.startNormally()
} else {
  const challenge = game.challenges.get(params.get('ayrport_gamelet'))
  if (!challenge) throw Error('Unknown challenge')
  game.startChallenge(challenge, {
    embedded: true,
    host: params.get('ayrport_origin'),
    nonce: params.get('ayrport_nonce'),
    save: false
  })
}
```

Use the [host protocol](#host-protocol) for this embedded path. Keep normal saves,
scores, preferences and achievements untouched. The Ayrport player handles completion
and any approved achievement. Fail closed on a missing or unknown slug. Start muted,
give players time to see the goal, and suspend the clock on pause. Support a narrow
phone, rotation, keyboard input and reduced motion.

## Publish

1. Upload your game ZIP, preview the full game and activate the validated release. In
   Studio, open Gamelets and choose a declaration from the active release.
2. Stage and preview its revision. Test touch, keyboard, pause and replay. A preview
   never earns progress. The parent game can still be a draft.
3. Set the parent audience to Public and publish it before enabling a reviewed revision.
   Each game can have 20 slots including drafts and disabled challenges.
4. For updates, keep the same slug and revise the existing slot. Changing or removing
   a declaration immediately takes its incompatible revision offline. Stage the changed
   declaration, preview it and enable the matching revision. A release with an identical
   declaration can reuse the enabled revision. Disable it first if you want to keep it
   offline across releases or rollbacks.
5. Retire a gamelet only when permanently removing it. Retirement frees its slot and
   deletes revisions. The slug stays reserved. Disabling keeps revisions and allows
   future publication. Both preserve the player's recorded progress.

Project challenges reuse the release's [retained storage](workspaces.md#limits).
Preview, warmup and play count as downloads of the publisher's workspace. Withdrawing or restricting
the parent hides its gamelets as well.

### Publish through the API

Use an editor's [personal API key](contracts.md#api-keys) scoped to the target workspace.
Read and Write allow you to stage a private revision. Publishing also requires Publish.
Keep the key on the app origin. Never include it in a game build, player URL or game host request.

This example uses curl and jq. Set `app` to the app origin and `game` to the full game's ID.
Read `AYRPORT_API_KEY` from your secret store. Avoid logging requests or enabling shell tracing.

```bash
set -euo pipefail
api() {
  curl --fail-with-body -sS -H "Authorization: Bearer $AYRPORT_API_KEY" "$@"
}
workspace=$(api "$app/api/api-keys/current" | jq -er .workspaceId)
base="$app/api/workspaces/$workspace/games/$game/gamelets"
list=$(api "$base")
jq '.declarations' <<<"$list"
draft=$(jq '{entry:"project",slug:"five-lights",releaseId}' <<<"$list" | api --json @- "$base")
id=$(jq -er .id <<<"$draft")
jq '.revisions[0] | {id,entry,available,title,sha256}' <<<"$draft"
```

Check the revision against your intended release and play it in Studio. After review,
run the following command in the same shell to publish that exact revision.

```bash
jq '{stateToken,revisionId:.revisions[0].id}' <<<"$draft" |
  api --json @- -X PUT "$base/$id/publication"
```

If a concurrent edit changes the state token, fetch the list again and review the changes.
See the [HTTP contract](contracts.md#gamelet-publishing) for revisions, rollback and disabling.

## Opening Explore

Explore also shows stories, poems, graphics and music. The types take turns, and people choose in
[their settings](playing.md#choose-what-explore-shows) which of them they see and in which order. Everybody starts with
**Random**, where every title is as likely as any other.

On Home and the Games page, Ayrport can prepare the first shuffle and public illustration at low
priority. On supported browsers it also prepares the isolated launch of its first challenge
and fetches its package if it is at most 20 MiB. The player waits to run game code or
audio until Explore opens. A direct visit to Explore reuses that page and launch even
if the download is still in progress. A link to a specific challenge takes precedence.

In the feed, Ayrport prepares the next games as soon as the card on screen has loaded. With enough memory
it also starts the very next one, [paused, silent and out of sight](contracts.md#playing-a-gamelet), so that
it only has to appear: beside a card that isn't a game on devices with 4 GB, beside a running game with 8 GB.
This needs a browser that says how much memory there is and can move a live frame, such as Chrome or Edge.
Paint your first frame and send `ready` also while you are paused, and start your clock at `resume`.

Preparation expires after 90 seconds, or after ten minutes for a started game. Hiding the tab, changing accounts or leaving for
another page discards it. Offline, data-saving, very slow and low-memory devices skip
preparation. Detected metered, cellular or 3G connections and browsers unable to move
a live frame keep only the first page and artwork. Package bytes count toward the
publisher's downloads. Preparation never records a play or earns progress.

Swipe up to advance and down to replay the preceding challenge. The arrows and Page Down
or Page Up work too. Only one game plays during a slide. The outgoing card is a static
image and the incoming card shows the game's illustration while loading. Players who
prefer reduced motion switch cards without the slide.

A win can be sent to a friend as a link with the time it took (`/explore?game=…&gamelet=…&beat=8.4`). The time runs from
`started` to the first `result` or `completed` and stands still while the card is paused. It is measured in the player's
browser and never stored, so it earns nothing. On such a card, and on the day's challenge (`/explore?daily=1`), the feed
stays after the round and shows how it went, instead of moving on.

## Host protocol

Each launch gets a separate game origin. The host supplies its app origin and a fresh nonce
in the URL fragment. Verify the parent window, exact origin, channel and nonce on every message.
Send responses only to that origin. See [Playing a gamelet](contracts.md#playing-a-gamelet)
for the ticket exchange and message envelope.

| From the host | Document behavior |
|---|---|
| `initialize` | Accept once. Read `paused`, `muted`, `autoplay` and `reducedMotion` from the payload. Paint the first frame and send `ready`, also when `paused` is true, then `started` when play begins. |
| `pause` and `resume` | Suspend timers, animation, held inputs and audio during a pause. Handle duplicate commands safely. |
| `mute` | Apply the boolean `payload.muted` to any audio, and send `audioState`. |
| `restart` | Reset the simulation, clear stale input and timers and start another attempt. |
| `dispose` | Release listeners, timers, animation loops and audio. |
| `stay` | The feed didn't move after your `previous` or `next`. Undo any swipe animation of your own. |

| From the document | What the host does |
|---|---|
| `loading` | Moves the card's loading bar. `payload.fraction` goes from 0 to 1. Only before `ready`. |
| `ready` | Shows the game. Add `payload.audio:false` when it has no sound, so that the card offers no sound button. |
| `started` | Counts the round as begun, and starts its time. |
| `result` | Records the outcome while your ending still plays. |
| `completed` | Ends the round and moves the feed on, or shows the result of a round that [someone was challenged to](#opening-explore). |
| `replay` | Restarts a finished round, for a replay button of your own. |
| `previous` and `next` | Moves the feed, for swipes your game receives. The host answers `stay` when it can't move. |
| `hostPause` | Pauses the card, for a pause key or button of your own. |
| `audioState` | Updates the sound button. `payload.state` is `playing`, `muted`, `silent` or `blocked` (the browser needs a tap first). |
| `error` | Replaces the card with an error and a retry button. |

Send `result` with `payload.outcome` set to `won`, `lost` or `timeout` when the round ends.
This lets Ayrport record the win immediately while your game shows its own reward or
ending. Keep that moment brief and let the player skip it. Send one `completed` with the
same outcome when the ending finishes to advance the feed. Ayrport also advances after
five seconds of active time if `completed` never arrives. Games that send only `completed`
still work and advance immediately.

Reserve `error` for runtime failures. The host can record a signed-in player's first win against the
stable gamelet ID, even after the publisher changes revisions. The server chooses any achievement
from the live revision and published game definitions. Wins are client-reported. Choose rewards
appropriate for that trust level. The frame has no access to player identity, saves or social actions.

Wins reported [from the full-game menu](contracts.md#winning-a-gamelet-from-the-full-game)
use the normal game bridge. They count toward the same progress and one-time achievement
as the corresponding Explore challenge.
