---
title: Story publications
description: "Create and publish stories with the API, review excerpts and control access to listings and reader sessions."
---

A story and a game share the same workspace, publisher role, slug namespace, upload pipeline, quotas, audience rules, saves, media, moderation and publication identity. This applies to personal and team workspaces. A story uses a web release. Its excerpts are reviewed entries into the same release.

For a [paid story](creator-marketplace.md#package-a-gamelet-or-story-excerpt), package each free scene and its reader
in `excerpts/<slug>/`. Publish at least one excerpt before opening sales.

## Turning stories on

Four switches turn on parts of stories, and all are off by default. Running the API directly with Development settings turns them on. [Stories configuration](configuration.md#stories) has their environment variables and Helm values.

| Setting | Effect |
|---|---|
| `Stories:Reading` | Player details, media, reading sessions and in-session access, including editor reader previews |
| `Stories:Discovery` | Catalog and Home when reading is on |
| `Stories:Uploads` | New titles, listing updates, package and media uploads, release labels and notes, gallery edits, activation and parent publication. Uploads also need a configured processor. Unpublishing and removal of media and inactive releases stay available, unless a moderator hides the title. |
| `Stories:Excerpts` | Sample publication and playback, with public discovery subject to the other controls and a live parent |

## Create, edit and publish

Create a private draft with `POST /api/workspaces/{workspaceId}/games`. For a story send a body like this.

```json
{
  "kind": "story",
  "slug": "the-lights-on-wren-hill",
  "title": "The Lights on Wren Hill",
  "description": "On the lighthouse keeper’s last watch, a light answers from the hill.",
  "work": {
    "author": "Ayrport Originals",
    "language": "en",
    "minutes": 5,
    "credits": "Original illustrations and synthetic English narration.",
    "narrated": true,
    "accessibility": ["Silent reading", "Reduced motion", "Keyboard controls"]
  }
}
```

- Use a language tag such as `en` or `es-MX` of at most 35 characters, and an estimated duration between 1 and 1440 whole minutes.
- The author credit is required and may contain up to 160 characters. Give up to 2000 characters of additional credits and up to 12 distinct accessibility labels of 60 characters each.
- What sorts the story, such as its style, are the [labels](labels.md#label-a-title) this Ayrport offers. Send them when you create the story or with a listing update.
- The default for omitted kind is `game`. Kind is immutable. Poems, graphics and tracks have `work` too, without `minutes` and `narrated`, and games don't. On an update supply the full `work` object, or leave it out to keep it, alongside the regular [listing fields](contracts.md#game-page-details), audience and latest state token. Its `suitability` and `contentNotes` are listing fields too.
- Upload, review and publish the parent through the [usual workspace routes](publishing.md). Write, upload and publish permissions stay separate. Use the current state token and expected publication target. A publishing key must have the relevant editor permissions for the workspace.
- Wrong content notes are [reported](workspaces.md#moderation) like anything else about a title. Taking a parent offline removes its reading and public excerpt access. The player can still export or delete their own saves.

## Find and read

The public games catalog and games detail pages stay game-only. `GET /api/stories` returns `{items, nextCursor}` with up to 24 story cards, using the same base fields as a game card plus `kind`, `work` and `requiresAcknowledgement`. Search with `q` for title, description, author or publisher. Send `nextCursor` back as `cursor` with the same filters for the next page. Use the catalog's `sort` and the optional `language`, `minMinutes`, `maxMinutes`, `narrated` and [`label`](labels.md#filter-by-labels) filters. For combined search, run both catalog queries and keep results grouped by kind.

Stories with [mature themes](contracts.md#mature-themes) are left out unless the request has `includeMature=true`. Launch via `POST /api/stories/{id}/launch` rather than the game launch route.

A story's page has **Read** (or **Resume**), and **Watch** for a story that can narrate itself.

In the full reader, use **Speed** beside Pause to change the pace of narration and silent auto-advance from 0.5× to 2×. Ayrport
remembers the speed for every story, in this browser or, once you sign in, in every browser. It is also under **Settings**,
**Feed and playback**. Manual reading stays self-paced, and Explore excerpts keep their original timing.

The speed selector appears for stories built with the current [reference reader](../sdk/stories/README.md#hosting-an-excerpt) and custom readers that support the control. For a previously published book, rebuild the ZIP and publish an updated release to enable it.

Use authenticated `GET /api/continue` for up to eight general-audience titles with confirmed cloud autosaves. Entries are ordered by recency and checked for current access. The response omits save contents and reading choices. Do not cache this list across readers.

Home displays up to four recent titles. For guests the browser compares committed device bookmarks with the ordinary public listings. When bookmarks are missing from the first page, it can check two additional pages per catalog, up to 72 titles of each kind. It stops early when all saved titles match or the catalogs end. These requests carry no bookmark IDs, timestamps, passages or choices. A title outside that window can still resume from its own page when accessible. Even at the final scene, readers can resume a passage or explicitly confirm starting over.
