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

Or start with a sentence and let [an AI model](#make-it-with-an-ai-model) write the first version, where your host has one.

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

## Make it with an AI model

Where the installation has an AI model and your plan has AI, you can say in your own words what you want. What it uses counts as
[usage](workspaces.md#ai-usage). Each button says before you press it what that will cost, and the page says what it can cost at most.

**From an idea.** Under **From an idea**, say what you want to make. First you get a plan: what it is, what one does, how it looks and how it ends, often with one
question. Answer it, say what should be different, or change the plan yourself. It is a file, `source/plan.md`. **Make it** then writes the first version, usually in one to
four minutes. You can close the page meanwhile: the result waits for you.

**Changes.** Under **Make**, choose **Ask** and say what should change. To ask about a certain place, open the file, select the lines and choose **Ask about this**. A question
gets an answer without a change.

**What you get** is in your files as soon as it is ready, and the preview starts again with it. Under each request you read what the model did, which lines changed and what
it cost. Before you get a first version or a change, it is played on a wide screen and on a phone where your host has [builders](configuration.md#ai-in-studio), and the model
repairs what went wrong, at most twice. What is still wrong then is there in words, with **Repair it**. Without builders it is only checked as a file. The way that the test takes
through the work is in `source/route.json`. Works that have to be [built](#source) aren't played: build them, and look.

**Undo** takes a change out again, also an older one, and leaves what you and others wrote since. **Bring it back** puts it in again. When the same lines have changed twice, you say which
of the two stays. The last 50 requests of a title are kept with it, for the editors of your workspace, and go when it is deleted.

- **A request that fails costs nothing**, also when the model had answered already and something broke after that. When you **Stop** one, you pay only for what the model had answered by then, and not for the answer that it was still writing. A picture or a recording that you stop costs nothing, and nobody keeps it.
- **The model can't publish, set a price or delete a title.** It never changes the license of the work, whom it is for or its version. That is yours to say. Who made it changes only when you say so.
- **What it wrote is marked** in `ayr.json`, file by file, as the format asks, and so is code that is built from it. For the source, `source/source.json` says it. The mark stays when you edit
  the file, and goes when you undo everything that the model wrote in it. Whoever has the file can read it there.
- **It reads** your request, your last requests, and the text files of the draft. In a large work it reads the names and first words of all of them, and then the files that it needs. A file that
  looks as if it had a key or a password in it stays out, and a plan that does has to be changed first, but that check can't find every secret. Don't write private things into your request or your files.
- **Look before you publish.** A work can play to its end and still say something wrong. Play it, and read what people will read.

It doesn't help with a title for adults only, with one that is hidden, or with a [remix](#make-your-own).

### Pictures and voices

Where your host offers them, **Ask** also has **Picture** and **Voice**. They count as the same usage, and their buttons say what they cost too.

**A picture.** Say what it shows, and choose wide, tall, portrait or square. The first one can come in three styles, and you choose the one that fits. Later pictures go with
the last one, so that a person or a place stays the same in all of them. You can choose other pictures of the work that it should go with, or none. Under **What to draw** you can also choose one
that is there, also your own, and say what should be different in it. **Without a background** is for a figure that stands on something else.

**A voice.** Write or paste up to 2,000 characters, choose one of 30 invented voices, and say how it speaks if you like: "slowly, like a bedtime story". Nobody's real voice
can be imitated. The words come along as a text file, for people who can't hear them.

**Look first.** What the model made isn't in your work until you choose **Use this picture** or **Use this recording**. Then it is a file of the
work like any other, with a description for people who can't see it. Read that, because the model wrote it. **Say where it goes** opens **Ask** for the change that puts it on a page. A picture can also become the cover.
**Undo** takes it out again, or puts the picture back that it had taken the place of, with what you had written about that one.

- **What you don't use goes after seven days.** Until then it counts as storage of your workspace, like your other files.
- **It is marked as made by AI**, or as partly so when it is your own picture that was changed. `ayr.json` says it, and so does
  [the title's page](playing.md#play-games) beside the license. A file that you bring gets no mark, also in the place of one that AI made. You can say how it was made under **Publish**.
- **Your request goes to the AI provider**, with the title, the description and the plan of the work, unless one looks as if it had a key or a password in it, and with the pictures that you change or that the new one goes with. Send no picture of somebody who doesn't want that.
- **Not everything is drawn or read.** Nothing that isn't fit for everybody, nobody famous, and no recording that could deceive somebody. A picture that shows something else than you asked for is thrown away too. None of that costs anything.
- **Only your request says what a picture shows.** The plan is there for its look. Words are in it only when you ask for them, such as "with the title in big letters".

[Assistants that you connect](agents.md) have their own workspace permissions.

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
- **The preview waits for you.** The work didn't answer when it played there last, or in the test of what the model wrote, mostly because of a loop that never ends. In Firefox
  and Safari such a loop stops the whole page: close it, open the title again, repair the file and choose **Start it**.
- **A file can't be opened because of a name in it.** Names such as `secrets.txt` or `server.key` are for passwords and keys, and
  [no title can have them](publishing.md#package-private-file). Rename the file on your computer if it is something else.
- **A build fails.** The page says what the builder found. Put it right in `source/` and build again. Only [so much can be built](artifacts.md#building-web-and-godot-projects) at a time.
- **A version isn't made.** The page says why, and what people have stays as it is. [Reasons for a refused file](publishing.md#if-the-upload-fails).

Programs can do the same with [the API](artifact-api.md).
