---
title: Previews and gamelets
description: "Publish independent previews of a multimedia title, including playable challenges and reading excerpts."
---

A public preview is a separate short website. Every file in its folder, and every file that it
[shares with the full title](#share-files-with-the-full-title), should be safe to give away, even when the full title
requires a purchase. The full title and all its previews share the same audience, moderation, discussion and likes.

## Prepare a challenge

Put the full page in `index.html` and a playable challenge in
`previews/five-lights/index.html`. Give the challenge its own relative assets and scripts, or
[share the full page's](#share-files-with-the-full-title).
Declare both in the ZIP's root `ayrport-game.json`.

```json
{
  "schemaVersion": 3,
  "runtime": "web",
  "entrypoint": "index.html",
  "action": "play",
  "categories": ["game"],
  "previews": [{
    "slug": "five-lights",
    "mode": "challenge",
    "title": "Five lights",
    "objective": "Light five stars in ten seconds",
    "durationSeconds": 10
  }]
}
```

The [schema](../spec/artifacts/release.schema.json) permits up to twenty previews.
Use a unique lowercase slug of up to 64 characters, with single hyphens between groups
of letters and digits. A challenge requires an objective and 5–120 seconds. Other modes
allow 1–120 seconds. A `clip` can play a short film or audio excerpt, `view` can show a
cover and `continue` targets an approved route. [Paid titles](paid-artifacts.md) have
additional conditions including a separate media file for each clip.

### Share files with the full title

A preview has its own origin, with the files of its folder at the root. It can also load files of the full release that
its declaration names in `shared`. A game engine and its data then ship once instead of once in every preview.

```json
{
  "slug": "five-lights",
  "mode": "challenge",
  "title": "Five lights",
  "objective": "Light five stars in ten seconds",
  "durationSeconds": 10,
  "shared": ["index.js", "index.wasm", "index.pck"]
}
```

- Each entry is the exact path of one file in the release, up to 100 for a preview. Patterns and folders don't work.
- The preview loads a shared file at the path that it has in the release: `index.wasm` is `/index.wasm` in both.
- `index.html`, `ayrport-game.json` and files under `previews/` can't be shared. The page of a preview is always its own.
  It may be a copy of the full page that [starts another round](#start-the-right-round).
- Ayrport refuses the package when the release doesn't have the file, or when the preview's folder has a file of the
  same path.
- Approving a preview approves these files too. Everybody can then download them without buying the title. In a
  [paid title](paid-artifacts.md#preparing-a-release), only engine files, styles and fonts can be shared.

### Start the right round

Each preview starts at its own `index.html`. Do not redirect to a full page, depend on
saved data or try to read sibling folders. Support keyboard and touch,
start muted and respect pauses and reduced motion.

Only a challenge talks to Ayrport and can record a win. Its page opens with a fragment that has its slug, as
`#ayrport_gamelet=five-lights&ayrport_origin=…&ayrport_nonce=…`. A page that loads the [SDK](game-services.md) reads the
slug from `Ayrport.game.gamelet`, which is `null` everywhere else. Start that round and follow the
[host protocol](#host-protocol). One page can so hold the full game and every challenge. Send `error` for a slug it doesn't know.

The other modes open without a fragment and are shown at once. For `continue`, see
[declared routes](artifacts.md#explore-and-the-full-title).

## Publish

1. Upload the ZIP and check the full release. In Manage choose **Previews** on the current version.
2. Stage each slug and inspect the exact private revision. Try replay and pause on a phone.
3. Publish the parent publicly before approving a revision for Explore. For a paid replacement,
   follow the [review and activation sequence](paid-artifacts.md#configuration-and-activation).
4. A new release requires new approval even when the files have not changed. A disabled
   slot can return. A retired slug stays reserved. Confirm the effect on sales before withdrawal.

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
base="$app/api/workspaces/$workspace/works/$game/previews"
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

Check the approved card as a guest. Only the selected folder and its shared files should load. The full
artifact still requires a separate authorized launch. See [Explore](playing.md#explore)
for discovery and [the API contract](contracts.md#the-explore-feed) for paging.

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
stable gamelet ID, even after the publisher changes revisions. Wins are client-reported. Choose rewards
appropriate for that trust level. The frame has no access to player identity, saves or social actions.

Wins reported [from the full-game menu](contracts.md#winning-a-gamelet-from-the-full-game)
use the normal game bridge. They count toward the same progress
as the corresponding Explore challenge.
