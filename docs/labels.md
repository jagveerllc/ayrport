---
title: Labels
description: "Set the types of label and their values that sort each kind of title, and use them in the Studio, the API and the catalog."
---

The person who [runs an Ayrport](customize.md) decides what sorts its titles. For each kind (games, stories, poems, graphics and music) they
set **types of label**, such as a story's style, and the **values** of each type, such as illustrated or animated.
Publishers answer each type with one of its values, and people browse by them. A title's [tags](contracts.md#game-page-details) are a publisher's own words for the search.

No labels are set at first. Titles then have none, and the catalog shows no filters for them.

## Where people see them

- **In the catalog**, the first type with values stands above the list as buttons, and every type has a menu. The address
  keeps the choice, so a filtered list can be shared: `/stories?label=style:animated`.
- **On a card**, the values of that first type. **On a title's page**, all of its labels, each a link to the others like it.
- **On Home**, the first type's value stands under a title.
- **In search**, which finds a title by the names of its labels in every language you give them, and by their aliases.
- **In more like this**, which shows titles that share a value of the first type.
- **In the Studio**, under a title's details, and in what a connected assistant can read and set.

Put the most useful type first: its order decides all of this. Values also keep your order.

## Set the labels

Labels are a list under `Catalog:Labels:<kind>`, with the kind `game`, `story`, `poem`, `image` or `track`. This gives
stories a type with values and a yes or no:

```json
{
  "Catalog": {
    "Labels": {
      "story": [
        {
          "key": "style", "name": "Style", "names": { "de": "Stil" },
          "values": [
            { "key": "illustrated", "name": "Illustrated", "names": { "de": "Illustriert" } },
            { "key": "motion-comic", "name": "Motion comic", "aliases": ["Animated comic"] }
          ]
        },
        { "key": "audience-participation", "name": "Audience participation", "boolean": true }
      ]
    }
  }
}
```

| Field | Of | Meaning |
|---|---|---|
| `key` | Type, value | What the API, addresses and files call it: up to 40 lowercase letters, digits and single hyphens. Keep it when you change the name |
| `name` | Type, value | What people read, up to 60 characters |
| `names` | Type, value | Optional names in the languages of the web app: `en`, `de`, `es` and `fr`. `name` is used where there is none |
| `values` | Type | Its values, up to 100, in the order people see them |
| `boolean` | Type | `true` for a yes or no, instead of `values` |
| `aliases` | Value | Optional other words that a search finds it by |

A kind can have up to ten types. A mistake here stops startup, with a line that names the setting.

[`examples/labels.json`](../examples/labels.json) has labels for all five kinds. To start from it:

- **Docker Compose**: copy it to `config/appsettings.extra.json` and mount that file into the backend, as `.env.example`
  shows.
- **Helm**: put the same list under `config.catalog.labels`
  ([how](../charts/ayrport/README.md#catalog-presets)).
- **`dotnet run`**: copy it to `backend/Ayrport.Api/config/appsettings.extra.json`.

Keep the whole list in one file: ASP.NET Core merges lists from two places
[by position](configuration.md#how-settings-are-supplied). Restart every API replica to change labels.

## Change them later

- **A new name** shows everywhere at once. Titles keep the key.
- **A new type or value** is there for publishers at once. Titles that exist don't have it until their publishers choose it.
- **A key you remove** disappears from the catalog, search and title pages at once. A title keeps it unseen until its
  publisher next saves its details, so putting the key back soon restores it.
- **A new key for the same thing** is a removal and an addition: its titles have to be labelled again.

A list filtered by a yes or no counts a title that says neither as no.

## Label a title

In the Studio, choose the labels under a title's details and select **Save details**, or **Save listing** for a poem, graphics or music.
A change to a published title's labels is live at once.

In the API, `labels` is an object with one value for each type, and `true` or `false` for a yes or no. `GET /api/config` lists
the types and values an instance has, without signing in, as `settings.catalog.labels`.

`PUT /api/workspaces/{id}/games/{gameId}` takes `labels` for every kind of title, beside its other
[details](contracts.md#game-page-details), and so does the request that creates a title:

```json
{"title":"Tide","description":"At sea","audience":"Public","stateToken":"TOKEN","labels":{"style":"illustrated","audience-participation":true}}
```

It is the whole set: `{}` removes them all, and leaving `labels` out changes nothing. The answer has them in the instance's
order.

| HTTP code | Problem | Meaning |
| --- | --- | --- |
| 400 | `invalid-labels` | A label this instance doesn't have for this kind of title. The detail lists the ones it has, each as `type:value`. Nothing was saved |

## Filter by labels

`GET /api/games`, `GET /api/stories`, a team's games and `GET /api/works` take `label`, written `type:value`, as often as you
like. Two labels of the same type mean either, and labels of different types mean both:
`?label=style:illustrated&label=style:animated&label=audience-participation:true`.
`/api/works` also needs `kind`, because each kind has labels of its own. A label that the instance doesn't have is a 400.

Every card and title answers its `labels`, in the instance's order.
