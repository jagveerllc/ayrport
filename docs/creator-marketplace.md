---
title: Creator listings and tips
description: "Prepare a free sample, submit a title for review in Studio and manage test offers with Accounts."
---

In an enabled test marketplace, a workspace owner can sell hosted access to a game, story, music track, graphics set
or poem. A one-time tip supports the creator and never grants access. Accounts handles seller approval, checkout,
receipts and refunds. It supplies Studio with the currency, allowed prices, fee schedule and payout settings.

## Prepare the release

Choose a public audience and upload a release. **Keep a new paid title unpublished** until Studio has accepted your
sale submission and confirms that the purchase check is in place. If you previously shared a title for free, copies that
people already have cannot be recalled.

| Title | What visitors can open |
| --- | --- |
| Game | Any published gamelet. Each declared challenge needs its own standalone files. Games without gamelets can also be sold. |
| Story | A published standalone excerpt. Declare at least one in the release. After publishing the title, publish the excerpt before offering the story for sale. |
| Music | A separate audio clip. Select its start and length during upload and include the resulting clip in the edition. It must be shorter than the recording. The complete recording, waveform and lyrics stay behind the purchase check. |
| Graphics | The first graphic. Use at least two images and select the first as the cover. If downloads are allowed, people can also download the free cover. Older operator listings with a single image or another cover show a reduced preview. |
| Poem | An optional excerpt shorter than the full text. Leave it blank for a listing without an Explore preview. |

Free previews from public titles can appear in Explore. The daily challenge can include a free gamelet from a paid
game. The same publishing rights, visibility, moderation, audience notices and delivery limits apply as on the title page.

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
requires a new full-title launch and a valid license. A query parameter or fragment cannot open a parent file.
Free titles retain the ordinary shared build format. Existing operator-paid packages need standalone folders before
their samples can join Explore.

## Submit and manage the offer

1. In **Sales and tips**, follow the Accounts link to apply as a seller and complete the required onboarding.
2. Choose a sale or tip. Review the amount and estimated proceeds, then submit the current release for review.
   A sale submitted on a draft enables the purchase check once Accounts accepts the submission. On an existing free
   public title, the sale takes effect when you publish the approved offer.
3. Publish the title and any samples in Studio. Once the offer is approved, publish it separately. If publication
   fails after the purchase check was set, the title stays protected. Refresh the listing to check its status.
4. Update the price or pause new sales in Studio. Activating a different release or renaming the title requires a new
   submission. Existing buyers keep their license when sales pause. Hidden, withdrawn or offline titles remain unavailable.

## Operator setup

Apply the `CreatorListings` database migration and deploy the matching API to every replica before enabling creator sales.
In Accounts, configure the test marketplace for the same instance, with verified sellers, terms, approval and checkout
controls. Games and stories need game delivery enabled with a working local or bucket storage configuration.
Music and graphics need working storage. Keep the free samples available for as long as the offer is public.
In Ayrport set `Commerce:CreatorSales` to `true`, or use the chart setting below. The default is off.

```yaml
config:
  commerce:
    creatorSales: true
```

Keep [operator mappings and passes](workspaces.md#paid-titles) separate. A creator resource is `title-` followed by
the title's 32 lowercase hexadecimal UUID digits. Its permanent binding includes the instance ID. Turning off creator
sales hides listing actions and purchase links. A bound sale still requires a current grant. Keep Accounts connected
and retain the binding across restores or rollbacks. Never run a server version that predates these checks against
a catalog containing creator sales.

### Service contract

Studio sends `POST /api/games/{id}/listing/status` with `kind` set to `sale` or `tip`. Changes use
`POST /api/games/{id}/listing` with the kind, `action` (`submit`, `publish`, `price`, `pause` or `resume`), current
`revision` and `version` (the active release UUID). Submit and price also take `amount` in integer cents.
Only the signed-in workspace owner can manage offers. The API supplies identity, workspace, instance, resource,
artifact type and title from trusted records. Status includes the Accounts policy and any `sampleIssue`.
`saleBound` means a license is required even if no offer is currently available.

Ayrport uses the authenticated Accounts service routes under `/v1/commerce/`. Listings use `listings/status`
and `listings`. Withdrawal targets the prior release through `listings/withdraw` with a stable `receipt` UUID for each notice. The `quote` response supplies
a current grant and available offers. After sales close, the `access` check can still verify a purchase.
Title responses keep the existing `purchase` field and can include a separate `tip`. An empty purchase URL and
no offers indicate closed sales. The return from checkout conveys no grant. A refund takes effect on the next
protected request, including a file or audio range in a session that already started.

Hiding, retiring, unpublishing or replacing a public listing records a withdrawal in PostgreSQL with the prior
release ID. Local removal takes effect immediately. The API retries delivery to Accounts in the background,
including after a restart. Studio waits for outstanding withdrawals before publishing or resuming an offer. New quotes are unavailable
while withdrawal is pending. Retiring the last published story excerpt also queues a withdrawal in the same
transaction. A withdrawal invalidates outstanding publish and resume requests for that specific release.
Repeat delivery of the same receipt cannot close a newly resumed sale.
