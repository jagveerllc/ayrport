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

| Category in the file | Matching action | Proposed Accounts descriptor |
| --- | --- | --- |
| `game` | `play` | `game` |
| `story` | `read` | `story` |
| `poem` | `read` | `poem` |
| `music`, `audio` | `listen` | `track` |
| `picture` | `view` | `image` |

The action `explore`, or none, is valid with each of them. Films, animations, comics, lessons, tools, works with
categories of two descriptors and conflicting actions remain free until a suitable commercial descriptor and review
procedure exist. Do not omit a category to bypass review. Existing purchase grants survive closure. Changing a
category does not change the original listing's binding. An owner may pause a listing even when the release is unavailable.

## Preparing a release

Everybody can download what a [preview](gamelets.md) loads. So a file for sale says in `files` of each preview what that is, and the preview
gets nothing else. Neither does it get the contents list. Give each preview a page of its own in a folder that holds no page of the whole work,
such as `previews/first-level/`:

```json
"previews": [{
  "id": "first-level",
  "mode": "challenge",
  "title": "The first door",
  "objective": "Open the door before the light goes out.",
  "seconds": 40,
  "entry": "previews/first-level/index.html",
  "files": ["previews/first-level/index.html", "previews/first-level/game.js", "previews/first-level/door.webp"]
}]
```

Never put a full recording into a preview and hide it with a seek limit or a crop. Make a separate file for the public clip.

The checks below apply together. Ayrport also makes them for films. Passing them alone does not make a title eligible for sale.

| Offering | Free material | Kept for buyers |
| --- | --- | --- |
| Game | Every challenge is free. A game may have none. | The full game, its levels and private content files |
| Story | At least one excerpt that says in `continueAt` with which chapter the story goes on | At least one chapter that no excerpt leads to |
| Poem | An excerpt, if you like | The complete poem |
| Music | An excerpt of 5 to 30 seconds with an audio file of its own | The full recording |
| Film | An excerpt of 5 to 30 seconds with a video file of its own | The full film |
| Picture | An excerpt with one of the pictures | At least one other picture, besides the cover |

A preview can't have a file of the whole work, neither under its own name nor as a copy. The exceptions are:

- the cover, styles and fonts
- the engine files that the operator [serves for every game](configuration.md#shared-libraries), by their exact digest
- files whose own `license` in `ayr.json` lets everybody pass them on and sell them: 0BSD, Apache-2.0, BSD-2-Clause, BSD-3-Clause, BSL-1.0,
  CC0-1.0, CC-BY and CC-BY-SA (3.0 and 4.0), ISC, MIT, MIT-0, MPL-2.0, OFL-1.1, Unlicense and Zlib. Every license of an expression with `AND` or
  `OR` has to be one of these.

Of several pictures, one can be seen whole. Any other JavaScript, WebAssembly or Godot pack file of a preview must be its own build. The title,
the description, the names of the chapters and the rest of what the maker says are on the title's page for everybody.

These checks are for a version, and Ayrport makes them again when somebody opens a preview. While a title is for sale, the previews of a version
that doesn't pass aren't shown and don't open, also when that version is from before the title had a price. Its maker can still test them. A
title that the [operator sells](configuration.md) gets no new version that doesn't pass.

## Review before sale

1. Confirm the descriptor, seller eligibility, rights and pricing. Confirm that all media and modes present in the work are represented in the review. If the commercial classification is uncertain, leave sales closed.
2. Inspect the full build and the files in every preview, including scripts, data URLs, captions, alternate encodings and shared libraries. Play the previews together and verify that their combined content does not reconstruct the full work. Compare the actual decoded clip lengths against the advertised lengths and the master. Verify the ordering of graphics and the continuation paths in the rendered title.
3. Check the exact release again before opening sales. An approval is for one version with all of its previews, so another version needs a new one, even if its previews have the same names. Recheck every preview before a replacement goes live.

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
   matching validated release. Record the SHA-256 of the `.ayr` file and the storage prefix that it prints to stderr.

   ```sh
   umask 077
   psql -X -q 'service=ayrport_review' -v product="$PRODUCT" -v resource="$RESOURCE" \
     -v workspace="$WORKSPACE" -v version="$RELEASE_ID" \
     -f tools/artifacts/review-release.sql > "$REVIEW_DIR/inventory.csv"
   ```

3. Copy only the release files in that inventory from verified storage into an empty
   `objects` directory under the reported prefix. Exclude source, other versions and credentials.
   If the maker's `.ayr` file is available, compare its SHA-256. Verify every unpacked file before opening it.

   ```sh
   python3 -I tools/artifacts/verify-storage.py "$REVIEW_DIR/objects" < "$REVIEW_DIR/inventory.csv"
   ```

4. Inspect the reviewed copy without credentials, in a disposable sandbox isolated from other
   sites, host files and the network. Serve each preview with only the files that it lists.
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

Everybody gets the previews of the active version as soon as the title is public,
until its maker turns one off in Studio. The title may remain locked while the
sale is unavailable. For a replacement submitted for review, activation checks
the approval for the exact version, including its free previews, and all of them
switch within one database transaction. Turning a preview off changes neither
the approved version nor its sale.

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
   Repeat with a version of the pass's second title that lacks a required
   preview. Both the direct offer link and the catalog must now close the offer.
   Go back to the version before and repeat after disabling the delivery check endpoint.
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
