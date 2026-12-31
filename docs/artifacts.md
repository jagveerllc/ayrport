---
title: Files and projects
description: "What a title is made of, how Studio keeps its project, and how a version comes from it."
---

A title is one thing with one address, and each of its versions is one `.ayr` file of the [Ayrport format](https://ayrport.org/format/). The same file can
have text, sound, film, pictures and interactive scenes together. It plays in Ayrport, and just as well anywhere else that plays the format.

A version comes from a file that you [upload](publishing.md) or from a [project in Studio](native-studio.md), which Ayrport packs for you. [API v1](artifact-api.md)
is for programs.

## Access and storage

What the file says is the title's page: the name, the description, the credits, the license, the notes and the controls. Ayrport shows it as the maker's
statement. What people may do is Ayrport's part and never comes from a file: who can open the title, its labels, its price and whether it can be downloaded.
`uses` and `requires` in the file say what the title was made for. Naming a service there turns nothing on that the host hasn't, and grants nothing.

The start button has the verb of the file's `action`, such as Play, Read or Listen. The `categories` are what people browse by.

## What the version is

These are the types that Ayrport has rules for:

| Type | Categories | Actions |
| --- | --- | --- |
| Game | `game` | `play`, `explore` |
| Story | `story`, `book`, `fiction` | `read`, `explore` |
| Poem | `poem`, `poetry` | `read`, `explore` |
| Picture | `graphic`, `gallery`, `image`, `illustration` | `view`, `explore` |
| Music | `music`, `track`, `audio`, `song` | `listen`, `explore` |

Name one type, with any other categories next to it. A version that names two types, none, or a film has no type. That is
fine for a free title. Only a version with a type can [be sold](creator-marketplace.md).

## Editing and recovering a project

A project is a private set of files: text that you edit in Studio, and pictures, sound and films that you add. `ayr.json` is one of them. Ayrport adds
to it only what a machine knows, which is the `id`, the format's version and the list of files. Without a cover the title gets a plain one in its `color`.

Text and the project's own data share a limit of 2 MiB. A project has at most 1,000 files of up to 64 MiB. You can save it before it works.

Editors of a workspace share the draft. When somebody else saved in the meantime, Studio shows what differs before anything is replaced. A version made
in Studio keeps its project: **Restore source** in **History** makes a new draft of it, and the published version stays as it is. A version that was uploaded has only
its file.

**Download source** gives you the project as a ZIP, which **Import source** reads again. It is for editing. What plays is the version's `.ayr` file, which
**Download** under **Versions** gives you.

## Testing a draft

**Test** plays the saved draft at an address of its own, which only you can open and which ends after 15 minutes. It follows the rules of a published title: the same
network, the same rights, the same player. It keeps nothing, so the work runs as in a player without saves, scores or rooms. To try those, save a version
and open its [private preview](publishing.md#4-try-the-private-preview).

**Save version** makes a version of exactly the files that you tested. When the draft changed since, test again.

## Building Web and Godot projects

A Web or Godot project has a private source and a `dist` folder that is generated from it. A version has what is in `dist`, `ayr.json`, and the files that
`ayr.json` names: the cover, the text of a license, a transcript, and the `files` of a [preview](gamelets.md). Changing the source empties `dist`, so
build again before you test. **Build** needs a [builder](../deploy/artifact-builds/README.md) that your host has set up. Without one, download the source,
export the `.ayr` file on your computer and upload it.

## A short captioned film

Add a video (prefer WebM), a `.vtt` file with captions and a poster picture to a project. Select the video in **Files & code**, choose the captions and the
poster, and insert it into `index.html`. The browser's own controls play, pause, mute and seek. In `ayr.json`, use `"action": "watch"` and
`"categories": ["film"]`, and name `captions` in `accessibility.features`.

```text
WEBVTT

00:00:00.000 --> 00:00:03.500
A bell rings in the fog.
```

Test it, also by seeking across the edges of the captions. Ayrport doesn't convert films, so try the browsers that you support.
