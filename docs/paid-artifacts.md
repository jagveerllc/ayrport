---
title: Paid multimedia and free previews
description: "Check commercial eligibility, protect buyer files and verify free samples before opening checkout."
---

Setting an action or category never authorizes a sale or selects tax treatment. A reviewed listing and an approved release are separate from the editable project. Keep the commercial descriptor, the preview approvals and the source manifest in agreement. Changing a category cannot turn a purchased title into a free one.

## Eligibility for seller review

For a new sale or tip, declare one supported commercial category in the exact
release being submitted. Ayrport proposes that category to Accounts for review.
The reviewer must inspect the delivered work and confirm the descriptor and its
configured tax treatment before approval. The underlying storage kind is shared
by every artifact and cannot identify what a customer buys.

| Category examples | Matching action | Proposed Accounts descriptor |
| --- | --- | --- |
| `game`, `games` | `play` | `game` |
| `story`, `stories`, `book`, `fiction` | `read` | `story` |
| `poem`, `poetry` | `read` | `poem` |
| `music`, `track`, `audio`, `song` | `listen` | `track` |
| `graphic`, `graphics`, `gallery`, `image`, `illustration` | `view` | `image` |

The neutral `explore` action is also valid. Multiple labels for one class are fine.
Genre labels cannot establish a class on their own. Films, animations, mixed
commercial classes and conflicting actions remain free until a suitable
commercial descriptor and review procedure exist. Do not omit a category to
bypass review. Existing purchase grants survive closure. Changing a category
does not change the original listing's binding. An owner may pause a listing
even when the release is unavailable.

## Preparing a release

