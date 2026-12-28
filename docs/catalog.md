---
title: Discover, save and collect
description: "Find games, stories, poems, graphics and music, save what you like, and make collections to share."
---

- [Discover work](#discover-work)
- [Save for later](#save-for-later)
- [Curate a collection](#curate-a-collection)
- [The same from the API](#the-same-from-the-api)

Do you run an Ayrport? [Make an Ayrport your own](customize.md) has the kinds of work it offers, its look and its menu.

## Discover work

An Ayrport with games and stories opens on **Home**. It has what you were in the middle of, the
[featured titles](workspaces.md#operators) and the newest of each kind. The buttons at its top lead to the kinds, and its search
looks through all of them. Without either games or stories, it opens on **Discover** instead, or on the page of its only kind.

**Discover** has everything in one list, and the kinds take turns in it. Each kind has a page of its own too. There you can:

- **search** by title, creator or tag,
- choose [labels](labels.md), such as a genre or a style, above the list or under **Filters**,
- choose a language, or **Show credits** to read who made each work, under **Filters**,
- once you are signed in, choose **Following** to see only the people and teams you follow,
- change the order:

| Order | What comes first |
| --- | --- |
| **Newest** | What was published last. An edit doesn't move a work to the top |
| **Undiscovered** | Work that few people opened or liked lately, by different creators in turn. Equal ones change places every hour |
| **Popular** | What people liked, played and put into public collections in the past week |

**Surprise me** opens one work at random from what the list has. It avoids your last 12 surprises when there are others.

The order never uses what you saved for yourself or a collection that isn't public, and Ayrport keeps no list of what you looked
at for it.

Music plays on while you look around, with its player at the bottom of the page. **Add to queue** on another track's page puts it
after what is playing. Closing the player ends the music and clears the queue.

To see one work at a time instead of a list, open [Explore](playing.md#explore).

## Save for later

Select the save button on a work's cover or page. You find what you saved under **Saved works** on the **Collections** page.

Without an account, up to 100 saved works stay in your browser. After you sign in, choose **Import saves from this browser** on the
same page to copy them into your account, which holds up to 500. If that fails, they stay in the browser.

## Curate a collection

A collection is a list of works in your order, with a title, an introduction, a cover and your notes.

1. Save the works you want in it.
2. Open **Collections** and choose **New collection**. Or choose **Add to collection** on a work's page.
3. Add your saved works, put them in order, write notes and choose a cover.
4. Choose who can see it:
   - **Only me**.
   - **Anyone with the link**. Search engines don't find it.
   - **Everyone**. It is listed on the Collections page and on your profile, and search engines can find it.

You can make 50 collections of up to 100 works each. When you share a link to one, the post shows its title, introduction and
cover. Change it back to **Only me**, and the link stops working.

A collection that others can see shows who made it, so you need a [handle](workspaces.md#handles-and-profiles) to share one.

Only public works can be in a collection. When one goes offline or becomes private, it disappears from the collection for
everyone, with your note on it. It comes back when the work does, unless you save the collection in the meantime.

## The same from the API

`GET /api/works` returns up to 24 cards in `items`, and a `nextCursor` that is null on the last page. Send it back unchanged as
`cursor` with the same filters. A new filter starts a new query.

| Parameter | What it does |
| --- | --- |
| `kind` | One kind: `game`, `story`, `poem`, `image` (graphics) or `track` (music) |
| `q` | Words in the title, description, author, maker or tags |
| `language` | A language tag, such as `en` |
| `label` | With `kind`: its [labels](labels.md#filter-by-labels) |
| `maker` | The works of one [profile](contracts.md#people), by its `id`. A card's `maker` is who published it |
| `following` | `true` for the people and teams that the signed-in person follows |
| `sort` | `new` (the default), `undiscovered`, `popular`, or `surprise`: a shuffled selection without a cursor |

Works published after the first page was read wait for the next query. Withdrawals and changes of access apply at once and can
make a page shorter. Deduplicate by ID.

`popular` and `undiscovered` count the past week's likes, signed-in players, plays by guests up to a cap, and the public
collections that a work is in, each curator once. Collections count while they are among the 100 changed last. The service ranks
in windows of 4,096 titles of each kind, the newest first.

**Bookmarks** are `GET /api/bookmarks`, `PUT /api/bookmarks/{id}` and `DELETE /api/bookmarks/{id}`. To check up to 100 references
that you keep elsewhere, post a JSON array of their UUIDs to `/api/works/resolve`.

**Collections** are `GET /api/collections` (`maker` with a profile's `id` keeps one's) and `GET`, `PUT` or `DELETE` at
`/api/collections/{uuid}`. To create one, choose a new UUID and send `revision` zero, `title`, `introduction`, `visibility`
(`private`, `unlisted` or `public`), `coverId` or null, and `items` in order, each with `id` and `note`. To change it, send the
revision that you read. Each read builds the cards from what is public then. A script can read and save your collections with an
[API key](contracts.md#api-keys) of your Personal workspace.

| HTTP code | Problem | Meaning |
| --- | --- | --- |
| 403 | `insufficient-scope` | The API key is of a Team's workspace, or lacks a permission: Write to save, and Publish as well when others can see the collection |
| 404 | `not-found` | The work or collection doesn't exist, or the caller may not see it |
| 409 | `collection-conflict` | The collection changed since the revision that was sent. Reload it before you try again |
| 409 | `collection-limit` | The person has 50 collections |
| 409 | `work-unavailable` | The collection names a work that is no longer public |
| 409 | `bookmark-limit` | The person has 500 bookmarks |
