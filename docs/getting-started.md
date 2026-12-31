---
title: Getting started
description: "Play a first game and keep your progress, then find the guide for playing, publishing or running Ayrport."
---

Ayrport hosts interactive multimedia. Text, sound, video, images and games all open in
a browser. A title runs on its own origin. The app checks access to platform services.

## Play your first game

1. Open **Discover** and search or choose a category. Start with a free public title.
2. Check its description and controls, then select its main action. Each title supplies
   its own interaction. Some require a tap or key press to start sound.
3. For a shorter introduction, choose **Explore**. [Free previews](playing.md#explore)
   can include challenges, reading excerpts and clips.
4. Sign in to use cloud progress in works that support it. See [saving](playing.md#keep-your-progress).

## On your phone

Open Ayrport in your phone's browser and choose **Add to home screen** in the menu with your name, or at the end of the page if
you aren't signed in. Ayrport then opens full screen under its own icon, like any other app. An Android phone asks you to
confirm. On an iPhone or iPad the page shows which of the browser's buttons to press, and you sign in once more when you open it
from there.

## Go further

| To | Read |
|---|---|
| Find games, read stories, play the day's challenge, move a guest's progress to your account | [Playing and reading](playing.md) |
| Browse the multimedia catalog, save what you like and share a collection | [Discover, save and collect](catalog.md) |
| Publish a game or a story, step by step | [Publish your first game or story](publishing.md) |
| Write a poem, a story, a game or anything else in the browser, and publish it | [Create in Ayrport Studio](native-studio.md) |
| Export from Unity, Godot, Phaser, Defold, Construct or GameMaker | [Engine guide](engines.md) |
| Give a game cloud saves, scores, achievements, rooms and live events | [Game services](game-services.md) |
| Add a logo and pictures | [Listing artwork and media](media.md) |
| Save a game, story, poem, picture or track from ChatGPT, Claude or Gemini, or from a script | [Assistants and API keys](agents.md) |
| Look up roles, audiences, sharing, limits and moderation | [Workspaces, publishing and access](workspaces.md) |
| Run your own, with the labels, name and look you choose, free or paid | [Make an Ayrport your own](customize.md) |

## Publish a game

Every title belongs to a **workspace**. Everyone has a Personal workspace; a Team workspace adds members with roles
(Owner, Admin, Member, Viewer). Owners, Admins and Members edit the team's titles; Viewers can play the team's titles but
not change them.

A workspace publishes while it has a **publishing right**, which comes with limits such as how many titles it may have
and how much it may upload and deliver each month. It comes from the workspace's plan. The **Creator studio** says so
when a workspace can't publish yet.

1. Start a private [draft in Studio](native-studio.md) from a template or from your files, and save it as a version. A game that you made with other tools
   can also be uploaded as an [`.ayr` file](publishing.md#2-make-the-file).
2. Try the version in its private preview.
3. Review its page and audience before publishing. For paid work, read the
   [commercial requirements](paid-artifacts.md) first.
4. Add [previews](gamelets.md) so people can try the work in Explore.

## Run Ayrport yourself

Your own Ayrport can be a poetry journal, an arcade, a gallery, a listening room or all of them, under your own name.
[Make an Ayrport your own](customize.md) has what you can choose: the look, labels, who gets in and
whether anything costs money.

These guides describe the matching code revision. If you're running a published release, use its matching documentation.

You can run Ayrport from source on your own machine, together with Accounts, which signs people in and keeps their
workspaces and plans: [Running on one machine](self-hosting.md#running-on-one-machine). Then
[try the sample game](publishing.md#try-it-with-the-sample-game).

For real people, install it on Kubernetes with the Helm chart: [self-hosting](self-hosting.md) covers Accounts, the database,
storage, the package processor and the game domain.
