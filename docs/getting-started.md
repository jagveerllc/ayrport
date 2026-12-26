---
title: Getting started
description: "Play a first game and keep your progress, then find the guide for playing, publishing or running Ayrport."
---

Ayrport hosts browser games and digital stories, and can host poems, graphics and music too. Publishers upload a web build, try
it privately and choose who can open it.

Every game or story runs on a separate browser origin. It cannot read your sign-in or another title's data. It talks to
Ayrport through the app, which checks every request.

## Play your first game

1. Open **Games** and search by title, label, who made it or what the game is like. Public games need no account.
2. Open a game to see its controls and screenshots, then select **Play game**. If the keyboard doesn't respond once it has
   loaded, click or tap inside it. On a phone, the arrow tab on the right edge opens Ayrport's controls.
3. Before you leave, look at the controls. In a game that saves by itself they say **Saved to your account** when you are
   signed in, or **Saved on this device** when you play as a guest.

**Continue playing** takes you back to a recent game. Sign in to find it on every device, and to keep your scores and
achievements. [Playing and reading](playing.md) has the rest, such as [what to do when progress is
missing](playing.md#keep-your-progress).

## On your phone

Open Ayrport in your phone's browser and choose **Add to home screen** in the menu with your name, or at the end of the page if
you aren't signed in. Ayrport then opens full screen under its own icon, like any other app. An Android phone asks you to
confirm. On an iPhone or iPad the page shows which of the browser's buttons to press, and you sign in once more when you open it
from there.

## Go further

| To | Read |
|---|---|
| Find games, read stories, play the day's challenge, move a guest's progress to your account | [Playing and reading](playing.md) |
| Browse every kind of work, save what you like and share a collection | [Discover, save and collect](catalog.md) |
| Publish a game or a story, step by step | [Publish your first game or story](publishing.md) |
| Publish a poem, graphics or music | [Publishing poems, graphics and music](native-studio.md) |
| Export from Unity, Godot, Phaser, Defold, Construct or GameMaker | [Engine guide](engines.md) |
| Give a game cloud saves, scores, achievements, rooms and live events | [Game services SDK](game-services.md) |
| Add a logo and pictures | [Graphics and audio](media.md) |
| Save a game, story, poem, picture or track from ChatGPT, Claude or Gemini, or from a script | [Assistants and API keys](agents.md) |
| Look up roles, audiences, sharing, limits and moderation | [Workspaces, publishing and access](workspaces.md) |
| Run your own, with the kinds, the name and the look you choose, free or paid | [Make an Ayrport your own](customize.md) |

## Publish a game

Every game belongs to a **workspace**. Everyone has a Personal workspace; a Team workspace adds members with roles
(Owner, Admin, Member, Viewer). Owners, Admins and Members edit the team's games; Viewers can play the team's games but
not change them.

A workspace publishes while it has a **publishing right**, which comes with limits such as how many games it may have
and how much it may upload and deliver each month. It comes from the workspace's plan. The **Creator studio** says so
when a workspace can't publish yet.

In short, publishing is:

1. Create a game in the studio (a title, a game slug and a description).
2. Upload a ZIP of your built web game, with its `index.html` at the top or inside the ZIP's one folder.
3. Open its private preview and play it.
4. Choose specific people, your team or everyone.
5. Select **Publish game**. Future uploads will stay private until you activate a new release.

[Publish your first game](publishing.md) walks through each step, with a sample game to try it on.

## Run Ayrport yourself

Your own Ayrport can be a poetry journal, an arcade, a gallery, a listening room or all of them, under your own name.
[Make an Ayrport your own](customize.md) has what you can choose: the kinds of titles, the look, the labels, who gets in, and
whether anything costs money.

These guides follow `main`. If you're running a published release, use its matching documentation and SDK.

You can run Ayrport from source on your own machine, together with Accounts, which signs people in and keeps their
workspaces and plans: [Running on one machine](self-hosting.md#running-on-one-machine). Then
[try the sample game](publishing.md#try-it-with-the-sample-game).

For real people, install it on Kubernetes with the Helm chart: [self-hosting](self-hosting.md) covers Accounts, the database,
storage, the package processor and the game domain.
