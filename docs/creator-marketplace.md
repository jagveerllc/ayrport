---
title: Sell a title or take tips
description: "Choose Free or Paid while you draft a title, name a price and publish it. What stays free, and what the review is for."
---

With the creator marketplace on, an owner of a workspace can sell a game, story, music track, graphics set or poem.
People pay once and keep it, and find it on their page [Saved](catalog.md#save-for-later). A free title can ask for a tip, which never opens anything. Accounts handles sellers' applications,
checkout, receipts and refunds, and gives Studio the currency, the allowed prices and the fee.

## Put a title on sale

1. Create a draft. Under **Details, price and audience** choose **Paid** and type the price. Studio shows what you get of each sale
   and says what is still missing: your application as a seller, or [a free part](#what-stays-free) that the title needs.
2. Choose **Publish**. It saves what you changed and puts the title's page online. Everyone can find it, and nobody can open all of it yet.
3. Wait for the review. Each title is checked once before it is sold. The sale starts by itself when it is approved, and you get an email.
   When something has to change, Studio shows what. Change it, then choose **Send it for review**.

To be paid you become a seller first, once for all your titles. Beside the price Studio lists the three steps and how far you are: **Apply as a
seller**, **Wait for the review** and **Set up your payouts**. Each opens your seller's page in Accounts, which lists the same steps. Nobody can buy
a title or leave a tip before all three are done, even an approved one.

Titles created under [community remix terms](native-studio.md#make-your-own) stay free and
cannot receive tips, seller offers or external support links. The restriction follows the
title across versions, including after the original offer is withdrawn.

For a tip, leave **Free** selected and type an amount. Tips are reviewed and start in the same way, and the title is free all the time.

A title with a price is locked from the moment you save the price, whatever happens after that. What people opened or downloaded while it
was free can't be called back.

### Change the price, stop, or make it free

| To | Do this |
| --- | --- |
| Change the price | Type the new price and save. It counts at once, without a review. |
| Stop selling | Choose **Stop selling** on the title's page in Studio. People who bought it keep it. **Put it on sale** starts again. |
| Make it free | Choose **Free** and save. Then everyone who may open the title can open all of it. |
| Rename it, or change its content rating | Save the details. The title goes back to review, and nobody can buy it until that is done. |

One owner of a workspace sells a title and gets its earnings: the one who published it with a price first. The workspace's other owners can
stop the sale, and start it again at the same price. Only the seller changes the price. An owner's assistant can name the price of a draft
that was never public. Otherwise members, API keys and assistants can edit a paid title, but not its price, and they can't publish it.

### See what it earns

The **Statistics** tab of the title shows its seller how many people bought it or left a tip, how many sales went back, and what they earned, over the
last 7 or 30 days and altogether. The link there leads to each sale and your payouts in Accounts. Neither says who bought it.

## What stays free

| Title | What visitors can open |
| --- | --- |
| Game | Any published gamelet. Each declared challenge needs its own standalone files. Games without gamelets can also be sold. |
| Story | A published standalone excerpt, which every story with a price needs. Declare at least one in the version. Publish the title, then the excerpt: that sends the story for its review. |
| Music | A separate audio clip, which every track with a price needs. Cut it from the recording in the editor. It must be shorter than the recording. The complete recording, waveform and lyrics stay behind the purchase check. |
| Graphics | The first graphic. Use at least two images and select the first as the cover. If downloads are allowed, people can also download the free cover. |
| Poem | An optional excerpt shorter than the full text. Leave it empty to keep the whole poem for buyers. |

Free previews from public titles can appear in Explore. The daily challenge can include a free gamelet from a paid
game. The same publishing rights, visibility, moderation, audience notices and delivery limits apply as on the title page.

### Make a free excerpt in the story editor

Save the title’s **Paid** setting first. In **Excerpts for Explore**, choose the first and last scenes of
each sample. Use consecutive scenes that take up to 120 whole seconds together. An excerpt can end at a
choice. Readers see the scene and stop there. Keep at least one scene outside all the excerpts.

If excerpt publishing is off, look for **Free excerpts**. You can prepare samples and save a
version. Sales review still requires a published excerpt. Ask your operator to enable excerpt
publishing before offering the story for sale.

Review the listed scenes, pictures and recordings, then choose **Approve free scenes and files**.
Each sample includes the complete files shown, including any media also used later in the story. Use
separate clips if only part of a recording should be public. Approvals last for this editing session.
Review the sample again after reopening a story, changing a selected scene or replacing one of its files,
even when the replacement has the same name.

Saving a version makes a separate reader for each excerpt. The sample includes the selected paragraphs,
captions and interactions. The full story keeps the choices, conditional passages and continuation route.
Open the private preview to check the full story. Publish the title first, then publish an excerpt from
its **Excerpts** tab to start the sales review. Saving a version alone publishes nothing.

### Package a gamelet or story excerpt

Keep the main build at the root of the ZIP. Use the usual [gamelet declaration](gamelets.md) or story declaration
in `ayrport-game.json`. Include a self-contained build for **each** declared sample, with the same slug as the declaration.
For a gamelet named `five-lights`, a ZIP might contain these files.

```text
index.html
ayrport-game.json
game.js
gamelets/five-lights/index.html
gamelets/five-lights/challenge.js
gamelets/five-lights/tiles.webp
```

A story with an excerpt named `blue-window` might use this layout.

```text
index.html
ayrport-game.json
story.json
excerpts/blue-window/index.html
excerpts/blue-window/reader.js
excerpts/blue-window/scene.json
```

The sample sees its folder as the root of its own launch origin. Include only the public scene, assets and code it needs
there. For example, the excerpt's reader can fetch `/scene.json` and use the ordinary story bridge for Continue.
A request for `/story.json` from that frame looks only in `excerpts/blue-window/`. Continuing into the full story
requires a new launch of the full title by somebody who bought it. A query parameter or fragment cannot open a parent file.
Free titles retain the ordinary shared build format. Existing operator-paid packages need standalone folders before
their samples can join Explore.

## Publish a new version of a paid title

People who bought a title get only versions that a review approved.

1. Save or upload a new version, and preview it. What is live stays live.
2. Choose **Send for review** beside it. Nobody else can buy the title during that review, and people who bought it keep the version they have.
3. Once it is approved, choose **Publish the new version**. People who bought the title get it without paying again.

A title that nobody could buy yet, because no version of it was ever approved, takes new versions like any other, and the review looks at
the newest one. For a story, publish the excerpt of the new version again.

If retention removed all versions, upload a new one and send it for review. Buyers keep their purchase all the time.

## Operator setup

Before it takes a payment, Accounts asks this server whether the title can be delivered: a `POST` to
`/api/commerce/delivery-check` with a key in the header `X-Delivery-Key`. Make a random key of its own for each
installation, for example with `openssl rand -hex 32`, and set it in both places:

| Where | Address | Key |
| --- | --- | --- |
| Ayrport | | `Commerce:DeliveryCheckKey`, or `delivery-check-key` in the chart's Secret (`secrets.deliveryCheckKey`) |
| Accounts | `Marketplace:DeliveryChecks:<product>:Url`, the full HTTPS address | `Marketplace:DeliveryChecks:<product>:Secret` |

The server doesn't start with creator sales on and no key. Keep the header out of the logs of your proxy. A route that only
Accounts can reach is best. On a public address, a request without the key gets a 404 like any address that doesn't exist.
The check looks at the requested release and at the buyer's current delivery allowance, and serves no content. If it fails,
nobody can check out.

Each API replica counts a visitor's downloads for itself. With several replicas, the check may let someone buy who has to wait
before they can open the title. For bucket storage it trusts the recorded inventory. Monitor failed reads and pause affected
sales.

Apply the `CreatorListings` database migration and deploy the matching API to every replica before enabling creator sales.
In Accounts, configure the creator marketplace for the same instance, with verified sellers, terms, approval and checkout
controls. Games and stories need game delivery enabled with a working local or bucket storage configuration.
Music and graphics need working storage. Keep the free samples available for as long as titles are sold.
Accounts knows the kinds of titles, their pages and their tax codes from `marketplace` in Ayrport's
product descriptor (`deploy/product.json`). A catalog in Accounts with descriptors of its own needs that section too.
In Ayrport set `Commerce:CreatorSales` to `true`, or use the chart setting below. The default is off.

```yaml
config:
  commerce:
    creatorSales: true
secrets:
  deliveryCheckKey: "<the same key as in Accounts>"
```

Keep [operator mappings and passes](workspaces.md#paid-titles) separate. A creator resource is `title-` followed by
the title's 32 lowercase hexadecimal UUID digits. Its permanent binding includes the instance ID. Turning off creator
sales hides prices and purchase links. A paid title stays closed to everyone who hasn't bought it. Keep Accounts connected
and retain the binding across restores or rollbacks. Never run a server version that predates these checks against
a catalog containing creator sales.

Disabling publishing, discovery or delivery closes new creator checkout links, including direct links.
Owners can still stop a sale while creator sales are configured. A paid story also needs
reading, story discovery and excerpts enabled, with a published excerpt of the active release. On startup
the withdrawal worker queues affected offers for closure in Accounts. Keep the worker and Accounts online.
After restoring the feature, check the free part and choose **Put it on sale** in Studio.

A title's own page offers it to the person who opened it. The seller sees the price that others pay and a link to the seller
settings, since nobody can buy their own title. Lists and Explore show the price without a link. It is
the same for everyone and at most a minute old. Starting a title, files, saves, scores and pictures only ask whether the
person has bought it. A free title opens without its tip when Accounts takes longer than a second to answer.

Ayrport checks the visitor’s download allowance before it shows a link to buy. It also checks the release
inventory and local game or story entry point, or the native edition and its required media. With bucket storage, the
validated inventory remains authoritative until the actual download. Keep objects available and
monitor storage errors. A missing paid file closes the purchase link while eligible free samples
remain readable. What people bought survives these checks. Delivery still uses the current limits.

### Service contract

`PUT /api/workspaces/{workspaceId}/games/{id}` takes `paid` and `price` together: whole US cents, and for a free title the tip, or 0 for none.
Only a signed-in owner of the workspace can send them. The title's answer has both, and `creatorSales`, which says whether titles can have a price here.

`GET /api/games/{id}/listing` tells an owner where the sale stands: `state` (`new`, `pending`, `active`, `paused`, `rejected` or `suspended`), the
`version` it is about, the version last `approved`, a reviewer's `reason`, `sampleIssue` (what the title still misses), `seller` (`apply`, `review`,
`attention`, `payouts` or `ready`), `shared` (another owner sells it) and the `policy` for prices.
`POST` to the same address takes `{"action":"offer"}` or `{"action":"pause"}`. `offer` can name another `release` of a paid title for its review. It
never makes that release active. Both only matter for a published title: saving, publishing and activating tell Accounts by themselves, and when
Accounts can't be reached the title stays closed and off sale until the owner chooses **Put it on sale**.

`GET /api/games/{id}/listing/sales[?days=30]` answers `{sales: [{kind, currency, period, allTime}]}` to the owner who sells the title: for its
sales and its tips, over the last 1 to 30 UTC days and altogether, the `count`, how many were `returned`, `net` (cents before tax) and `share` (cents for
the creator). Another owner gets an empty list, and anybody else 404. It never says who bought or when.

Selling is a service of Accounts that any app can use, and the shared packages have the calls. What is Ayrport's own is the title: who may set
its price, what stays free, and whether a version can be opened (`TitleSales`, `CreatorMarket` and `TitleDelivery`).

Ayrport uses the authenticated Accounts service routes under `/v1/commerce/`. Listings use `listings/status`
and `listings`, what a title sold comes from `sales`, and what a person bought from `purchases`. Withdrawal targets the prior release through `listings/withdraw` with a stable `receipt` UUID for each notice. The `quote` response supplies
a current grant and available offers. After sales close, the `access` check can still verify a purchase.
Title responses keep the existing `purchase` field and can include a separate `tip`. An empty purchase URL and
no offers indicate closed sales. The return from checkout conveys no grant. A refund takes effect on the next
protected request, including a file or audio range in a session that already started.

Hiding, retiring, unpublishing or replacing a public listing records a withdrawal in PostgreSQL with the prior
release ID. Local removal takes effect immediately. The API retries delivery to Accounts in the background,
including after a restart. Nothing is offered again before outstanding withdrawals have arrived. New quotes are unavailable
while withdrawal is pending. Retiring the last published story excerpt also queues a withdrawal in the same
transaction. A withdrawal closes the sale of that release, also while it waits for its review.
Repeat delivery of the same receipt cannot close a sale that was started again.

### Reviewing retired titles

If [delegation](configuration.md#delegating-featured-titles) is enabled, open **Titles → Retired creator titles**
in Administration. Check every page once for historical losses, then review new retirements at each payout review.
This list shows the first permanent deletion date for a previously published creator title on this instance,
including deletion after unpublishing and deletion of a workspace. A new release, rename, temporary hide or
unpublishing alone leaves the title off this list. The list contains no names, files or buyers.

Copy the payment search into **Accounts → Payments and refunds → To decide**. For a separately confirmed permanent
legal removal, use the same format with the verified title ID, for example
`ayrport title-123456781234123412341234567890ab`. Replace `ayrport` with the instance ID. Check every page
across releases. A creator can switch from paid access to free access or tips, so the list alone cannot establish
that anyone paid. Exclude tips and settled refunds, check disputes and previous decisions, and repeat the search
after pending payments settle and at the next payout review. Keep order details and evidence private.
For a fresh review, finance records the new evidence reference (`retired-` and the title ID, or `legal-` and
the private removal reference) and a reason in Accounts. Viewing a retirement creates no case or refund.
