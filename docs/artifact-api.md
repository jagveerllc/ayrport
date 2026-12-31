---
title: API for projects and versions
description: "Work on a title's project, test a draft, upload a version, and choose which version people get."
---

This is for programs that do what Studio does. `GET /api/artifacts/v1` tells a program what this Ayrport can do, without signing in: `file` is the media type that an
upload has, `studio` says whether projects can be edited here, `managedBuilds` whether Web and Godot projects can be compiled, and `operations` has the addresses below
with places for the workspace and the title. It is about the installation. Each request still checks the person, the workspace, the title and the limits.

A version is always one [`.ayr` file](artifacts.md) that somebody sent. A project is such a file, unpacked: who edits it packs it and sends the file, as Studio does in the browser.

## Send a file

A script with an [API key](contracts.md#api-keys) can do all of this. The format's command does it for you with [`ayrport publish`](publishing.md#upload-from-your-computer-or-a-build-pipeline).

| Step | Request | |
| --- | --- | --- |
| Upload | `POST upload` | The file as the body. The `id` in it says which title it belongs to. With `?work=` it has to be that title |
| Upload in parts | `POST parts`, then `POST complete` | Where a proxy limits the size of a request ([how](publishing.md#upload-a-file-in-parts)) |
| Wait | `GET upload/{id}` | Until `status` is `Ready` or `Failed`. [Reasons](contracts.md#upload-failure-reasons) |
| Look at it | `GET review` | The title's versions, the newest first |
| Use it | `PUT activate` | `{releaseId, stateToken}`. The `stateToken` is in the answer to `GET metadata` |

An upload can be repeated: the same file is the same version. It never changes what people get. Whether a title is live is [another question](contracts.md#publication).

## Work on a project

These are for a person who signed in. A key or a connected assistant gets 404. An assistant that may see projects has [tools of its own](agents.md#private-studio-projects).

| Step | Request | |
| --- | --- | --- |
| Read | `GET draft` | The saved draft. The header `X-Ayrport-Release-Revision` counts the title's versions. 204 when there is no draft |
| Ask what is missing | `POST draft/files` | `{files}`, the SHA-256 of each binary file. Answers `{missing}`: only these have to be sent. The rest is in the draft, in a version of the title, or approved for all titles |
| Add a file | `PUT draft/files/{sha256}` | A picture, a sound or another binary file, before a draft names it |
| Save | `PUT draft` | `{content, revision, releaseId, files}`, with the `revision` that you read, and the header `If-Ayrport-Release-Revision` |
| Build | `POST compile` | `{revision, releaseRevision}`. For a Web or Godot project where the installation has a [builder](../deploy/artifact-builds/README.md). Answers a ZIP with the files that it made, for the draft |
| Test | `POST test` | [Below](#private-tests) |
| Make a version | `POST upload?work=…&draft={revision}` | The `.ayr` file that you packed from the draft. `ayrport pack` makes it, and so does the package `@jagveerllc/ayrport-file` |
| Get a file back | `POST download` | The address of the version's `.ayr` file, with its source. Its files are the project |

`content` is the project. [Drafts](contracts.md#drafts) has its form, the limits and the problems.

A 409 `draft-conflict` means that somebody else saved, or made a version, since you read the draft. Read it again and compare, and never save over it by itself. When an
answer got lost, look at the draft or the list of versions first. After a 429, wait for as long as `Retry-After` says.

## Private tests

`POST test` with `{revision, releaseRevision}` opens the saved draft at an address of its own, for the person who asked and for 15 minutes. The answer is that of [every
start](contracts.md#start-a-title), without a `releaseId`: lead the frame to `address`, which works once.

The draft follows the rules of a published title: the same network, the same headers, the same rights. It keeps nothing, so `canSave` is false, and there are no scores,
achievements or rooms. Saving the draft, a new version and `DELETE test/{launchId}` end it at once.

A project that isn't ready answers 400: it needs an `ayr.json` and the file that it starts with, and a Web or Godot project has to be built first. What the format doesn't
allow in it is named in the answer.

## Check what is stored

`psql -X -f tools/artifacts/check-catalog.sql` checks in one transaction that only reads that every title and version in the database is whole, and prints counts and
fingerprints. When something isn't, it names what and ends with an error.

To check the files too, and the `.ayr` file of every version, restore the database and the objects of the same moment to a machine without a network, the objects into a folder. This compares the length and
the SHA-256 of every file of every version. Its input lists what your titles are made of, so keep it private. On a new installation without versions, add `--allow-empty`.

```bash
set -o pipefail
psql -X -q -v ON_ERROR_STOP=1 -f tools/artifacts/release-files.sql |
  python3 -I tools/artifacts/verify-storage.py /path/to/storage
```

It doesn't say whether a file that nobody needs was deleted, nor whether drafts, purchases and payments came back. [Operating a host](operations.md#offline-recovery-exercise)
has the whole exercise.

## Ask the AI model

Studio's requests to the installation's own [AI model](configuration.md#ai-in-studio) are under `/api/workspaces/{workspaceId}/works/{workId}/draft/asks`, for people in the app who may edit
the title. A project of an assistant that a person connected changes with [tools of its own](agents.md).

| Request | Answer |
| --- | --- |
| `GET` | `{enabled, plays, plan, make, change, asks}`. `enabled` is false without a model, and for a title that is hidden, for adults only or began as a copy of somebody else's. `plays` says whether results are played. `plan`, `make` and `change` have a `{model, about, most}` for each model: what one more of these usually costs, and never more than, in US dollars. `asks` has the last 50, the oldest first |
| `POST` | 202 with the ask. It goes on after the answer, also when the page is closed |
| `GET /{askId}` | `{ask, costUsd, changes: [{path, before, after}]}`. The changes come with one that is ready. Null: there was no such file, or there is none any more |
| `PUT /{askId}/outcome` `{outcome}` | 204. `Kept` when its change is in the saved draft, `Undone` when it isn't |
| `DELETE /{askId}` | 204. Stops one that is under way. What the model has answered by then is charged, and not the answer that it was still writing |

```json
{
  "kind": "Change",
  "brief": "Describe the sunrise in the opening line.",
  "revision": "54115381-4077-4c57-aba7-f328d9e11c69",
  "releaseRevision": "1",
  "open": { "path": "index.html", "from": 12, "to": 14 },
  "model": null
}
```

- `kind` is `Plan` (an idea, or what should be different in a plan), `Make` (the first version, from `source/plan.md`; `brief` may be empty) or `Change`.
- `brief` has up to 4,000 characters, without keys or passwords.
- `revision` and `releaseRevision` are of the saved draft that the person sees. After another change they answer 409 `draft-conflict`.
- `open` is the file that the person has open, with the lines that are selected in it, if any. `point` can say where on the screen they point: `{screen, x, y}`, with `wide` or `phone` and percent.
- `model` is the ID of a model that people can choose (`settings.ai.models` of `GET /api/config`), or null for the default.

An ask has `id`, `kind`, `state` (`Working`, `Ready` or `Failed`), `step` while it works (`Writing`, `Playing` or `Repairing`), `brief`, `model`, `note` (what the model says, or why it failed),
`code` when it failed, `question` with a plan, `files` with the number of lines that each gained and lost, `test`, `units`, `outcome`, `createdAt` and `endedAt`. `test` has for each screen
whether the work started and how it ended, the `errors` that are left, and how many `repairs` there were. `units` is what it costs. While it works, that is what stopping it now would cost.

**The server never changes the draft.** The page takes the change of a ready ask into the files as they are by then, [saves the draft](#work-on-a-project) as usual, and says `Kept`. What
people wrote meanwhile isn't lost that way. One title has one ask at a time, and a person three in all their titles.

A person can ask 8 times a minute. Ayrport keeps the asks with the title until it is deleted, and logs neither the request nor the answer. An ask costs the workspace the
[usage](workspaces.md#ai-usage) that the model reports for all its answers, charged once, when the result is stored. One that fails costs nothing. [Problems](contracts.md#ai-in-studio) has the errors.

## Optional media

`GET /api/workspaces/{workspaceId}/works/{workId}/media-jobs` lists what the operator offers for making single pictures, instrumental music and spoken narration. The
maker agrees to the rights and to the offer for each job. A voice reads exactly one line that isn't empty from a saved Markdown or text file, with a voice and a language
from the offer. Changing that line ends the job. A result can be accepted only with a receipt that says it is safe and licensed, and after it was checked. Then it can be added
to the draft. Publishing stays a step of its own.

[Private media](configuration.md#private-media) says what an operator sets up, and [charge reconciliation](media-reconciliation.md) what to do about receipts
that are missing.
