---
title: Make an Ayrport your own
description: "Choose what your Ayrport offers, its name and look, what sorts its titles, who gets in and what you charge for."
---

An Ayrport can be a poetry journal, an arcade, a gallery, a listening room or all of them at once, under your own name and
on your own terms. All of that is settings: you don't change code or build anything again.

- [Choose what it offers](#choose-what-it-offers)
- [Give it a name and a look](#give-it-a-name-and-a-look)
- [Arrange the menu and the links](#arrange-the-menu-and-the-links)
- [Sort the titles](#sort-the-titles)
- [Decide who gets in](#decide-who-gets-in)
- [Decide what to charge for](#decide-what-to-charge-for)
- [Check the result](#check-the-result)
- [Change it later](#change-it-later)

The examples are values for the Helm chart. [Self-hosting](self-hosting.md) installs Ayrport with them, next to Accounts, which
signs people in and keeps their workspaces and plans. [Shared settings](shared-settings.md) and [Configuration](configuration.md)
have the same settings as environment variables. The server checks them when it starts, and stops with a message that names the
setting when one is wrong.

## Choose what it offers

Ayrport has one multimedia catalog. An illustration, film or game uses the same release
format. Keep the internal catalog key `game` and add [labels](labels.md) to describe your
community. A creator can assign multiple category slugs to a release. Include the
appropriate [launch action](artifacts.md#access-and-storage).

```yaml
config:
  catalog:
    enabledKinds: [game]
```

Use `/artifacts` to browse. A community that highlights poetry can link to
`/artifacts?category=poetry`. A label or category is a discovery filter. Use workspace
admission and moderation to enforce any editorial policy.

All publishing needs storage, isolated processing and delivery. Start with the
[manual authoring profile](configuration.md#game-projects). You can keep models disabled,
turn off private projects to accept external packages only or enable managed builds independently.

## Give it a name and a look

```yaml
config:
  instance:
    id: poetry-journal
    name: Poetry Journal
    description: New poems every week.
  branding:
    logo: /brand/logo.svg
    favicon: /brand/icon.png
    socialImage: /brand/social.png
    accentColor: "#0a7d5c"
    theme: light
    fontFamily: serif
    tagline: New poems every week
```

- **`id`** is what Accounts calls your Ayrport. Choose it before you install, because it can't change later. With an ID other than
  `ayrport`, the sign-in page is a plain one with your name, without Ayrport's logo and colors.
- **`name`** is what people read in the bar, in the browser's tab and on a phone's home screen.
- **`accentColor`** colors buttons, links and marks. Text in it is made darker or lighter until it is readable.
- **`theme`** is `dark`, `light` or `system`. People can choose another for themselves, unless `allowUserTheme` is `false`.
- **`fontFamily`** is `system`, `sans`, `serif` or `mono`.

Leave out what you don't want to change. [Shared settings](shared-settings.md#the-instance) has all of them, with languages and
the time zone.

The logo, the icon and the picture for link previews are files that the web app serves. Put them into a ConfigMap (up to 1 MiB
in all) and mount it into the web app, where the folder `brand` becomes `/brand/`:

```sh
kubectl -n ayrport create configmap ayrport-brand \
  --from-file=logo.svg --from-file=icon.png --from-file=social.png
```

```yaml
frontend:
  extraVolumes:
    - name: brand
      configMap: { name: ayrport-brand }
  extraVolumeMounts:
    - name: brand
      mountPath: /usr/share/nginx/html/brand
      readOnly: true
```

The icon is also what people get on their phone's home screen, so make it an SVG, or a PNG of 512 by 512 pixels.

## Arrange the menu and the links

```yaml
config:
  navigation:
    landingPage: artifacts
    order: [artifacts, collections, explore]
    hidden: [studio]
    customLinks:
      - { label: Submissions, url: "https://example.com/submissions" }
  links:
    about: https://example.com/about
    support: https://example.com/help
    terms: https://example.com/terms
    privacy: https://example.com/privacy
```

`landingPage` is what opens first. [Configuration](configuration.md#what-people-can-do-here) has the names of the pages. A page in
`hidden` is only gone from the menu, and people who know its address still reach it. To turn a part off for everyone, use one of
the feature switches on the same page, such as `publishing` or `discovery`.

The links are in the footer, and one that isn't set isn't shown. If you run a changed version of Ayrport, its license asks you to
offer the source code to the people who use it: put its address in `links.source`.

## Sort the titles

Genres, styles, moods: you choose the labels for the catalog. There are no labels until you set them. A type of label
has values that publishers choose from, or is a yes or no.

```yaml
config:
  catalog:
    labels:
      game:
        - key: form
          name: Form
          values:
            - { key: sonnet, name: Sonnet }
            - { key: haiku, name: Haiku }
            - { key: free-verse, name: Free verse }
        - { key: spoken, name: Read aloud, boolean: true }
```

People filter the catalog with them, search finds them, and the first type stands on the cards. [Labels](labels.md) has every
field, translations and what happens when you change one later.

## Decide who gets in

| To | Set |
|---|---|
| Let everyone look, and publish or comment after signing in | Nothing. This is the default |
| Show titles only to people who are signed in | `config.features.publicAccess: false` |
| Decide who may have an account at all | `admission` in the [installation file](self-hosting.md#one-file-for-the-whole-installation) of Accounts: `open`, `invite`, `approval` or `closed` |

For a private Ayrport set both of the last two. With `publicAccess` alone, anyone can make an account and look.

Publishers decide for each title whether it is for everyone, for people with the link, for their team or for people they invite
([audiences](publishing.md#6-set-the-price-and-who-can-open-it)). To choose what stands at the top of **Discover**, name yourself as an
[operator](workspaces.md#operators).

## Decide what to charge for

Ayrport never handles money itself. Accounts does, with your own Stripe account, and Ayrport asks it what a workspace or a person
may do. Nothing costs anything until you change that. You can combine the ways:

| Way | Who pays | What for |
|---|---|---|
| [Free](#free) | Nobody | |
| [Plans for publishers](#plans-for-publishers) | A workspace, each month or year | Publishing, or publishing more |
| [Paid titles and passes](#paid-titles-and-passes) | A reader, player or listener | One title or a group of titles, once, each month or each year |

Publishers can also put a [support link](publishing.md#support-link) on a title, which leads to their own page for tips or a shop.
You need no Stripe account for that.

### Free

Set `billing` to `none` in the [installation file](self-hosting.md#one-file-for-the-whole-installation) of Accounts. Every
workspace can then publish, without limits. On a server that you share with people you don't know, set `Billing:FreeLimits` to
`true` in Accounts: every workspace then has the limits of the Free plan. What a plan allows is in Accounts' `catalog.json`,
under the ID of your Ayrport. Read these limits and set your own:

| Limit | What it caps in a workspace |
|---|---|
| `games` | Multimedia titles, drafts included |
| `published_games` | Titles that are published at the same time |
| `upload_bytes_mb` | One upload, in MiB, up to 256 |
| `retained_bytes_mb` | The files that Ayrport keeps, in MiB |
| `monthly_delivery_mb` | What people download of its titles in a month, in MiB. Members can go on to twice as much |

A workspace may publish when its plan has the feature `publish_games`. `null` means no limit, except for `upload_bytes_mb`.
[Limits](workspaces.md#limits) says what happens when one is reached.

To choose the publishers yourself, turn on `Billing:FreeLimits` and take `publish_games` out of the Free plan. An operator of Accounts then gives single
workspaces a higher plan without a payment, for good or until a date.

### Plans for publishers

Set `billing` to `stripe`. People then subscribe in the account center to Pro, for a Personal workspace, or to Team, with a price
for each seat. Enterprise is for what an operator agrees with a customer.

In `catalog.json` you set what each plan allows, with the limits above, and the monthly and yearly prices of Pro and Team. Accounts'
script `stripe-bootstrap` creates those prices in your Stripe account.

When a plan ends, the workspace's titles go offline, and nothing is deleted. After a new payment an editor puts them back in one
step ([publishing rights](workspaces.md#publishing-rights)).

### Paid titles and passes

Before selling, confirm that the exact release meets the [paid artifact rules](paid-artifacts.md). For owner-managed prices and tips in Studio, see
[Sell a title or take tips](creator-marketplace.md). Operators can also configure individual offers and passes as follows.

1. In Accounts, set up the marketplace. It takes the payments, keeps your fee and pays the creators through Stripe Connect. It
   is off at first and needs `billing: stripe`. Read its guide on payouts, refunds and taxes, and try everything in Stripe's test
   mode.
2. Add an offer there: a label, a price, the creator who is paid, and the **resource** it unlocks, which is a name that you
   choose. An offer of the kind `sale` is paid once, and `monthly` and `yearly` are memberships. A `tip` pays the creator and
   unlocks nothing.
3. In Ayrport, map the title to the resource. The title's ID is at the end of its address:

   ```yaml
   config:
     commerce:
       resources:
         22222222-2222-2222-2222-222222222222: winter-pass
   ```

4. Set `secrets.deliveryCheckKey` or use the `delivery-check-key` entry in the existing Secret. Use the same private value
   in the [Accounts delivery check](paid-artifacts.md#configuration-and-activation). This applies to passes even with creator sales off.
5. Publish the title and approve its free previews. Titles without a mapping or a Studio sale binding are free for everyone who can open them.

**A pass** is one resource for several titles. Whoever buys it can open all of them:

```yaml
config:
  commerce:
    resources:
      22222222-2222-2222-2222-222222222222: winter-pass
      33333333-3333-3333-3333-333333333333: winter-pass
      44444444-4444-4444-4444-444444444444: winter-pass
```

An offer pays one person, so make a pass of one creator's titles.

Before you sell the first title, know what people see:

- **Its page** says what it is, like any other: the description, the pictures, the labels and who made it. The price and **Buy**
  stand in place of **Play** or **Read**. **Buy** leads to the offer in Accounts, and people sign in first. Once they have paid,
  the title opens on every device where they are signed in. With several offers for one resource, the page lists each with its
  label and price. Tax is added to prices at checkout.
- **The full title** and its protected files require the grant. Only approved website
  previews are free. Each uses an independent folder. See [eligibility and free previews](paid-artifacts.md).
- **Explore** can show those free previews. A gamelet can also be the daily challenge.
- **A purchase opens nothing else.** A title that is private, offline or hidden by a moderator stays closed, and its workspace
  still needs a plan that lets it publish.

The price comes from Accounts, so there is nothing to repeat here. A page can show a changed price a minute late, and nobody pays
the old one, because Accounts takes the payment.

Don't map a title that its creator sells in [Studio](creator-marketplace.md). It would stay closed for everyone, its buyers
included, until the line is gone again. A mapped title takes no tips through Studio either.

To stop selling, close the offer in Accounts and keep the line here: buyers keep their access, and the page stays, without a price.
Without the line, the title is free for everyone. Never give a resource's name to something else, because people have paid for what it was.
[Workspaces](workspaces.md#paid-titles) has how each request is checked.

## Check the result

1. Inspect `GET /api/config` and confirm the expected instance, labels, Studio and build settings.
2. Create a private draft from a manual starter, edit it, test it and save a version.
3. Check that a guest cannot open the draft. Publish a free version to a test audience
   and verify the exact public release. If you use previews, test each folder independently.
4. Check sales separately against a test Accounts installation. Verify that the checkout,
   preview and full launch each enforce the intended permission.

## Change it later

A category is part of the verified release. Change the source manifest, review a new
version and reapprove its previews. To change labels, follow [the label guide](labels.md).
To restrict admission, use the [feature and access controls](configuration.md).
Review existing access and purchase obligations before retiring a title or resetting content.
