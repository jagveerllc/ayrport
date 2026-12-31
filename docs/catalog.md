---
title: Discover, save and collect
description: "Find games, stories, poems, graphics and music, save what you like, and make collections to share."
---

- [Discover work](#discover-work)
- [Explore collections](#explore-collections)
- [Save for later](#save-for-later)
- [Curate a collection](#curate-a-collection)
- [The same from the API](#the-same-from-the-api)

Do you run an Ayrport? [Make an Ayrport your own](customize.md) explains branding and menus.

## Discover work

Go to `/artifacts` for **Discover**. Search by title or creator and use the category
buttons to narrow the results. One title can appear under multiple categories.
Open **Filters** for sorting and [labels](labels.md). The full listing shows the
work's main action. Its permission and price are checked again at launch.

Open [Explore](playing.md#explore) to see only approved free previews, one at a time.

## Explore collections

**Collections** shows what people put together, each with its cover, its color and a few of the works inside.

- Search for a name, who made it or a title that is inside.
- Choose a color.
- **Shuffle** deals them in another order each time.
- **Following** has those of people you follow, and **Yours** your own, once you sign in.

Open one to see everything in it, with its maker's notes. **Surprise me** opens any of its works.

## Save for later

Select the save button on the cover or the page of a work or a collection. You find both on the page **Saved**, which is in your menu,
or behind the bookmark at the top before you sign in.

What you [bought](creator-marketplace.md) is there too, under **Purchased**, without saving it. When you save it as well, it also appears
under **Saved titles**. A refund takes it off **Purchased**. For receipts and refunds, follow the link beside it.

Without an account, up to 100 works and 100 collections stay in your browser. After you sign in, choose **Import saves from this
browser** on the same page to copy them into your account, which holds up to 500 works and 100 collections. If that fails, they stay
in the browser. Nobody else sees what you saved.

## Curate a collection

A collection is a list of works in your order, with a title, an introduction, a cover, a color and your notes.

1. Save the works you want in it.
2. Open **Collections** and choose **New collection**. Or choose **Add to collection** on a work's page.
3. Add your saved works, put them in order and write notes. The card beside the form shows what others will see.
4. Choose a cover: a picture of your own, or that of a work inside. A picture of your own is a PNG, JPEG or WebP of up to 16 MiB and at
   least 320 × 180 pixels. Wide ones fit best. It is checked first, so it shows a moment after you save.
5. Choose a color. Ayrport suggests some from the cover. The name stands on it, in black or white, whichever is easier to read.
6. Choose who can see it:
   - **Only me**.
   - **Anyone with the link**. Search engines don't find it.
   - **Everyone**. It is listed on the Collections page and on your profile, and search engines can find it.

You can make 50 collections of up to 100 works each. When you share a link to one, the post shows its title, introduction and
cover. Change it back to **Only me**, and the link stops working.

A collection that others can see shows who made it, so you need a [handle](workspaces.md#handles-and-profiles) to share one.

Only public works can be in a collection. When one goes offline or becomes private, it disappears from the collection for
everyone, with your note on it. It comes back to its place when the work does, also if you change the collection in the meantime.
A public collection with nothing left to open isn't listed until then, but its link still works.

## The same from the API

`GET /api/games` returns a page of visible titles. Use `category` for a single release
category and `label` for an [operator-defined label](labels.md#filter-by-labels). A title
may appear in more than one category. Deduplicate by ID. Send `nextCursor` back unchanged
as `cursor` with the same filters. A changed category or ordering starts a new request.

Link to `/artifacts/{id}` and let the app recheck current access when opened.
Discoverability, listing artwork and permission to run the full site are separate checks.

**Bookmarks** are `GET /api/bookmarks`, `PUT /api/bookmarks/{id}` and `DELETE /api/bookmarks/{id}`, and for collections the same
under `/api/bookmarks/collections`. To check up to 100 references that you keep elsewhere, post a JSON array of their UUIDs to
`/api/works/resolve` or `/api/collections/resolve`. What the caller can't open is left out. A bookmark can also be an unlisted work or one
with mature themes, which has only its title and its notes in the list. The public lists leave out both.

**Purchases** are `GET /api/purchases`: the works that the signed-in person bought and can open now, the latest purchase first. While Accounts
can't say what they bought, the answer is `503` `accounts-unavailable`.

`GET /api/collections` returns up to 24 public collections in `items`, with a `nextCursor` as above. `total` counts what matches on
all pages, and `colors` names the families of colors that would find something. Visitors without an account share the first
page for 30 seconds, also one of a kind, a color or an order. A collection or work that was withdrawn can still be listed that long, but it
opens for nobody.

| Parameter | What it does |
| --- | --- |
| `q` | Words in the title, the introduction, its maker or the titles inside |
| `color` | `red`, `orange`, `yellow`, `green`, `teal`, `blue`, `purple`, `pink` or `gray` |
| `maker` | The collections of one [profile](contracts.md#people), by its `id` |
| `following` | `true` for the people that the signed-in person follows |
| `mine` | `true` for the signed-in person's own ones, also those that others can't see |
| `sort` | `new` (the default), or `shuffle`: another order each time, which its cursor continues |

A card has the collection's `cover`, `color`, `maker`, the number of `works` that the caller can open, their `kinds`, and up to three
of them with a picture in `peek`.

**One collection** is `GET`, `PUT` or `DELETE` at `/api/collections/{uuid}`. To create one, choose a new UUID and send `revision`
zero, `title`, `introduction`, `visibility` (`private`, `unlisted` or `public`), `color` (`#rrggbb` or null), `coverId` (the work whose
picture is the cover, or null) and `items` in order, each with `id` and `note`. To change it, send the revision that you read. Each read
builds the cards from what is public then.

**A cover of your own** is `PUT /api/collections/{uuid}/cover` with `multipart/form-data`: `file`, and `altText` for people who can't
see it. It answers 202, and `GET /api/collections/{uuid}` has it in `upload` for its owner until it is the cover, or with the reason why
it can't be ([problems](media.md#problems)). `DELETE` at the same address goes back to the picture of a work.

A script can read and save your collections and their covers with an [API key](contracts.md#api-keys) of your Personal workspace.

| HTTP code | Problem | Meaning |
| --- | --- | --- |
| 403 | `insufficient-scope` | The API key is of a Team's workspace, or lacks a permission: Write to save a collection or its cover, and Publish as well when others can see it |
| 404 | `not-found` | The work or collection doesn't exist, or the caller may not see it |
| 409 | `collection-conflict` | The collection changed since the revision that was sent. Reload it before you try again |
| 409 | `collection-limit` | The person has 50 collections |
| 409 | `work-unavailable` | The collection names a work that is no longer public |
| 409 | `bookmark-limit` | The person saved 500 works, or 100 collections |
