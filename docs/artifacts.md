---
title: Files and projects
description: "What a title is made of, what a draft in Studio can have, and how a version comes from it."
---

A title is one thing with one address, and each of its versions is one `.ayr` file of the [Ayrport format](https://ayrport.org/format/). The same file can
have text, sound, film, pictures and interactive scenes together. It plays in Ayrport, and just as well anywhere else that plays the format.

A version comes from a file that you [upload](publishing.md) or from a [draft in Studio](native-studio.md), which is such a file, unpacked. [API v1](artifact-api.md)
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

A draft in Studio is an `.ayr` file, unpacked: `ayr.json`, the files of the work, and what it was made from in `source/`. Each has the name that it has in the file. Studio
packs it in your browser, with the packer of the format's command, so a version is exactly what you wrote. The packer adds only what a machine knows: the list of files with
their sizes and checksums. Studio writes the `id`, which is the same in every version of a title.

All texts together, with the list of files, can have 2 MiB. Text that doesn't fit when you open a file is kept as it is and plays the same, but can't be edited in Studio. A draft can have 1,000 files of up to 64 MiB each. For
more, [upload the finished file](publishing.md). You can save a draft before it works.

When somebody else saved in the meantime, Studio shows what differs before anything is replaced ([working together](native-studio.md#working-together-and-going-back)).

Every version within these limits can be opened in Studio again, wherever it was made. It needs no other file: the `.ayr` file has everything, with its source if there is one.

## Testing a draft

The preview under **Make** plays the saved draft at an address of its own, which only you can open and which ends after 15 minutes. It follows the rules of a published title: the same
network, the same rights, the same player. It keeps nothing, so the work runs as in a player without saves, scores or rooms. To try those, save a version
and open its [private preview](publishing.md#4-try-the-private-preview).

## Building Web and Godot projects

Such a project has its source in `source/`, with a list in `source/source.json` whose `kind` is `godot` or `ayrport.org:vite`. **Build** sends the source to a
[builder](../deploy/artifact-builds/README.md) that your host has set up, and puts what comes back in the place of what the last build made. A Godot project is exported by the
[format's add-on](engines.md), as on your computer, and so gets its `ayr.json` completed. Without a builder, build the project on your computer and open the `.ayr` file in Studio.

A web project starts at its `index.html`. It can be as `npm create vite` makes it: `/src/main.ts` is in the project's folder, and what is in `public/` goes along as it is. Imports name files of the
project only, because no packages are installed: put a library that you use among your files. The project's own settings for Vite and TypeScript aren't used, so Studio leaves them out when you open the folder.

A build that takes longer than 90 seconds, or 150 for Godot, is stopped. You can have one build at a time and 20 minutes of building at once, which come back over an hour.

## A short captioned film

Add a video (prefer WebM), a `.vtt` file with captions and a poster picture to a project. Select the video under **Make**, choose the captions and the
poster, and add it to `index.html`. The browser's own controls play, pause, mute and seek. In `ayr.json`, use `"action": "watch"` and
`"categories": ["film"]`, and name `captions` in `accessibility.features`.

```text
WEBVTT

00:00:00.000 --> 00:00:03.500
A bell rings in the fog.
```

Test it, also by seeking across the edges of the captions. Ayrport doesn't convert films, so try the browsers that you support.
