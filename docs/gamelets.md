---
title: Previews
description: "Short ways into a title that everybody can try for free: a challenge to win, a scene of a story, the best part of a song."
---

A preview is a short way into a title: one level with a goal, a page of a story, twenty seconds of a song. Previews are what
people meet in [Explore](playing.md#explore), and they are on the title's page. Everybody can open them without an account, also those of a [title for sale](paid-artifacts.md).

They are part of the `.ayr` file, so there is nothing to upload or to approve. As soon as a title is public, so are the previews of its active version.

## Add a preview

A preview is a page of your title, usually the same one with a query. Say in `ayr.json` where it starts:

```json
{
  "chapters": [{ "id": "harbor", "title": "The harbor", "entry": "index.html?chapter=harbor" }],
  "previews": [
    {
      "id": "five-lights",
      "mode": "challenge",
      "title": "Five lights",
      "objective": "Light five stars in ten seconds.",
      "seconds": 10,
      "entry": "index.html?preview=five-lights"
    },
    {
      "id": "at-dawn",
      "mode": "excerpt",
      "title": "At dawn",
      "seconds": 40,
      "entry": "index.html?preview=at-dawn",
      "continueAt": "harbor"
    }
  ]
}
```

- A **challenge** can be won or lost. An **excerpt** is a part to read, watch or hear, and `continueAt` is the chapter where it goes on.
- Give each preview an `id` and keep it in later versions. A player's win belongs to it.
- [The format's page about previews](https://ayrport.org/format/) has every member and rule.

## Make it a good one

```js
const preview = new URLSearchParams(location.search).get('preview');
const player = await connect({ preview });
if (preview) startAt(preview); else showMenu();
```

- **Begin at once**, without a menu or a question. It may wait for one tap or key.
- **Say how it ends**: `player.finished('won')` or `player.finished('lost')` in a challenge, `player.finished('completed')` in an excerpt. Explore goes on after that, or offers another try.
- **Follow the player**: stand still while `paused`, and sound only while `audible`. Explore plays previews with sound until the person turns it off, and a
  browser may hold it back until the first tap.
- **Work by touch and by keyboard**, at the size of a phone.
- **Depend on nothing that was saved.** A preview has no saves, scores or achievements, and finds nothing in the browser's storage.

Ayrport may load the next preview while the one before it is on screen, and on a device with room for it also start it. It's then
paused and silent until its card is there.

Try each one before you publish: **Previews** on the title's page in Studio plays those of the version that you chose under **Artifact**, live or not, as
Explore will. **Scores** shows that version's scoreboards and achievements.

## Turn one off

In Studio, open the title and choose **Previews**. Turn off what shouldn't be shown. This lasts for later versions too, until you turn
it on again. [Assistants and scripts](contracts.md#previews) can do the same.

## Titles for sale

Everybody can download what a preview loads. Give a preview of a title for sale a page and media of its own, and list them in `files`: it can
then load nothing else. [Paid titles](paid-artifacts.md) has the rules.

## Wins

A signed-in player keeps a win for good, and the title's page shows how many of its challenges they have won. A win is what the player's
browser says, like a score. Winning a challenge doesn't unlock an achievement. A visitor's win counts for this visit alone.
