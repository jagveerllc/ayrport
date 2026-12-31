---
title: Workspaces, publishing and access
description: "Workspaces and roles, publishing rights, who can play what, what Ayrport asks Accounts, moderation and every problem code."
---

Ayrport separates **publishing** from **playing**. Every game belongs to one
workspace, and only that workspace's editors can publish it, and only while the
workspace may publish. Players need nothing but access to the game: anyone may
play a public game, and signed-in people may play the games shared with them.

People, workspaces, members and plans live in **Accounts**, a separate service
that every Ayrport installation connects to. Ayrport keeps the games and asks
Accounts for the rest. This page describes the rules, that connection, the
limits, and the errors clients see.

- [Terms](#terms)
- [Handles and profiles](#handles-and-profiles)
- [Roles](#roles)
- [Who can play a game](#who-can-play-a-game)
- [Publishing rights](#publishing-rights)
- [Workspaces and members](#workspaces-and-members)
- [Sharing with people](#sharing-with-people)
- [Accounts](#accounts)
- [Limits](#limits)
- [Moderation](#moderation)
- [Problems](#problems)
- [API](#api)

## Terms

| Term | Meaning |
|---|---|
| Accounts | The service that knows people, workspaces, members, plans and limits, and runs the default report queue |
| Workspace | Owns games. **Personal** (one person) or **Team** (members with roles) |
| Publishing right | Whether a workspace may publish now, until when, and within which limits. Its plan at Accounts decides |
| Editor | A member who may change and publish the workspace's games: Owner, Admin or Member |
| Moderator | A person who decides on reports in the configured queue. `Operator:Subjects` lets them open and play hidden titles here |
| [Operator](#operators) | A person named in `Operator:Subjects`, who looks after this Ayrport |
| Release | One validated upload of a game, immutable and identified by its SHA-256 |

## Handles and profiles

Everyone has one handle and one profile for every app that uses the same Accounts, and so has a Team. The handle is the
`@name` next to what they make and the address of their page, `/u/name`, and a Team's is its address in Accounts. It has 3 to 40
lowercase letters, digits or hyphens. After a change the old one leads to the new one, and nobody else can ever take it.
Accounts asks for a handle when somebody signs up, and a person edits their name, picture and links there.

Without a handle a person can play, save, and share titles with named people and their team. Publishing for everyone, writing a
comment, sharing a collection and being [named on scoreboards](contracts.md#player-names) need one: until then they answer 409
`handle-needed`, and the app links to where to choose it.

A profile has a page here once it has something public here: a public title, a comment on one, a public collection, or a score on one
under its name. Until then the page is the same 404 as a handle that nobody has, so nobody finds out here who uses which app. An
unlisted title says who made it, and doesn't make a page.

A follow and a block count in every app. Between two people who blocked each other, or a person and a Team, neither sees the
other's public titles, comments, collections or scores. A title that they were invited to, or that is their team's, stays. Who
edits a title still sees every comment on it, to moderate them.

## Roles

| Role | In the studio | Plays the workspace's games |
|---|---|---|
| Owner | Edits, uploads, publishes; deletes games | yes |
| Admin | Edits, uploads, publishes; deletes games | yes |
| Member | Edits, uploads, publishes | yes |
| Viewer | Nothing | yes (team audience) |

A **Personal** workspace has exactly one member, its Owner. Who else may do
what in a workspace (inviting, changing roles, renaming, deleting a team) is up
to Accounts.

The stored workspace of a game is its only owner. A route's workspace id is
checked for consistency, never used to decide entitlement.

## Who can play a game

A game has one **audience**:

| Audience | Who can play it |
|---|---|
| Private | The workspace's editors, in preview |
| People | Workspace editors and [invited players](#sharing-with-people) with a current grant tied to their account |
| Team | The owning workspace's members, Viewers included. They find it above the catalog when the Team is chosen at the top of the studio |
| Unlisted | Anyone with the link once the editor publishes the game, including signed-out players |
| Public | As Unlisted, and the game is in the catalog, Explore, link cards and search engines |

Player launches also need a validated active release, a workspace with publishing rights
and no moderator hiding it. An editor can publish directly. Changing the audience
of a live game applies at once and keeps it live. Private takes it offline, and
selecting a playable audience again does not republish it. The Team audience requires a Team workspace (400 `team-required`).
[Listing changes](contracts.md#live-details) apply at once. Uploading a new build
doesn't switch out an existing active release. Requests for inaccessible games
return 404.

Cloud saves belong to the player, not to the publisher. Players can list,
export and delete their own saves at `/api/me/saves` even after a game is
unpublished, hidden or its workspace lost publishing; they just can't play
or write through that game any more.

## Publishing rights

An editor can create, upload and publish only while the workspace's publishing
right is active: granted, not suspended, and with a paid-through time in the
future. Paid-through is **exclusive**: at exactly that instant the right has
ended.

When the right ends, every launch, file, catalog and save request for the
workspace's games is refused from the next request on; nothing is cached as a
lasting grant (an open game-services socket is rechecked within 5 seconds). A
browser that already downloaded a game keeps those bytes, but it can't launch,
fetch or save again. The games also go offline through the
[serving-loss feed](#accounts), so restoring the right never brings them back by
itself. Studio then lists the titles that went offline with the plan, and an
editor puts them back in one step, as far as the plan's limit on published games
allows (`POST /api/workspaces/{id}/works/return`).

### Deleting a game

An Owner or Admin deletes a game from the studio (`POST
/api/workspaces/{id}/works/{workId}/delete` with the game's slug as `confirm`;
anything else is 400 `confirmation-mismatch`). It needs no publishing right, so
a workspace whose plan ended can still take its games down, but a title that a
moderator has hidden stays until they show it again (409 `title-hidden`). Members get 403 `role-not-allowed`; Viewers and anyone else,
404. Deletion is at once and for good. The game goes offline, uploads in flight fail
with `work-retired`, and its shares, invitations, comments, launches and rooms end.
What its publisher wrote and its statistics are deleted with it. The cleanup workers
remove its release and listing files, which frees the retained
bytes. Players keep their saves, preferences, scores, achievements and likes, and the game's
title stays beside the saves. A deleted game no longer counts against `games` and
answers 404 everywhere, the studio included. Once a game was published, its slug
stays taken, so an old link never leads to another game.

### Release versions and notes

Editors can activate an earlier validated release to roll back. Players starting the
published game get that release on their next launch. The listing stays current.

A release can carry a version label (one line, at most 40 characters) and
notes (plain text, at most 2000 characters, line breaks kept). The label can
come with the upload (`POST .../uploads?version=1.2.0`); either can be set
later by an editor who may publish (`PATCH
/api/workspaces/{id}/works/{workId}/releases/{releaseId}` with `version`
and `notes`; a field left out or null stays as it is, an empty one is
removed). Edits to the active release's version or notes are visible to players
immediately. Reload the game before retrying a conflicting edit (409 `work-conflict`).
A hidden title's releases don't change (409 `title-hidden`).

## Workspaces and members

People create teams, invite members and change roles in the account center, and the
app links there. A workspace's `id` in Ayrport is its id in Accounts.

**Changes take effect at once.** Ayrport keeps no copy of a membership: every
request asks again, so a removed member loses the team's games from their next
request. Launches already open stop serving files, saves through those games
and game services are refused, and an open live connection ends at its first
message once its last check is 5 seconds old (each check is a call to
Accounts, so a socket isn't rechecked more often). Their own saves stay
listable, exportable and deletable at `/api/me/saves`. A member made a Viewer
keeps playing Team games but can no longer edit or publish. An API key
checks its maker's membership on every use too.

### A deleted workspace

When someone deletes a Team, or their account and with it their Personal
workspace, its games go offline at once. Within minutes they are erased as if the
publisher had [deleted each one](#deleting-a-game), and the workspace's API keys and
delivery meter go with them. Every 5 minutes Ayrport asks Accounts about the
workspaces it keeps something about, and it erases only those that Accounts knows and
says are deleted. A suspension, a lapsed plan, an outage or a workspace that Accounts
doesn't know erases nothing. The log then says `Accounts doesn't know …`: check
`Accounts:ApiUrl`. There is no way back but a database backup.

### The studio's workspace

`/studio` remembers the last workspace selected by this account in this browser.
If it is no longer available, the studio tries the personal workspace and then
the first available team. A new account may briefly have an empty workspace
list. The studio checks every three seconds for up to 18 seconds, then offers a
retry and the account link. An error loading memberships never grants access.

## Settings

**Settings** in the account menu has everything about you and, below it, about the open workspace. What you change there is
saved at once. Without an account, the browser keeps it.

| Page | What it has |
|---|---|
| **General** | The theme, the language and shortcuts of a single key. The same in every app |
| **Notifications** | What you hear about, and on which device |
| **Feed and playback** | [How Explore picks titles and what it shows](playing.md#choose-what-explore-shows), and its sound |
| **My saves** | Your [cloud saves](playing.md#keep-your-progress): download or delete them |
| **Your data** | [Taking your name back](playing.md#play-games) from every game, and deleting your player data |
| **API keys**, **Connect an assistant** | [How other programs get in](agents.md) |
| **Account**, **Email** | Your name, sign-in and what you get by email, in Accounts |

Visitors have **General** and **Feed and playback**. Below the workspace's name:

| Page | What it has |
|---|---|
| **General** | Its name, address and your role. Owners and Admins change it in Accounts |
| **Publishing** | Whether the workspace [may publish](#publishing-rights), and until when |

## Report a bug

Choose **Report a bug** in the account menu and say what went wrong. Leave out passwords and private data. A picture of
the page and the browser's logs go along where the dialog shows them, and you can leave either out. Games and stories stay
blank in the picture because the app cannot read them. The dialog also
says where the answer comes: to your email address, or in [Support](self-hosting.md#reports).
If the menu has no reporting option, use the installation's support contact.

## Sharing with people

A game with the People audience is played by the people its editors (Owners,
Admins and Members) share it with. Each share binds a person's stable subject
and may end at a chosen time.

- An editor invites an email address
  (`POST …/people/invitations {email, expiresAt?}`). Accounts emails it the link,
  `<App:PublicUrl>/shares/<id>#token=<token>`, which is single use and valid for
  seven days. The editor sees the link once too. `emailed` is false when no email
  went out, for example because the address wants none or the editor has sent too
  many: then the editor passes the link on.
- The token is 256 random bits, and only its SHA-256 is stored, so neither the
  database nor its backups can give a link away. It is in the URL fragment,
  which browsers never send to a server, so it stays out of access logs; the
  app moves it out of the address bar before anything else.
- Nothing looks the address up, neither Ayrport's database nor Accounts, so
  the answer is the same whether or not someone with that address has an
  account: an editor can't use sharing to find out who has one.
- Whoever signs in with that **verified** address (the token's `email` and
  `email_verified` claims) and opens the link accepts it
  (`POST /api/share-invitations/{id}/accept {token}`) and can play from then on,
  with the expiry the editor chose. The checks run in this order: an unknown
  invitation, a wrong token or someone else's without the token is `404`; with
  the token, someone else gets `403` `invitation-recipient-mismatch` (or
  `email-not-verified`), the addressee without it `403`
  `invitation-link-required`; then `409` `invitation-answered`, `410`
  `invitation-expired` or `invitation-revoked`. The addressee sees pending ones
  at `GET /api/share-invitations` and may decline without the link. An editor
  withdraws a pending one at once.
- An expired one stays on the addressee's list for 30 days, where they can ask
  for a new one (`POST /api/share-invitations/{id}/ask`, which counts once). The
  title's editors get a [notification](contracts.md#notifications) and see who
  asked. Renewing it (`POST …/people/invitations/{id}/renew`) makes the link that
  was sent work for seven more days, and needs what a new invitation needs.
- Accepted titles stay on the person's **Shared with you** page
  (`GET /api/me/shares`), with the name of whoever invited them and when their
  access ends. A title that is offline is left out until it is back.
- Ayrport deletes an invitation, with its email address, 30 days after it was
  declined, withdrawn or expired, or after its addressee last asked for a new
  one. An accepted one stays as long as the share it gave, for the name on that
  page. A share that reached its end is deleted 30 days later.
- Shares are listed (`GET …/people`) and revoked (`DELETE …/people/{id}`) by an
  opaque id. A share shows its address and never the person's subject.
- A game has at most 100 people at once, pending invitations included
  (`409` `share-limit-reached`). Inviting needs the workspace's publishing
  right; withdrawing and revoking never do.
- Revoking a share ends access from the next request, an open game session
  included. Deleting a team ends its games' shares and withdraws the pending
  invitations to them.

## Accounts

Ayrport asks Accounts on every check and never keeps an answer as a lasting
grant. Its address, the sign-in service and the client's secret are the
[`Accounts:*` settings](shared-settings.md#accounts). Ayrport signs in there as
`<instance>-service` and calls, under `Accounts:ApiUrl` (`product` is this
installation's `Instance:Id`):

| Call | Body | Answer | Used for |
|---|---|---|---|
| `POST v1/entitlements/workspaces` | `{product, accountSub}` | `[{workspaceId, slug, name, kind, role, canPublish, paidThrough}]` | the signed-in person's workspaces (`GET /api/workspaces`) |
| `POST v1/entitlements/availability` | `{product, workspaceIds}` (at most 100) | `[{workspaceId, workspaceState, canServe, paidThrough, validUntil, permanent, endedAt, limits}]` | whether each workspace may publish and serve now, and its limits |
| `POST v1/workspaces/state` | `{product, workspaceIds}` (at most 100) | `{workspaces: [{workspaceId, deleted, …}], missing: [workspaceId]}` | which workspaces were [deleted](#a-deleted-workspace) |
| `POST v1/entitlements/resolve` | `{product, workspaceId, accountSub, capability: "publish_games"}` | `{workspaceId, role}`, or 404 when not a member | a person's role in a workspace |
| `GET v1/entitlements/events?after=<cursor>&limit=100` | | `{events: [{id, workspaceId, product, kind, effectiveAt}], nextCursor}` | the serving-loss feed |
| `GET v1/account-deletions?after=<cursor>&limit=100` | | `{events: [{id, sub, kind, deletedAt}], nextCursor}` | the account-deletion feed |
| `GET v1/accounts/{sub}/workspaces?product=<product>` | | the person's workspaces with the features and limits of their plans | whether the plan has [AI](#ai-usage), on every request to the model |
| `POST v1/usage/reservations`, `.../{id}/commit`, `.../{id}/release` | `{workspaceId, product, accountSub, meter, quantity, idempotencyKey}`, then `{quantity}` | what is held, then what was charged | [AI usage](#ai-usage) |
| `POST v1/commerce/access` | `{product, accountSub, resource}` | `{granted: boolean}` | the buyer check for [paid titles](#paid-titles) only |
| `POST v1/commerce/purchases` | `{product, accountSub}` | `{resources: [resource]}`, the latest purchase first, or 404 without a marketplace | the list of what the signed-in person bought (`GET /api/purchases`). It opens nothing: each title is checked again |
| `GET v1/commerce/offers?product=<product>` | | `{offers: [{resource, label, kind, amount, currency}]}` | the prices of [paid titles](#paid-titles): what people can buy now |
| `POST v1/oauth/introspect` | `{product, resource, token}` | active grant, scopes, subject, expiry and selected workspace | [assistant connections](agents.md) only, on every delegated request |
| `POST v1/profiles` | `{ids}` | how these people and Teams are now | a copy of [their profiles](#handles-and-profiles) |
| `GET v1/profile-changes?after=<cursor>&limit=100` | | what changed about them, and their follows and blocks | keeping the copy current |
| `PUT\|DELETE v1/profiles/{id}/follows/{target}`, `.../blocks/{target}` | | 204 | follow and block |
| `GET v1/pictures/{picture}` | | a JPEG | their pictures |
| `POST v1/reports` | the person, the category, their reason and a copy of what they see | the report's ID | [reports](#moderation) |
| `GET v1/report-decisions?after=<cursor>&limit=100` | | `{events: [{id, kind, itemId, sub, hidden, decidedAt}], nextCursor}` | [what moderators hid or showed again](#moderation) |

- **Every failure fails closed.** A timeout, a refused token, a non-success answer or a malformed one is "unknown": no publishing,
  no serving of a game whose right can't be confirmed, and no membership is
  assumed. The API answers `503` `accounts-unavailable`.
- **Availability.** `workspaceState` is `active`, `suspended`, `unknown` or
  `deleted`. A workspace that can serve does so `permanent`ly or until
  `validUntil`, exclusive; `paidThrough` only describes what is paid. Its
  `limits` carry every key under [Limits](#limits), with null for unlimited. An
  answer that leaves one out is malformed.
- **Losing the right.** Every 10 seconds Ayrport applies each `serving_lost`
  event to games last published at or before the loss. A later explicit
  publication survives delayed delivery; ordinary edits do not count.
  Publication updates and the feed cursor commit together.
- **Deleted workspaces** send the same `serving_lost` event, so their games go
  offline at once. `POST v1/workspaces/state` then confirms the deletion before
  anything is [erased](#a-deleted-workspace).
- **Deleted accounts.** Every 30 seconds Ayrport reads who deleted their
  account, and refuses their signed-in requests with `403` `account-deleted`
  from then on, so an older token can't start them afresh. A minute later it
  erases the same as `POST /api/me/data/delete` does
  ([player data](contracts.md#player-data)). An erasure that fails is repeated,
  without holding up other people.

### Paid titles

Where it is turned on, owners can [sell a title or take tips](creator-marketplace.md) in Studio.
The person who runs an Ayrport can also put an eligible title up for sale. [Paid titles and
passes](customize.md#paid-titles-and-passes) has the steps, passes for several titles, and what people see before they buy. This
section has how it is checked.

`Commerce:Resources` maps the ID of a title, which all its releases share, to a resource in Accounts. Several titles can share a
resource. Give Accounts the [delivery check](paid-artifacts.md#configuration-and-activation) endpoint and matching
`Commerce:DeliveryCheckKey` even with creator sales off. Every title in a pass must be available for sale at checkout.

```yaml
config:
  commerce:
    resources:
      22222222-2222-2222-2222-222222222222: winter-pass
```

- The purchase comes on top of the title's audience, moderation, the workspace's publishing right and the notice about mature
  themes. It replaces none of them.
- Full launches and protected file requests require current access. Every approved public
  preview uses its own isolated session. Previously downloaded bytes cannot be recalled.
- Without the purchase, starting the title answers `402` `purchase-required`, with the offer's page in Accounts as `links.upgrade`.
  Its files, scores, comments and the rest that comes with it answer `404`.
- Its details and its place in the lists are there for everyone in its audience, and for someone who hasn't bought it they have
  `purchase`: `url`, the page in Accounts, and `offers`, each with a `label`, a `kind` (`sale`, `monthly` or `yearly`), an `amount`
  in the currency's smallest unit, before tax, and a `currency`. `purchase` is null for a buyer and for a free title.
  In a list, a title that its creator sells in [Studio](creator-marketplace.md) has its price and an empty `url`: the link is on its page.
- A listing may show public artwork and [free previews](paid-artifacts.md) before a purchase.
  No full package or protected asset should be included in a preview.
- For operator mappings, Ayrport asks for the prices at most once a minute, and only when it shows a paid title. When only that call
  fails, pages keep the last prices. A price never lets anyone in.
- While the workspace has no downloads left this month, the page says when the title opens again and doesn't offer it for sale.
- Editors of the title can always preview it. Buying a title gives no right to edit it.
- Set the mapping before you publish. Without it or a Studio sale binding, a title is free for everyone who can open it. The chart gives it to the API and
  to the processing worker.

## Limits

Limits come with a workspace's publishing right, in
`v1/entitlements/availability`. Usage is counted in Ayrport's database against
these keys. A null limit is unlimited, except `upload_bytes_mb`.

| Key | Limits |
|---|---|
| `games` | games in the workspace, drafts included; deleted games don't count |
| `published_games` | games published at once |
| `upload_bytes_mb` | one uploaded ZIP, in MiB (default and maximum 256). Includes gamelet declarations in the manifest |
| `retained_bytes_mb` | validated release files and WebP image renditions in MiB. Gamelets are part of the release's files. Commits share a workspace lock. Requests that exceed the limit fail with `retained-quota-exceeded`. Removing a release or image frees its bytes once cleanup workers delete its files (within a minute or two) |
| `monthly_delivery_mb` | what is downloaded of the workspace's titles per UTC calendar month, in MiB: the files of games, stories and gamelets, poems, pictures and recordings. Editor previews count. At the limit play pauses until the 1st of the next month (UTC): titles leave the catalog, and new launches and further files get `429` `download-limit`. The workspace's own members go on to twice the limit. The titles' pages stay up and say when play returns. No one visitor can use the month up: [each has a share](#one-visitors-share). Comments, likes, saves, game services, scores, achievements and reports keep working |

HEAD requests, redirects to [shared libraries](configuration.md#shared-libraries) and
downloads from the shared host don't count as downloads of the workspace. An existing authorized
session can still receive a redirect at the limit. A library bundled in a release counts toward
its upload and retained storage limits as usual.

Creating games and publishing are checked under a PostgreSQL lock, so
concurrent requests can't exceed `games` or `published_games`. Editors see the
counts and limits at `GET /api/workspaces/{id}/usage`. All members see storage and downloads under **Settings → Files**
(`GET /api/workspaces/{slug}/files/usage`). Independently of any
limit, a package is at most 256 MiB zipped, 512 MiB unpacked and 2,000 files,
and each player has at most 10 save slots of 1 MiB per game, and 100 MiB in all titles together.

### AI usage

The [assistant in Studio](native-studio.md#ask-the-assistant) needs the feature `ai` on the workspace's plan, and pays with its usage:
what the plan includes and what was bought in addition, shared by all apps. The meter is `ayrport.ai_tokens`. Before the model is
asked, Ayrport holds the most that the answer can take. Then it charges what the model reports, never more than it held. An answer
that fails or can't be used is free. When Accounts can't be reached after an answer, the charge is stored and sent again until it arrives.
A workspace also has [a limit for the day](configuration.md#the-assistant-in-studio). Accounts shows what was used, on its Usage page.

In a Team without a paid plan, the team's credit pays first, and then the included usage of the person who asks. It is on the Usage page
of their Personal workspace. A Team with a paid plan always pays itself, also when that plan includes no usage. It then needs credit or
on-demand usage.

### One visitor's share

One visitor can't use up what a workspace's titles may be downloaded in a month. Each has a share of it: a twentieth of
`monthly_delivery_mb`, or 512 MiB (the largest package unpacked) where that is more, but never more than a quarter. It can go at
once. Then a twentieth of the month comes back over 15 days, so one visitor gets about three twentieths of a month.
Then launches and further files of that workspace get `429` `visitor-download-limit`, for this visitor only. Someone signed in has a
share of their own. Everybody signed out behind one address has one together, so a class behind one school's address may
have to sign in. The workspace's own members have no share. Without a `monthly_delivery_mb` there is one only when the installation sets it
(`RateLimits:VisitorDownloadsMb`, [shared settings](shared-settings.md#server)): that much at once, and as much again over 15 days. Each API replica
counts on its own and starts again when it restarts: with two of them, a visitor can get twice as much. Four that keep running leave
something for everybody else under a limit of 5 GB or more. An autoscaler's new replica starts with a new share.

## Moderation

People report titles, comments and collections with **Report** beside each one, signed in. Someone without an account can
send a copyright notice from there by email, to the address in the `support` link (`mailto:`). The operator can route individual report kinds to Administration. Accounts handles the remaining kinds by default.

On an installation that uses [Support](self-hosting.md#reports) instead, its reviewers get your category and reason, the
title and, where the installation turned that on, a copy of what you saw. Ayrport checks for decisions every five
seconds. Three separate ordinary reports can temporarily hide an item until review. A separate restriction can keep it
hidden after an appeal.

- **A hidden title** is gone from every page, list, search and Explore, with its gamelets and excerpts. New launches,
  ticket redemptions and further file requests of open sessions are refused. Its workspace can't change its details,
  audience, builds, images, boards or achievements, publish it or delete it (409 `title-hidden`). A package that is already processing
  becomes an inactive release.
- **A hidden comment or collection** is gone for everyone but its author.
- **A hidden person or Team** has nothing public here: titles for everyone leave the catalog, and nothing new can go
  public (403 `profile-hidden`). A person's comments, collections and board entries go too. Titles shared with named
  people or a team stay playable for them.

The author can check the decision and appeal in the account center or the configured Support portal.
When all restrictions are cleared, work that is still published and eligible can appear again.

To hide a title that nobody has reported, a moderator presses **Report** on its page. That opens its case, where they decide.
Nobody can report their own work (400 `own-content`). The ordinary report limit is 20 per day.
On the Support route separate copyright submissions are exempt.

Report an excerpt or a gamelet as its title, and name the part in the reason. A title whose content label or notes are
wrong is reported the same way. Mature content stays out of public samples, and material that needs a verified age stays
offline.

## Operators

`Operator:Subjects` names the people who look after this Ayrport, by their `sub` in Accounts. It lets them do four things:

- **Open and play hidden titles**, to look at a report or an appeal.
- **Open published titles that are for sale without buying them**, to review a creator's offer. To try a purchase, use an account
  that isn't an operator.
- **Feature an eligible title** when selection is local. It must be public, visible, suitable
  for a general audience and have a picture. Hidden or restricted titles drop out.
- **Run game jams**: **New game jam** on the page `/jams` takes a title, a theme and three dates. The theme shows when the jam
  starts. The dates can move later, and an entry that doesn't belong there can be taken out.

It gives them nothing else: no private titles, and nobody's studio.

An installation can [delegate the first page and jam management](configuration.md#delegating-featured-titles)
to Administration. Then operators no longer do that here, but they still open hidden titles and those for sale. People named in
`Administration:Subjects` also need explicit grants in Administration. They provide a reason for each change.
Ordinary creator rights still depend on workspace membership. Delegation grants no access to private studios.

## Problems

Errors are RFC 9457 problems (`application/problem+json`) whose stable code is both
their `type` (as in the sibling products) and their `code`; clients branch on it. Their `detail` is a
sentence for the person, which the app shows as it is.
Codes for one area are in its guide ([contracts](contracts.md), [media](media.md), [stories](story-publications.md),
[gamelets](gamelets.md)), and game services answer their own to the game ([game services](game-services.md#limits-and-errors)).
The ones about access and publishing:

| Status | `code` | When |
|---|---|---|
| 400 | `invalid-request` | A value is missing or out of bounds. `errors` has a sentence for each |
| 401 | `sign-in-required`, or none | Not signed in where it is required |
| 403 | `insufficient-scope` | An [API key](contracts.md#api-keys) or an assistant lacks the permission, or the action needs the person in the app |
| 403 | `account-deleted` | The signed-in person deleted their account |
| 409 | `title-hidden` | Changing, publishing or deleting a title that a [moderator](#moderation) has hidden |
| 409 | `audience-unknown` | Opening a title to everyone, or activating a version of an open one, when the version's file doesn't say whether it is for everyone or for adults |
| 409 | `handle-needed` | Publishing for everyone, commenting, sharing a collection or being named on scoreboards without a [handle](#handles-and-profiles). `links.welcome` is where to choose one |
| 403 | `profile-hidden` | The same while a moderator hides the person or Team |
| 429 | `rate-limited` | Too many requests of one kind. Try again after `Retry-After` seconds |
| 503 | `accounts-unavailable` | Accounts couldn't answer, so nothing is granted |
| 409 | `board-limit` | A 33rd board, made in the studio or by the first score on it in a preview |
| 402 | `publishing-plan-required` | The workspace may not publish now |
| 402 | `purchase-required` | The title needs a [purchase](#paid-titles) before it starts. Sign in, or follow `links.upgrade` when it is there, and try again after the purchase |
| 402 | `quota-exceeded`, `published-work-limit` | A limit is reached |
| 402 | `feature-not-included` | The workspace's plan has no [AI](#ai-usage). `links.upgrade` leads to the plans |
| 402 | `usage-limit` | The workspace has no usage left for [AI](#ai-usage). `links.upgrade` leads to where it gets more |
| 403 | `publisher-role-required` | A Viewer tried to edit or publish |
| 403 | `role-not-allowed` | A Member tried to delete a game |
| 400 | `confirmation-mismatch` | Deleting a game without its slug as `confirm` |
| 403 | `cross-site-request` | A browser sent a change (any method but GET and HEAD) from another site, or from an origin on this site other than the app's, such as a game's |
| 404 | `not-found` | Missing, or not visible to the caller |
| 503 | `package-unavailable` | A release's package download when storage can't be read |
| 413 | `upload-too-large` | Over `upload_bytes_mb`, 256 MiB per `.ayr` file or 8 MiB per part |
| 415 | `part-type-required` | A [part of a file](publishing.md#upload-a-file-in-parts) requires `Content-Type: application/octet-stream` |
| 409 | `upload-in-progress` | Another request is assembling the same file. Retry the identical completion request after a short delay |
| 415 | `file-type-required` | An upload whose `Content-Type` isn't `application/vnd.ayrport.ayr+zip` |
| 400 | `empty-upload` | An upload with no bytes |
| 404 | `title-offline` | everyone could open this title once; its publisher took it offline or may no longer publish |
| 429 | `download-limit` | `monthly_delivery_mb` used up; play returns on the 1st |
| 429 | `visitor-download-limit` | This visitor's share of `monthly_delivery_mb` is used up; it refills over about 15 days |
| 503 | `uploads-busy` | Too many ZIPs are being joined from parts at once. Repeat the identical completion request after `Retry-After` seconds |
| 503 | `uploads-unavailable`, `delivery-unavailable` | Storage, processing or game delivery is off |
| 503 | `catalog-unavailable` | The catalog, search or similar games didn't answer within their time budget |
| 409 | `work-slug-conflict` | Creating a game with a slug the workspace already uses |
| 409 | `work-create-conflict` | Another game was created at the same time; retry |
| 404 | `release-not-found` | A release that isn't the game's, or isn't validated |
| 409 | `active-release` | Deleting the game's active release |
| 409 | `draft-needs-version` | Deleting the base version referenced by the current Studio [draft](contracts.md#drafts) |
| 400 | `audience-required` | Publishing before choosing who can play |
| 409 | `release-required` | Publishing without a validated active release |
| 409 | `publication-conflict` | Another game of the workspace was published at the same time; retry |

API keys ([contracts](contracts.md#api-keys)):

| Status | `code` | When |
|---|---|---|
| 401 | none | An unknown, malformed, expired or revoked key, or one whose owner is no longer a member |
| 409 | `too-many-api-keys` | The person already has 20 active keys in this workspace |
| 422 | `scope-not-allowed` | A new key with a scope that the person can't use in this workspace now. `allowed` names the ones they can |

Sharing and your data:

| Status | `code` | When |
|---|---|---|
| 400 | `confirmation-mismatch` | Deleting your data without your email address (or subject) as `confirm` |
| 402 | `publishing-plan-required` | A new or renewed invitation while the workspace may not publish |
| 403 | `invitation-link-required` | Accepting an invitation without its link's token |
| 403 | `invitation-recipient-mismatch` | The link's invitation is for another address |
| 403 | `email-not-verified` | The caller has no verified email |
| 404 | `not-found` | An unknown invitation, a wrong token, or someone else's invitation without its token |
| 409 | `invitation-answered` | The invitation was already accepted or declined |
| 409 | `invitation-pending` | A pending invitation to that address for the game |
| 409 | `share-limit-reached` | 100 people and pending invitations for the game |
| 410 | `invitation-expired` | Past its seven days |
| 410 | `invitation-revoked` | Withdrawn, or its team was deleted |

Saves ([contracts](contracts.md#player-data)):

| Status | `code` | When |
|---|---|---|
| 413 | `save-too-large` | Save data over 1 MiB of JSON |
| 428 | `save-precondition-required` | Creating without `If-None-Match: *`, or changing or deleting without `If-Match` |
| 412 | `save-conflict` | The slot changed since the revision in `If-Match`, or exists already for `If-None-Match: *` |
| 409 | `save-limit` | An 11th slot for the game, or more than 100 MiB of saves in all titles |
| 409 | `request-key-reused` | A request key reused with different data |
| 409 | `save-write-conflict` | Another write to the slot committed first; retry the same request |
| 404 | `save-not-found` | No save in that slot |

Game delivery ([contracts](contracts.md#game-host-and-bridge)):

| Status | `code` | When |
|---|---|---|
| 404 | `launch-expired` | A used or expired launch ticket |
| 409 | `release-changed` | The active release changed between the launch and its ticket's redemption; launch again |
| 503 | `file-unavailable` | Storage couldn't read a game file |

Game media has its own codes (`image-too-large`, `unsupported-image`, `invalid-image`, `image-dimensions`,
`media-limit-reached`, `media-upload-pending`, `media-unavailable` and others), listed in
[media.md](media.md#problems).

## API

| Route | |
|---|---|
| `GET /api/workspaces` | The caller's workspaces: `id`, `slug`, `name`, `kind`, `role`, `canPublish`, `paidThrough`, and `externalId` and `entitlements` for the pages every app shares |
| `GET /api/workspaces/{id}/usage` | Counts and limits, for editors |
| `GET /api/workspaces/{id}/works/{workId}/stats` | The game's daily plays and players over the last 30 days (`?days=` 1 to 30), for editors ([contracts](contracts.md#plays)) |
| `GET /api/workspaces/{id}/works/{workId}/retention` | When the retention policy will remove the game's builds or inactive releases, for editors ([contracts](contracts.md#retention)) |
| `GET /api/workspaces/{id}/works/{workId}/releases/{releaseId}/package` | A release's files as a ZIP, for editors, with or without a publishing right |
| `PATCH /api/workspaces/{id}/works/{workId}/releases/{releaseId}` | `{version, notes}`: a release's version label and notes ([above](#release-versions-and-notes)); answers the release as the studio lists it |
| `GET /api/workspaces/{id}/works/{workId}/people`, `DELETE …/people/{shareId}` | The people the game is shared with; revoke one by id |
| `GET\|POST …/people/invitations`, `DELETE …/people/invitations/{invitationId}`, `POST …/{invitationId}/renew` | Share invitations: list the pending ones and those somebody asks to renew, create (`201` with `token` and `link`, shown once, and `emailed`), withdraw, renew |
| `GET /api/share-invitations`, `POST /api/share-invitations/{id}/accept`, `…/decline`, `…/ask` | The caller's share invitations; accept with `{token}` (answers `{workId, expiresAt}`), decline, ask for a new one |
| `GET /api/me/shares` | The titles shared with the caller that are online: `{workId, workTitle, sharedBy, expiresAt}` each |
| `GET /api/settings`, `PUT /api/settings/{key}` `{value}` | What the caller decided in their [settings](#settings), and what is the same in every app. Accounts keeps it. A `null` goes back to the default. Not for API keys |
| `POST /api/me/data/delete` | `{confirm}`: deletes the caller's Ayrport data ([contracts](contracts.md#player-data)) |
| `POST /api/reports` | `{kind, id, category, reason}`: reports a `title`, `comment` or `collection` ([moderation](#moderation)) |

The full API is in [contracts.md](contracts.md).

### Game discussion

Each public title and all its previews share one discussion and one
heart. Use the parent ID for `/api/works/{workId}/comments`, including reading and listening titles.
A reader needs access to the current publication and must have acknowledged any
required content notice. Guests can read public comments. An interactive sign-in
is required to write. Scripts, API keys and game frames cannot post on a player's behalf.
Everyone writes under their [handle](#handles-and-profiles). Publishers can hide
comments or close the discussion. Anyone signed in can [report](#moderation) a comment.
The title's Owners, Admins and Members hear of a new comment under **Notifications**, and a player of a reply to theirs.
What someone hasn't seen after ten minutes is [emailed](contracts.md#notifications).
Withdrawing text preserves replies. [Deleting your data](contracts.md#player-data) clears your comment text and likes.

Mark **Contains spoilers** on a comment or reply. Clients send `spoiler: true` in the
comment POST alongside `text`, `clientRequestId` and optional `replyToId`. Omitting
the field defaults to false. The response flag is a presentation preference. The
API returns visible text to authorized readers. Ayrport keeps marked text and
its reply mention out of the page until **Show spoiler** is selected. A reply to
a marked comment starts with the spoiler box checked. A retry must use the same
body, reply target and spoiler state for the same request ID.

| Status | Code | Action |
|---|---|---|
| 409 | `discussion-disabled` | The publisher turned off comments. |
| 409 | `comment-conflict` | Refresh before resending a duplicate comment or changing a previously submitted request. |
| 429 | `comment-limit` | Wait before posting. A player can submit five comments in a minute across games. |

## Gamelet progress

Gamelet progress belongs to the signed-in player and the full game. A win marks that challenge
complete once across revisions. Its first win may also unlock an achievement configured by
the publisher. As with score submissions, the player client reports the outcome. Preview and
guest launches never award progress. The isolated document has no access to full-game saves.

Losses stay local: the completion endpoint takes only `{"outcome":"won"}`.
