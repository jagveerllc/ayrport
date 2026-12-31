---
title: Create in Ayrport Studio
description: "Edit a private project, add assets, test it, review changes and publish a verified version."
---

Studio keeps an editable project in your workspace. A version is one `.ayr` file that Ayrport makes of
that project. The same title can combine text, animation, images, sound, video and interaction.
A visitor follows one link. Its [contents list](artifacts.md), `ayr.json`, says what it is.

## Create and return

1. Sign in and open **Studio**. Choose a workspace where you can edit titles and publish.
2. Choose **Start blank**, enter the title and select **Create draft**.
3. In **Files & code**, change the greeting in `index.html`, and in `ayr.json` the description, the credits and who it is for (`content`).
   Choose **Save draft** and wait for **Saved**.
4. Choose **Test**. Check the result, including input and sound. The [private test](artifacts.md#testing-a-draft) follows the rules of a published title and
   keeps nothing. Start a fresh one after changing a file.
5. Select **Save version**, review the files and confirm that you checked playback. Ayrport makes the `.ayr` file and checks it.
   Use **Manage** to check the listing, audience and [public previews](gamelets.md) before
   [publishing](publishing.md). Saving a version alone does not publish the title.

Other starting points on the creation form are **My idea** and **Upload a file**. The idea
note stays in this tab until you refresh or leave the editor. Keep a separate copy if
you need it later. **Use idea in Assistant** can populate a request before review.
**Upload a file** takes an [`.ayr` file](publishing.md#2-make-the-file) that you made with other tools. Templates for games, stories, poems, galleries and music come with the
[format's command](https://ayrport.org/docs/).

If the editor is unavailable, check [host setup](configuration.md#game-projects) and your
[role](workspaces.md#roles). You can also upload a finished `.ayr` file when the host supports publishing.

## Files and assets

Start with relative paths such as `assets/coast.png`. Add the asset, reference that exact path from
the HTML and include a useful alternative for non-text content. For a video, add captions and a
poster, then [test it](artifacts.md#a-short-captioned-film). Keep a fallback
for keyboard navigation and reduced motion. Let the visitor start sound.

Static projects ship **every file** in the project. Keep private notes, credentials, build caches
and source material you cannot redistribute outside it. Web and Godot recipes ship the contents
of `dist/`, `ayr.json` and the files that it names, such as the cover. Editing their source clears the generated output. Read about [building and exporting](artifacts.md#building-web-and-godot-projects)
before relying on a managed builder.

## Ask the Assistant

Where the installation has an AI model and your plan has AI, Studio has an **Assistant**. Select a passage in **Files & code**,
choose **Ask the Assistant** and say what should change. Before you ask, the page shows the text that you selected. The model reads
that text and your request, and nothing else. A whole-file selection sends the whole file. Take private or sensitive material out first.

What it uses counts as [usage](workspaces.md#ai-usage). You can choose the model where the installation offers
several. A request that fails costs nothing.

Read the comparison before **Apply to shared draft**. Discarding it leaves the shared source unchanged. **Undo changes** saves the
source from before as another draft revision. Run **Test** again to look at the result.

Optional image, instrumental audio and synthetic voice jobs have separate disclosures and rights
checks. For narration, use one exact line from a saved `.txt` or `.md` file. Review the result
before inserting it. See [optional media](artifact-api.md#optional-media).
[External assistants](agents.md) have their own workspace permissions.

## History and recovery

Your draft is shared with other editors. If the draft or release counter changes, compare with the
latest revision before saving. In **History**, choose **Restore source** on a retained Studio version
and confirm **Replace draft**. The public version stays unchanged. Keep an independent download of
the editable source. A version that was uploaded has only its file. See
[project files and limits](artifacts.md#editing-and-recovering-a-project).

## Make your own

A community remix starts from somebody else's project. Only an explicit
offer for the eligible source release can authorize a copy. Check the credit and terms before
accepting. Copies keep attribution and remain free. See [community remixes](configuration.md#community-remixes).

## Troubleshooting

If a test expires, start a new one. If a managed build is unavailable, export locally and upload
the `.ayr` file through Manage. A failed upload leaves the public version unchanged.
See [upload errors](publishing.md#if-the-upload-fails) and [the API contract](contracts.md#drafts).
