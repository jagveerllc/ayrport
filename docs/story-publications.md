---
title: Publish a branching story
description: "Illustrated scenes, narration and a free excerpt in one .ayr file."
---

1. Begin with the story template of the format's command, `ayrport new story my-story`, or with a blank project in [Studio](native-studio.md).
   The [format's documentation](https://ayrport.org/docs/) has a guide to its reader.
2. Write each scene and link the choices to scenes that exist. It has to work with a keyboard, read well on a phone, and have a
   transcript for what is spoken. Keep illustrations and narration in the file, and private notes out of it.
3. In `ayr.json`, set `"action": "read"` and a category such as `"categories": ["story"]`. Name the chapters in `chapters`, so that people can begin
   at one. Name `saves` in `uses` when readers should find their place again ([saves](game-services.md#saves)).
4. For a free excerpt, add one to [`previews`](gamelets.md) with the chapter where the whole story goes on.
5. Try each branch in the private preview, then [publish](publishing.md). A story for sale has to keep what people pay for out of the free
   excerpts: see [paid release checks](paid-artifacts.md).
