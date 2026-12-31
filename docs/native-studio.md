---
title: Create in Ayrport Studio
description: "Write a title in the browser, see it play, check it, and publish it, all on one page."
---

In Studio, each title has one page. **Make** has its files beside how they play. **Check** says what is still missing. **Publish** has everything people read about it, who
can open it, and its versions. What you write is an [`.ayr` file](artifacts.md), unpacked, so you can take it out and open it again anywhere that knows the format.

## From an empty page to published

1. Sign in and open **Studio**. Choose a workspace where you can edit titles and publish.
2. Under **From a template**, write the title and choose what it starts as: a blank page, a poem, pictures, music or speech, a story, a game or an app. Then **Create draft**.
   Everything in it can be changed.
3. **Make** opens. Change a file on the left, and the preview on the right starts again with it. Everything saves itself: the line below the title says **Saved**.
4. Open **Check**. Each point leads to where you put it right: a field to fill in, or a file.
5. Open **Publish**. Write what it is about, choose a cover, or have Studio write the title on a color, and say who made it. Choose who can open it. When that is everybody, say whom it is for: everyone, or adults.
   Then choose **Publish**.

**Save as a version** instead of **Publish** keeps a version that nobody else gets yet. You can [try it in private](publishing.md#4-try-the-private-preview), with saves and
scores, and publish it later.

To change a title that is live, change its files and publish again. People keep the version that they have until then.

If **Make** isn't there, your host has not [turned Studio on](configuration.md#game-projects), or your [role](workspaces.md#roles) can't edit. You can still upload a
finished `.ayr` file where the host takes new titles.

## Start from what you have

**From files** opens what you made elsewhere, to go on with it here:

- **Open a file** takes an `.ayr` file, with the [source](#source) that is in it.
- **Open a folder** takes an unpacked work, a folder with a web page, a Godot project, or a web project in TypeScript. What isn't for a work stays out: hidden files, the
  folders of tools, keys and passwords. Studio says what it left out.

Both are also under **Make**, where they take the place of the draft. Studio asks before it does that.

The next version of a title that you have is opened there, under **Make** of that title, not on the first page: from that Studio makes a new title. If you publish one with the ID
of another title, Studio leads you to that one.

**Upload a finished file** makes a version of an `.ayr` file as it is, without a draft. The file can be larger than what Studio can edit.

## Files

Add pictures, sounds and films with **Add files**, or drop them on the list. They go beside the file that is open. Name each in the page by its path, such as
`pictures/coast.png`. When you rename or delete a file, `ayr.json` follows by itself. Your own pages and scripts don't.

Everything in the draft goes into the version, so keep notes and anything that you can't share out of it, or in `source/`, which people never get from Ayrport.
A file that looks like it has a password or a key in it stops **Check** until you take that out or say that it is no secret. Your browser remembers that you said so.

Pictures, sounds and films often have more in them than they show: the place where a photo was taken, a name, the serial number of a camera, or a folder on your computer.
Everybody who gets the file can read that. **Check** names each file that has such details, and **Take it out** removes them. How it looks and sounds stays the same. You can also
leave them in: they don't stop you from publishing.

The forms under **Publish** write `ayr.json` for you: title, description, cover, language and translations, makers, license, what it was made from, content notes, how it is
played, and who can use it. For each picture you can say what is on it, and whose it is. What the forms don't have you can write in `ayr.json` yourself. They leave it alone.

## Source

A Godot project, or a web project in TypeScript, has to be built before it plays. Its source is in `source/`, and what plays is made from that with **Build**. Change the
source and build again: Studio says when what plays is older than its source. This needs [builders](configuration.md#game-projects) that your host has set up. Without them, build it on your computer and open
the `.ayr` file here.

A version keeps its source, for the editors of your workspace. Nobody gets it with the title, and a download for others has none. **Download** under **Make** asks whether the source goes along,
because whoever has that file can read it.

## Ask the Assistant

Where the installation has an AI model and your plan has AI, **Make** has an **Assistant**. Select a passage in a file,
choose **Ask the Assistant** and say what should change. Before you ask, the page shows the text that you selected. The model reads
that text and your request, and nothing else. A whole-file selection sends the whole file. Take private or sensitive material out first.

What it uses counts as [usage](workspaces.md#ai-usage). You can choose the model where the installation offers
several. A request that fails costs nothing.

Read the comparison before **Apply to shared draft**. Discarding it leaves the draft unchanged. **Undo changes** saves the
files from before again. The preview starts again with what you applied.

Optional image, instrumental audio and synthetic voice jobs have separate disclosures and rights
checks. For narration, use one exact line from a saved `.txt` or `.md` file. Review the result
before inserting it. What a model made is marked so in the file. See [optional media](artifact-api.md#optional-media).
[External assistants](agents.md) have their own workspace permissions.

## Working together, and going back

The editors of a workspace share one draft. If somebody else saved it or made a version since you opened it, Studio stops saving yours and says so. **Compare** shows which
files differ, and you choose: **Take the newer one**, or **Keep mine for everybody**.

Under **Versions**, **Open in Make** puts the files of a version in the place of the draft. What people have stays as it is until you publish. **Download** gives you the version's
`.ayr` file with everything that is in it.

## Make your own

A community remix starts from somebody else's project. Only an explicit
offer for a version can authorize a copy. Check the credit and terms before
accepting. Copies keep attribution and remain free. See [community remixes](configuration.md#community-remixes).

## Troubleshooting

- **The preview says that something is missing.** Open **Check**, which has the whole list.
- **The preview stopped.** It ends after 15 minutes. Choose **Restart**.
- **The preview waits for you.** The work didn't answer when it played there last, mostly because of a loop that never ends. In Firefox and Safari such a loop stops the whole page: close it, open the
  title again, repair the file and choose **Start it**.
- **A file can't be opened because of a name in it.** Names such as `secrets.txt` or `server.key` are for passwords and keys, and
  [no title can have them](publishing.md#package-private-file). Rename the file on your computer if it is something else.
- **A build fails.** The page says what the builder found. Put it right in `source/` and build again. Only [so much can be built](artifacts.md#building-web-and-godot-projects) at a time.
- **A version isn't made.** The page says why, and what people have stays as it is. [Reasons for a refused file](publishing.md#if-the-upload-fails).

Programs can do the same with [the API](artifact-api.md).
