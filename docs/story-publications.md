---
title: Publish a branching story
description: "Package illustrated scenes, narration and a free excerpt in one web release."
---

1. In [Studio](native-studio.md), open **Examples** and select **The Paper Lighthouse**.
   Keep a copy of the current source before replacing the draft.
2. Write each scene in the page or local data files and link choices to known sections.
   Provide keyboard navigation, legible text at phone widths and a transcript for speech.
   Use local files for illustrations and narration. Keep private notes outside a static project.
3. Set `"action":"read"` and a category such as `"categories":["story"]` in the
   [schema 3 declaration](../spec/artifacts/release.schema.json). Declare named routes for
   continuation from an excerpt. Unknown route values should return to the beginning.
4. Put only the public excerpt and its dependencies in `previews/first-steps/`, starting with
   `index.html`. Follow the [working declaration and handoff](artifacts.md#explore-and-the-full-title).
   Use the [optional progress SDK](game-services.md#autosave) if the reader should remember a place.
5. Test each branch, approve a version, then [publish](publishing.md) the title and review the
   exact [preview revision](gamelets.md). Paid stories must preserve protected content and a
   destination outside the free previews. See [paid release checks](paid-artifacts.md).

The website implements the reader and scene behavior. No story-specific runtime or upload switch is required.