Keep assets for buyers outside `previews/`. Each preview is an independent website at `previews/{slug}/index.html` with local relative URLs. Its preview origin serves the files below that one folder and the [files it shares](gamelets.md#share-files-with-the-full-title), to everybody. Never ship a full recording and hide it with a seek limit or crop. Generate a separate file for the public clip. See [the artifact guide](artifacts.md) for the manifest and publication steps.

The inventory checks below apply together. The checker also validates previews of proposed films and mixed releases. Passing those checks alone does not make a release eligible for sale.

| Offering | Free material | Kept for buyers |
| --- | --- | --- |
| Game | Every supplied challenge is free. A game may have none. | Full game, levels and private content files |
| Story | At least one `continue` preview with a declared destination | At least one route outside the union of the destinations, with protected scene content |
| Poem | Optional shorter excerpt. An interactive continuation also needs a reserved route. | Complete poem |
| Music | A `clip` containing a separate audio file with a declared length of 5 to 30 seconds | Full recording, longer than the clip |
| Film | A `clip` containing a separate video file with a declared length of 5 to 30 seconds | Full film, longer than the clip |
| Gallery or illustration | The first `view` preview includes the exact cover image. Name it `cover.png` or an equivalent supported image extension. Without a named cover, the first image by ordinal path is used. | At least one different graphic |

Use distinct content for each preview. The server checks required modes, matching indexed files, independent launch paths, release-specific digests and exact slot approvals. It rejects duplicate preview bundles, and any file of the full work in a preview, whether `shared` names it or the folder has a copy under another name. Three kinds of files may be in both: styles, fonts, and the engine files that the operator [serves for every game](configuration.md#shared-libraries), by their exact digest. Any other JavaScript, WebAssembly or Godot pack file of a preview must be its own build. The free graphic is intentionally shared. The full game page, work data and commercial files should only be in the full package.

## Review before sale

1. Confirm the descriptor, seller eligibility, rights and pricing. Confirm that all media and modes present in the work are represented in the review. If the commercial classification is uncertain, leave sales closed.
2. Inspect the full build and the files in every preview, including scripts, data URLs, captions, alternate encodings and shared libraries. Play the previews together and verify that their combined content does not reconstruct the full work. Compare the actual decoded clip lengths against the advertised lengths and the master. Verify the ordering of graphics and the continuation paths in the rendered title.
3. Check the exact release and preview approvals again before opening sales. Replacing a release invalidates its former preview approvals, even if a slug and title did not change. Recheck every preview before a replacement goes live.

The server cannot infer the contents of arbitrary JavaScript, decode every user-defined format, detect all re-encodings or prove ownership. A passing inventory check does not replace review. Keep the sale closed when the review cannot establish these conditions. The same access and moderation checks apply to paid and free previews.

### Review an inactive replacement

A listing link opens the currently active public page. It may still serve the previous version.
For a replacement, use only the exact pending listing from Accounts. Do not ask to join a
creator's workspace. Do not use a draft or a link supplied separately by a seller.

1. With authorized read-only access, record the product, title resource, workspace and pending
   version from the operator queue. The resource is `title-` plus the title UUID with no hyphens.
   The version is the release UUID, including hyphens. Check the intended seller and audience.
2. On an isolated review machine, create a fresh restricted directory on encrypted storage.
   Use the following query on the correct installation. It fails when there is no single
   matching validated release. Record the archive SHA-256 and storage prefix it prints to stderr.

   ```sh
   umask 077
   psql -X -q 'service=ayrport_review' -v product="$PRODUCT" -v resource="$RESOURCE" \
     -v workspace="$WORKSPACE" -v version="$RELEASE_ID" \
     -f tools/artifacts/review-release.sql > "$REVIEW_DIR/inventory.csv"
   ```

3. Copy only the release files in that inventory from verified storage into an empty
   `objects` directory under the reported prefix. Exclude source, other versions and credentials.
   Cross-check the archive digest with the immutable build record. If the original ZIP is available,
   hash it directly. Verify every unpacked file before opening it.

   ```sh
   python3 -I tools/artifacts/verify-storage.py "$REVIEW_DIR/objects" < "$REVIEW_DIR/inventory.csv"
   ```

4. Inspect the reviewed copy without credentials, in a disposable sandbox isolated from other
   sites, host files and the network. Serve each preview with just its own folder as root, plus the files it shares.
   Test the full entry separately. Never run arbitrary project scripts on the operator machine.
   Check the permissions, disclosures and sample rules above. Destroy the review copy when
   finished in accordance with local evidence retention policy.
5. Immediately before approval recheck the exact pending version, seller, resource, product,
   workspace and archive digest. Record the decision against that version. If anything has changed,
   verification fails, or a safe review environment is unavailable, keep the replacement unapproved.

## Configuration and activation

For an operator sale, configure the product's `Marketplace:DeliveryChecks` entry
in Accounts and its matching key in Ayrport. Set `Commerce:DeliveryCheckKey` even if the operator
alone sells titles. When `Commerce:CreatorSales` is off, only operator checks are
accepted. Do not enable sales without configuring both sides. On a configured host,
the operator check uses the resource and `operator-v1` for the current contents
of a pass. A creator checkout instead uses its immutable release ID. Keep ordinary
subscriptions and marketplace tips separate from these title purchases.

For a first publication, review and publish the free previews from Manage.
The title may remain locked while the sale is unavailable. For a replacement
submitted for review, activation checks the approval for the exact archive,
including its free previews. The active release and approved slots switch within
one database transaction. A retired slot name cannot be reassigned. Resolve
slot conflicts before attempting activation again. Removing an approved preview
from a paid title queues withdrawal and blocks new sales while existing buyer
access is still decided by the original grant.

## Verify before enabling payments

Roll out the Ayrport delivery check before you turn on sales in Accounts. For a shared pass,
use a staging copy with two current public titles. Reserve the `title-<uuid in N format>`
namespace for creator listings. A resource name in this namespace cannot be an operator pass.

1. Confirm the staging catalog has the intended marketplace descriptor for each
   offering. Leave unsupported commercial classifications off. Ensure the
   payment provider and both services point to the same test installation.
2. Use one owner, one customer and one guest. Check an approved free preview as
   the guest. Verify that the full launch and a request for a buyer-only file
   both fail. A public catalog price must not by itself permit checkout.
3. Open the detail page as the customer. Open and resume a test checkout.
   Repeat after removing one required preview from the second title of the
   pass. Both the direct offer link and the catalog must now close the offer.
   Restore the preview and repeat after disabling the delivery check endpoint.
   The server must reject checkout, including retries.
4. Complete a test purchase. Check the receipt and the grant for that exact
   resource. Test a replacement with changed preview bytes. While it awaits
   review the previous approved version must remain available to its buyers.
   After approval, verify the title pointer and every live preview digest.
5. Exercise withdrawal, a test refund, a dispute and expiry. Compare the
   provider events with the Accounts ledger and the effective access grant.
   Closing an offer alone must preserve the purchase. Replay the same event
   and confirm there is still a single financial effect.
6. Hide a title through Administration. Check search, embedded playback, a fresh
   request from a previously open player and delivery approval. Compare the
   reported release and approved digests with the public version. A report
   must contain no source files or private builds.

Record the release IDs, public digests, resource keys, test event IDs and
outcomes. Omit keys, signed URLs and buyer details. Stop new checkouts on any
mismatch. Review open provider sessions and recurring charges separately.
The check runs when opening or resuming checkout and cannot recall an already
issued external session. Preserve existing grants and the last compatible
reader until payments and storage reconcile.
