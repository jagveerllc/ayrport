# Changelog

## 0.60.0 (2027-01-02)

A title is one web page now, with text, pictures, sound, video and play in any mix. Before, a game, a story, a poem, graphics and music were five kinds of
title with an editor, an address and rules each.

**Titles from before this version can't be opened, and nothing converts them.** An installation starts over with a new database and empty storage:
[Upgrade to 0.60.0](docs/self-hosting.md#upgrade-to-0600) has the steps.

- **One open format.** Every version is an [`.ayr` file](docs/artifacts.md) of the Ayrport format, version 1.0, which plays in any player of the format, also offline. Its `ayr.json` says
  what people do with it (play, read, watch, listen or view), its categories, its chapters and its previews, and the title, cover and description come from there too. The
  catalog has one list with these categories. The addresses of the old lists lead to their category.
- **One Studio, on one page.** A draft is an `.ayr` file, unpacked. [Studio](docs/native-studio.md) opens one, a folder or a template, shows how it plays while you write, saves by itself,
  says what is still missing, and publishes. Forms write what people read about a title: makers, license, languages, credits, descriptions of pictures and content notes.
  Any version can be opened again, and downloaded as a file. The packer is the one of the format's command, in the browser. With
  [builders](docs/artifacts.md#building-web-and-godot-projects) of the operator's, Studio also builds web projects, and Godot projects with the format's add-on.
- **A large version opens in Studio in the time that it takes to download.** Studio sends only files that the server doesn't have, and a draft's preview takes an engine from the
  [shared libraries](docs/configuration.md#shared-libraries), as a published game does.
- **Studio finds private details in pictures, sounds and films**, such as the place where a photo was taken, and takes them out when you ask for it.
- **Studio asks whom a title is for** when it becomes public and its file doesn't say.
- **Previews instead of samples and gamelets.** A version has up to fifty [free previews](docs/gamelets.md): a challenge to win, the beginning of a story, a clip or a
  view. They are entries in the file and need no files of their own. Explore has them while the title is public, and Studio has a switch for each. In Studio they
  can be tried in every version, also before it is live. A preview of a title for sale names the only files that it can load.
- **Titles play by the format's rules for players.** The player page and Explore use the format's own library for what a title and its player say to each other, so a title behaves here
  as it does in any other player. [What a title can ask for](docs/game-services.md): saves, settings, scores, achievements, the person's name and, as an addition of
  Ayrport's, rooms. A visitor has them too, in this browser, and takes everything along when they sign in. Nothing of a title runs before its frame is let in to its own address.
- **A start needs no cookies**, so titles also play in browsers that refuse them in a frame of another site. For production, give games a
  [domain of their own](docs/self-hosting.md#game-delivery) with nothing else on it: a start takes
  all cookies there away. Every start uses the host `start.<root domain>` too, which the wildcard record has.
- **A title's page shows what its maker says**: credits, license, languages, how it is played, accessibility and content notes, all from the file and marked as the
  maker's words. Chapters open where they begin. If the browser or the player lacks what a title needs, Ayrport says so before the start.
- **Addresses name the maker and the title**: `/u/{maker}/{title}`. `/artifacts/{id}` leads there.
- **After a lost challenge in Explore you can try again.** The next card came by itself before, also after a loss.
- **Titles and lists open sooner, above all on a slow connection.** A page asks for all parts of the app at once. Lists load only the covers near the screen, in a
  [square size of their own](docs/media.md#renditions), and nothing jumps while they do. The engine that most games share is loaded ahead only when a page is done and nothing
  else is arriving, and it makes way for a title that doesn't need it. A preview in Explore is given up only when nothing more of it arrives for 90 seconds. In Chrome, a
  title draws on while it loads and while it saves for the last time: the bar moves, and a title that saves with its next pictures doesn't lose its progress.
- **Makers can offer their file for download**, with a switch in Studio that is off at first. Titles for sale can't be downloaded.
- **A title gets a person's name only with a yes for this title.** Ayrport asks before the start, on its own page. The switch for all titles at once is gone, and Settings has a
  button that takes every yes back.
- **In Explore, a swipe or key on the preview belongs to the preview.** The buttons, **Page Down** and a swipe on what is below it go on. A win in a preview unlocks no achievement any more.
- **Titles work with a keyboard and a screen reader.** Shift+Tab leads out of a title, and one that keeps every key can be left through another tab: it pauses, with **Resume** in
  front. In Explore the buttons come before the preview. Texts from a file say which language they are in, and a title is told whether the person prefers light or dark
  ([Playing and reading](docs/playing.md#play-games)).
- **Fields to fill in have an edge that one can see**, on the dark and the light theme.
- **Paid titles** follow the category of the version. The [checks of what stays free](docs/paid-artifacts.md) look at every file that a preview gives away.
- **Assistants** save any title with `ayrport_save_artifact`, and read and change Studio's projects with tools that need the new permission `ayrport.project`. Connect
  again to give it.
- **From an idea to a work, with an AI model**, where the installation has [one](docs/configuration.md#ai-in-studio): say what you have in mind, read and edit the plan, and get a first
  version in files that are yours. Then [ask for changes](docs/native-studio.md#make-it-with-an-ai-model) in your own words. With [builders](deploy/artifact-builds/README.md), Studio plays each result on a
  computer and a phone and repairs it before you get it. You see what changed, line by line, and can undo it and bring it back. The price is on the button, a request
  that fails costs nothing, and workspaces pay from the usage that they have already. It never publishes, sets a price or deletes a title. It is off
  by default. The suggestions of 0.58.0, with a service, a price and a list of workspaces of their own, are gone.
- **Pictures and voices from an AI model**, where the installation has [models for them](docs/configuration.md#ai-in-studio): in one of three styles, going with the pictures that are there, or as a
  change of one, and with one of 30 invented voices. You [look at each](docs/native-studio.md#pictures-and-voices) before it goes into the work. They are paid from the same usage. The media jobs
  with a daily budget of the operator's are gone, and so are their settings.
- **A title's page says which files AI made**, wholly or in part, and whose single files are when they are somebody else's, beside the license and from the file.
- **A refused file** says which rule of the format it breaks, and where. Keys, passwords, databases and source maps have [a reason of their own](docs/publishing.md#package-private-file).
- **An upload whose plan ended meanwhile** [says so](docs/publishing.md#publishing-ended). The cleanup of old versions keeps the newest version of a title that has none in use.
- **"Game" is "work" in the API, the settings and the database**, because it can be anything. `/api/games…` is `/api/works…`, also under a workspace,
  `gameId` is `workId`, and `…/gamelets` is `…/previews`. `GET /api/works` is the catalog, and `GET /api/makers/{maker}/works` what one maker shows. Problem codes
  follow, such as [`work-conflict`](docs/workspaces.md#problems) and [`work-retired`](docs/publishing.md#work-retired), and so do `GameDelivery` (`WorkDelivery`), the
  chart's `gameContent` (`workContent`), `Retention:HiddenGamesDays` (`HiddenWorksDays`), and the events `work_started` and `preview_completed` for analytics. The
  limits `games` and `published_games` of a plan keep their names. What people read says game, story or song, as before.
- **The format's command publishes.** `ayrport publish` checks a file, sends it with an API key and makes it the version that people get, from a computer or
  [a pipeline](docs/publishing.md#upload-from-your-computer-or-a-build-pipeline). The same command makes, checks and plays a file offline ([Engines and tools](docs/engines.md)).
  For tools of your own, `GET /api/artifacts/v1` [describes the API](docs/artifact-api.md).
- **How many files a person can upload a minute is a setting**, [`Processing:UploadsPerMinute`](docs/configuration.md#storage-and-processing). It is 5, as before. The parts of a large file
  count as one upload.
- **The web app serves the licenses of its npm dependencies** at `/3rdpartylicenses.txt`. Whoever passes on its image passes them on too.

What is gone:

- the editors for stories, poems, graphics and music, the game designers, and the starters and story tools in `sdk/`
- `ayrport_save_game`, `ayrport_save_story`, `ayrport_save_poem`, `ayrport_save_graphic` and `ayrport_save_track`
- in the API, the old `GET /api/works/{id}` with its pictures, sound and `opens`, `/api/stories`, `/api/continue`, and `…/editions` and `…/audio` of a title
- ZIP packages with an `ayrport-game.json`, whatever their schema. [What the format has instead](docs/engines.md)
- Ayrport's own SDK (`ayrport.v2.js`), its Godot add-on and the examples that used them. The format has an SDK, a Godot add-on and templates, and `examples/rocket-run` shows how a
  game uses them
- achievements that a gamelet named in the manifest. A game can still unlock one itself
- `Catalog:EnabledKinds`. `Catalog:Labels` is one list for all titles
- in the API, `kind` of a title. The lists of `/api/workspaces/{id}/team-works` and of a maker have the newest first
- the first version of a new title becoming active by itself. Choose it in Studio, or use `ayrport publish`
- the upload script for pipelines, the desktop uploader with its sign-in in the browser, and the uploads under `/mcp` that it used

**To do for an operator**: follow [the upgrade](docs/self-hosting.md#upgrade-to-0600). In short: update Accounts to 0.47.0 right before, take the settings of stories, of the kinds of titles and of
the old suggestions out of your Helm values, create a new database, empty the storage, and tell publishers to use `.ayr` files.
The manifest for Administration hasn't changed.

## 0.59.1 (2026-12-31)

- **A game's origin says which connections it has.** Its answers carry the `Connection-Allowlist` header, which Chrome and Edge know since version 152, with the
  launch's own origin and the [shared libraries](docs/configuration.md#shared-libraries) you approved. The content policy names `frame-src` too
  ([Game host and bridge](docs/contracts.md#game-host-and-bridge)). Games that use their own files and Ayrport's services need no change, and there is nothing to
  do for an operator.

## 0.59.0 (2026-12-30)

- **An operator can turn the new Studio off** with one setting, `Features:authoring` ([what it turns off](docs/configuration.md#what-people-can-do-here); in Helm
  `config.features.authoring: false`). Studio then asks for a kind and a title, and takes the text people write and the files they upload, as before 0.58.0. Starting
  points, the writing tools, game projects, artwork and sound, remixes and suggestions are gone, whatever their own settings say. What protects people's work and
  sales stays: drafts that two people edit are compared, and publishing checks the version, the audience and the free sample.
- It is on by default, so nothing changes for an installation that doesn't set it. Drafts, titles and private files made with the tools stay where they are, and are
  there again when the setting is.
- The publishing guide names Studio's **Create** button.

## 0.58.0 (2026-12-30)

Studio is where titles are made now, not only where they are uploaded ([Creating in Ayrport Studio](docs/native-studio.md)).

- **Start from an idea, a starter or a file.** A new title begins as a private draft in the workspace, with a preview of each starter before anything is made.
  Its editors can go on in another browser. Uploading a build and connecting an assistant work as before.
- **Nobody overwrites anybody.** When another editor, an upload or an assistant saved in the meantime, Studio shows both versions and lets you compare them before
  you go on. Publishing checks the version, the audience, the free sample and the credit together.
- **Stories**: branching stories are written, illustrated and narrated in Studio. Changed text asks for a new look at its recording. The free excerpt of a paid
  story is built from the scenes and files that you approve, and nothing else is in it.
- **Games, when the operator turns on [game projects](docs/configuration.md#game-projects)**: design a 2D platformer (Lantern Run) or a 3D downhill game (Ember Pass),
  try it at once on a host of its own, and build it as a normal version. The editable source stays with the version, and can be exported.
- **Artwork and sound, when the operator turns on private media**: layered and animated graphics, a piano roll, recording,
  mixing, and a private library that the workspace shares.
- **Community remixes, when the operator [turns them on](docs/configuration.md#community-remixes)**: the owner of a poem or a free game made in Studio can let others make
  a free copy of one version. The credit stays with the copy for good.
- **Suggestions from a model** for writing, games and pictures are a separate pilot that the operator pays for. They are off, and every tool works without them.
- **Selling a title uses what every app can use.** The calls to Accounts' creator marketplace and its question before a payment come from the shared packages
  0.1.10, instead of code of Ayrport's own. What Ayrport sells is in `marketplace` in `deploy/product.json`: each kind of title with its name, its page and its
  tax code. Nothing changes for creators, for buyers or in the settings.
- An installation with creator sales needs Accounts 0.42.0 or later, as before. From Accounts 0.45.0 on, a catalog with a `ProductDescriptors` map of its own
  needs the new `marketplace` section: update it together with Accounts.
- **To do for an operator**: the nine migrations run before the new version answers. The manifest for Administration has changed (a **Remixes** view under Titles): pin
  the new digest together with this version, and the older one again if you go back. Everything named above as the operator's choice is off by default.

## 0.57.1 (2026-12-30)

- **Administration lists the paid titles that are gone for good**: [Retired creator titles](docs/creator-marketplace.md#reviewing-retired-titles)
  gives each one's search for its payments in Accounts, so that whoever paid can be looked after. This changes the manifest: pin the new
  digest in Administration when you update.
- The account menu has one link to Accounts, **Account**. Billing and usage are in the menu of the page it opens.
- What offers a larger plan leads to the page in Accounts where plans are compared. This needs Accounts 0.43.0: update it first.
- The shared packages are 0.1.9.

## 0.57.0 (2026-12-30)

- **What you bought is on the page Saved**, under **Purchased**, without saving it. The latest purchase comes first, with a link to your receipts
  and refunds. When you save one of them as well, it also appears among your saved titles.
- **Saved has everything you kept, and Collections only collections.** The Collections page no longer has a button for what you saved. Saved
  is in your menu, and visitors who haven't signed in have a bookmark at the top.
- Unlisted titles and titles with mature themes can be saved. Until now their save button always failed.
- On a small phone the bar at the top no longer gets wider than the screen in Spanish and French.
- For the API: `GET /api/purchases` lists the titles that the signed-in person bought and can open.
- An installation with sales needs Accounts 0.42.0 for **Purchased**: update it first. With an older one the section is missing.

## 0.56.0 (2026-12-30)

- **Drafts save themselves in the workspace.** What you write in Studio, for a poem, graphics, a track or a story, is kept while you work: in another
  browser, and for the other editors too. **Save** still makes the version. When two people change the same draft, Studio says so and asks which to keep.
- **Every kind of title has Statistics**: reads for stories and poems, views for graphics and listens for music, with where people came from, their
  devices and how each version did. Until now only games and stories were counted. The page of a title tells Ayrport when it was opened, and never who
  it was.
- **A title with a price shows its seller what it earned**, beside its statistics: how many were sold or refunded and what is theirs of it, over the same
  days and altogether.
- **A track's free sample can be cut from the recording that is already there.** Listen to it in the editor, and start the sample where it plays. Until now
  another sample needed the whole recording again. Files upload as soon as they are chosen.
- For assistants: an owner's assistant can set the `price` of a draft that was never public with `ayrport_edit_title`. Publishing it stays the owner's
  step in Studio. `ayrport_stats` answers for every kind, and `ayrport_save_track` takes another sample of a kept recording.
- For the API: `GET`, `PUT` and `DELETE …/games/{id}/draft` with its [files](docs/contracts.md#drafts), `POST …/audio/{id}/clips`,
  `GET …/audio/{id}/stream`, `POST /api/works/{id}/opens` and `GET /api/games/{id}/listing/sales`. An edition may name a file of the draft.
- An installation with creator sales needs Accounts 0.41.0: update it first.

## 0.55.0 (2026-12-30)

- **Studio has one page for every kind of title.** Poems, graphics and tracks have the same page as games and stories: the state and what is left
  to do on top, then the work, its details and its versions. Their addresses under `/w/<workspace>/works` lead there.
- **One Save for the whole page.** It appears at the bottom while something isn't saved, and saves the details and what is in the editor together.
  On a live poem, graphic or track, **Save and publish** puts the new version live right away.
- **The byline, the language, the tags and the notes of a poem, graphic or track belong to the title** and not to each version, as they did
  for stories. A change of them is live at once and needs no new version. What the live version said moved to the title.
- What a title rarely needs is under **More details**: tags, the support link, the color, the player shape, credits, license, how it was made and
  accessibility. Every kind can have them, where they fit.
- Pictures and recordings can be chosen and saved in one step. An upload of its own is only needed to put them in order first.
- Any version of a poem, graphic or track can be previewed, and opened in the editor again. Studio asks before that replaces unsaved changes.
- **The steps of a seller are a list beside the price**: apply, wait for the review, set up payouts. It shows which are done and leads to the next, and
  Accounts shows the same list. It goes once nothing is missing.
- For assistants: `ayrport_edit_title` changes the byline and the other details of every kind, and links to Studio lead to the one page.
- For the API: a title's `story` is now `work`, for every kind but games, with `license` and `process`. `POST …/editions` takes only what is in the
  version, without `stateToken`: `author`, `language`, `tags`, `accessibility`, `license`, `credits`, `process` and `contentNotes` go to
  `PUT …/games/{id}`, and `GET /api/works/{id}` answers them beside `edition`. `PUT …/active-release` needs no `stateToken`.
- In [Administration](docs/configuration.md#delegating-featured-titles), featuring a title and planning a jam no longer ask for a reason. Deleting
  still does. The manifest has changed: pin the new one.

## 0.54.0 (2026-12-30)

- **A name is enough to start a title in Studio.** The form no longer asks for a slug, a description or a story's details. A story starts with the
  workspace's name as its author, and the rest is on the title's own page. The tools for developers are in one closed card beside the list.
- **Studio says version, Publish and Delete everywhere**, where it also said release, build, edition, activate and remove. A game's tab **Builds** is
  now **Versions**.
- **A live title says when a newer version waits**: its page in Studio names it, says that people still get the one before, and has the button to publish it.
- **Opening a live title to more people keeps it live**, in Studio, for assistants and over the API. Until now `PUT …/games/{id}` took it offline.
- **An approved title whose seller can't be paid yet no longer says that it is on sale.** Its page in Studio says that the payout setup isn't finished and
  leads there, and looks again when its seller comes back. Its public page says "Not on sale right now" where it said "Sales paused", and
  tells its seller where to look.
- Prices say "$3.00 plus tax" where they said "before tax".
- The plain page that search engines read no longer flashes by while a title's page loads.
- The list of titles says who can open each one and what it costs. Deleting a title asks for its name. Versions without a number show the time too.
- A game exported again under the same file name can be uploaded again. The page didn't notice the new file before.
- For assistants: `ayrport_title` and `ayrport_titles` show the price, and `ayrport_title` shows an owner how the sale stands. `ayrport_publish`
  can change who can open a published title. It refuses to put a title with a price on sale, which its owner does in Studio.
- For the API: `slug` is optional when creating a title, and so are a story's details.
- In [Administration](docs/configuration.md#delegating-featured-titles), featured titles and the others are under a tab each, **Create jam** is a
  button above the list, and what deletes something is apart from the other actions. This needs Administration 0.2.0: update it first, then pin
  the new manifest.
- The footer's links end with Terms, Privacy, Support, Preferences and the source code. Preferences was called Analytics preferences. The shared
  packages are 0.1.8.

## 0.53.0 (2026-12-29)

- **A title is Free or Paid from its first draft** ([guide](docs/creator-marketplace.md)). Its owner picks one and types the price beside the title and the
  description. Publishing sends it for its review, and the sale starts by itself once it is approved. "Sales and tips", with its separate
  offer to submit and publish, is gone. A card on the title's page in Studio says where the sale stands and has the one button that matters.
- Studio says beside the price what is still missing for a sale: the application as a seller, payouts or the free part of the title.
- **Publish saves everything on the page and puts it live**, also who can open it. A draft offers everyone first. Poems, graphics and music have one
  button for a draft and one to publish it, and Studio says **version** for what it called an edition.
- A new version of a paid title is only reviewed when people may have bought an earlier one. A title that was never on sale takes new
  versions at once.
- Poems have no **Suggest from the cover**, because they have no cover. The preview of the color shows the button of its kind, where it always said Play.
- A title that was never published says **Draft** everywhere.
- An assistant can save a title whose name is taken, and says that poems, graphics and tracks have no play counts instead of answering zero.
- For the API: `PUT …/games/{id}` takes `paid` and `price`, `GET` and `POST /api/games/{id}/listing` replace the former actions and
  `listing/status`, and a title answers `paid` and `price` in place of `saleBound`. It needs Accounts 0.37.0.

## 0.52.1 (2026-12-29)

- A new content rating sends a title on sale back to review, as it did for stories. Until then nobody can buy it.
- The check that Accounts makes before a payment answers every request without its key like an address that doesn't exist, whatever the
  request holds. Its key can't have spaces.
- A game's page loads again when somebody else signs in.

## 0.52.0 (2026-12-29)

- **Creators can sell a title and take tips in Studio**, in an installation with the creator marketplace in Accounts
  ([guide](docs/creator-marketplace.md)): they submit a release for review, name a price and publish the offer. Free gamelets, excerpts,
  clips and covers of a sold title stay open to everyone. The workspace's other owners can pause it. It is off by default (`Commerce:CreatorSales`, chart
  `config.commerce.creatorSales`) and needs a key that Accounts sends (`secrets.deliveryCheckKey`).
- [Operators](docs/workspaces.md#operators) open a published title that is for sale without buying it, to review a creator's offer.
- A gamelet without files of its own opens for the buyers of a title in `Commerce:Resources`, as before free samples had their own folders,
  and one with its own files is open to everyone.
- Studio says before deleting a title that was for sale that the people who bought it lose access, and how to stop selling instead.

## 0.51.0 (2026-12-29)

- Use the shared 0.1.7 backend, worker and browser packages together. The
  [optional Support integration](docs/self-hosting.md#reports) for reports and decisions is off by default.
- An installation can [delegate featured games and stories to Administration](docs/configuration.md#delegating-featured-titles).
  Operators then no longer choose them in the app, and still open hidden titles. Existing selections stay. Jam management is a
  separate opt-in.
- A [founding catalog](docs/configuration.md#founding-catalog) can limit serving, publishers and automation while
  retaining guest play and owner withdrawal. Both delegation and the curated release are off by default.

## 0.50.0 (2026-12-29)

- **Search engines can read a listed title's page.** It has the title, description, cover, controls and screenshots before the app starts,
  and structured data for its kind. Unlisted, private and restricted titles stay out ([how](docs/contracts.md#public-title-previews)).
- **A link can say what it leads to**: `/games/foldwright--<id>` goes to `/games/<id>`, for stories, music, graphics and poetry too.
  Renaming a title breaks no link.
- **An installation with a website of its own can count a few actions with Google Analytics**, for people who accepted it there. It is off
  by default, and then nothing goes to Google. The actions are a game that starts, a finished gamelet, an opened story, music that plays, a
  copied link and a publication. The app never loads a script of Google's, and API keys and assistants never count ([the
  settings](docs/shared-settings.md#google-analytics)).
- Search engines leave the app's other pages out, except public collections and profiles. There are icons in 48 and 96 pixels too.
- The shared packages are 0.1.6.

## 0.49.0 (2026-12-28)

- **A workspace without a download limit can still be protected from a single visitor.** `RateLimits:VisitorDownloadsMb` (chart
  `config.rateLimits.visitorDownloadsMb`) is what one visitor may download at once of such a workspace, and again over 15 days. It is off by
  default, and the same in every app that keeps files. With a download limit, a visitor's share is a part of it, as before
  ([the guide](docs/workspaces.md#one-visitors-share)).
- The shared packages are 0.1.5.

## 0.48.0 (2026-12-28)

- **The Collections page holds more visitors.** A page asks Accounts once about the makers of its titles instead of twice, and visitors
  without an account share an answer for 30 seconds. For them, a collection that was just published or withdrawn shows or goes that much later
  ([the API](docs/catalog.md#the-same-from-the-api)).
- Searching for a title no longer finds collections in which you can't see it: one with mature themes, or by somebody whose profile is hidden.
- The Collections page never shows what the last person saw after they signed out, also when the new list can't be read. With reduced motion, the
  pictures on a card stay where they are.
- The cover of a public collection isn't kept in shared caches while its owner's profile is hidden.
- For assistants: `ayrport_edit_artwork` refuses two changes for one picture. Before, the second undid the first.
- A wrong cursor for Explore answers 400 instead of 500.

## 0.47.0 (2026-12-28)

- **Collections are a place to explore.** They stand in a grid now, each with its cover, its color and a few of the titles inside, which
  spread like a hand of cards. Search for a name, a maker or a title inside, choose a kind or a color, or shuffle them. A collection's own page
  opens with its cover on its color, sorts its titles by kind, opens any of them with **Surprise me**, and leads to others
  ([the guide](docs/catalog.md#explore-collections)).
- **Give your collection a cover and a color.** Upload a picture or take that of a title inside. Ayrport suggests colors that go with it, and the
  card beside the form shows what others will see ([the guide](docs/catalog.md#curate-a-collection)).
- **Save collections**, as you save titles. Both are on one page, **Saved**, which is in your menu too. Without an account, your browser keeps them.
- For scripts: `GET /api/collections` answers `{items, nextCursor, total, colors}` instead of a list, and its cards are smaller. A collection
  has a `color`, its own cover is at `/api/collections/{id}/cover`, and saved collections are at `/api/bookmarks/collections`
  ([the API](docs/catalog.md#the-same-from-the-api)).
- A picture that is deleted or replaced while it is being checked makes room for the next one at once. Before, it held its place for some minutes.
- The update adds a table and some columns. You can go back to 0.46.0 while no collection's cover is being checked: it can't read one that is.

## 0.46.0 (2026-12-28)

- **An installation can run four API replicas**, and one visitor still can't use up what a workspace's titles may be downloaded in a month
  (with a limit of 5 GB or more). Each replica now gives a visitor a twentieth of the month instead of a tenth
  ([the guide](docs/workspaces.md#one-visitors-share)).
- **A script can make your collections.** An API key of your Personal workspace reads and saves them: with Write a private one, and with Publish
  too one that others can see. A key of a Team's workspace can't, and only you can delete a collection.
  Keys that you have already can do this too ([the contract](docs/contracts.md#api-keys)).

## 0.45.1 (2026-12-28)

- **The whole title of a game is readable while you play it.** It has a line of its own now, below the buttons. Before, a laptop showed only
  a few letters of it, and a phone with the game in its original shape none. The game no longer moves when the words about your last save change.
- With the keyboard, everything in **Report a bug** can be reached.

## 0.45.0 (2026-12-27)

- **Only the makers of a game add scoreboards to it.** The boards are on its public page, and until now a player's first score on any name
  made one. Boards that are there stay. For a new one, make it in Creator studio under **Scores**, with an assistant or a script, or score on
  it once in a private preview. A player's score on any other board is refused with `unknown-board`, and a deleted board stays deleted
  ([the guide](docs/game-services.md)).
- In a room, nobody loses their live connection any more because everybody sends a lot at once, and the regular check of who has access
  doesn't hold up the game. A player has at most eight live connections, two of them in one game.
- A personal API key with Write can delete the pictures of a game or story, and with Publish also those of a published one
  ([the contract](docs/contracts.md#api-keys)).
- In a game jam, people vote only for entries that are public.
- Saving a work that you saved before works at the limit of 500 too, and the limits of saved works and collections hold for requests that
  come at the same moment.

## 0.44.0 (2026-12-27)

- **Choose how Explore picks titles**, in Settings under **Feed and playback** ([the guide](docs/playing.md#choose-what-explore-shows)):
  - **Random**, as before and for everybody who doesn't choose.
  - **Trending**: what people liked and played most in the last seven days.
  - **Experimental**: new titles, and those that few people have found.
  - **Personalized**: titles like the ones you liked, saved, played and won, and from creators you follow.
- **Choose what Explore shows**, on the same page: only creators you follow, no cards you've already seen, no challenges you've won, and
  titles with mature themes too. These stay out until you turn them on, and each still asks before it opens.
- Excerpts of stories with mature themes can be published. Only people who turned mature themes on see them.
- For developers: `GET /api/explore` takes `sort`, `includeMature`, `following` and `hide`, and `PUT /api/explore/seen/{cardId}` marks a
  card as seen ([the contract](docs/contracts.md#the-explore-feed)). A cursor from an earlier version is a 400: start again without one.

## 0.43.0 (2026-12-27)

- An assistant can do almost everything on a title's page now ([the guide](docs/agents.md#the-page-of-a-game-or-story)):
  - It adds the logo, cover and screenshots of a game or story. It draws them, takes them from the chat, or gives you a link where you
    drop them. It can also describe them again, put them in order and remove some.
  - It sets up a game's scoreboards and achievements.
  - It changes a story's author, credits, language and reading time, and the support link and color of a page.
- An assistant can change what you made before: it reads the text of a poem, the lyrics of a track, the scenes of a story or the files of a
  game from the version that is there. This needs the permission to write drafts, which connections you made earlier may have already.
- A new version of a graphic can keep pictures that are there, and one of a track its recording, so nobody has to send them again. The
  byline and the other details stay unless the assistant changes them.
- An assistant finds a title by its name, kind or state.
- The gallery of a game or story takes [SVG drawings](docs/media.md#svg-graphics) too. A moving one moves only while somebody has it open.
- **Connecting Gemini starts on its new page**, Customize → Connectors. The Connect page has the steps, and its button opens that page.
- A notification that names a page of the app by its complete address opens that page.
- For developers: `GET /api/upload-links` also answers `artwork`, and a `role` for each picture.

## 0.42.0 (2026-12-27)

- Your titles in the creator studio have numbered pages, above and below the list, and say how many there are. The page is in the
  address, next to the search and the filters, so Back and a bookmark lead to it.
- Every status there has a color of its own: blue for a draft, green for published, gray for offline and orange for hidden.
- Uploads can't get stuck behind each other any more. With processing in Kubernetes Jobs, pictures waiting for a place could keep the
  results of finished ones from being collected, and a recording had no turn at all. Now finished work is always collected first, and
  packages, pictures and recordings share the places, a workspace at a time.
- One visitor's share of a publisher's monthly downloads is smaller over time: a tenth at once, as before, and as much again over 15 days
  instead of every day. On a small plan it is at most a quarter of the month
  ([one visitor's share](docs/workspaces.md#one-visitors-share)).
- Changes to galleries, gamelets, collections and jams are limited to 120 a minute per person.
- The guide to [connecting an assistant](docs/connect.md) has the steps of Gemini's new page.
- For developers: `GET /api/workspaces/{id}/games` takes `page`, and always answers the `total`.
- For self-hosters:
  - Ayrport refuses to start when the app's own host is `GameDelivery:RootDomain`. The chart refused it already.
  - The chart's network policies keep the processor and the processing worker away from one more cloud metadata address. With
    `networkPolicy.kubernetesApiPort`, the worker reaches the Kubernetes API anywhere but there.

## 0.41.0 (2026-12-27)

- On an instance that only its members can open (`Features:publicAccess` set to `false`), players can meet in a game's rooms. Before, every
  live connection was refused.
- A game's own address has the game's files and nothing else. The app's `robots.txt` and `sitemap.xml` answered there too.
- For self-hosters: `Features:delivery` set to `false` also closes comments. Deleting or hiding one still works.
- For self-hosters: with `processor.storageAddresses` in the chart, the Jobs that check uploads reach Cloud Storage and nothing else, not
  even DNS ([publishing](docs/self-hosting.md#publishing)). Without it nothing changes.
- For developers: over plain HTTP the game SDK, the story tools and the upload tool work with `localhost`, `*.localhost` and the loopback
  addresses only. `lvh.me` belongs to somebody else and doesn't count as your own computer any more. Games that are out need no new build.
- For self-hosters:
  - The web server's log has no queries and no referrers any more, so no sign-in code or signed link either. `/health/` isn't public:
    probes and monitors ask the API's own port.
  - Compose publishes PostgreSQL on this computer only, also when `BIND_ADDRESS` opens the app to others.
  - The chart's network policies keep pods away from the metadata servers of more clouds, also over IPv6. Without an Ingress or HTTPRoute,
    only the web app and the release itself reach the API: name anything else in `networkPolicy.ingressFrom`.
  - `frontend.csp.imgSrc` in the chart lists other sites whose pictures the app may show.
  - The settings page says what a chart makes up by itself, and what that means for Argo CD.
  - Only a token that says it is an access token signs anyone in (`typ` is `Bearer` or `at+jwt`), as Keycloak's do.
  - Every request limit counts an IPv6 network as one visitor.

## 0.40.0 (2026-12-26)

Limits against abuse. Nobody who plays or publishes normally comes near them.

- One visitor can download a tenth of what a publisher's titles may be downloaded in a month, or 512 MiB if that is more. It can go at
  once and refills over a day. Before, one address could use up the month in minutes, and all the publisher's titles were paused until
  the 1st. Then the page says so and, signed out, offers to sign in: a signed-in person has a share of their own. The API answers `429`
  `visitor-download-limit`.
- What one player saves in all titles together can take up 100 MiB. Before, one account could keep ten full slots in every title. A save
  above it gets `409` `save-limit`, as an eleventh slot does.
- One visitor can load 4 GiB of pictures a day.

**For publishers**

- Workspaces take turns for processing. A workspace that sends hundreds of files at once waits for itself and doesn't hold up the others.
- Titles can be created, changed, published or deleted 60 times a minute.

**For self-hosters**

- `Features:publishing` set to `false` also stops comments, game jam entries and collections that others can see, so that it
  is one switch for everything new.
- **Source code** in the footer leads to the source of exactly the release that runs. If you host Ayrport with changed code, set
  `Links:source` to yours ([settings](docs/shared-settings.md)).
- [TRADEMARKS.md](TRADEMARKS.md) says how the names and logos may be used.
- Trying Ayrport on your own computer: a private preview plays when the app's address is `localhost`.
- Anyone can build this release from its source. What the apps share comes from npmjs.com and nuget.org, so a build needs no login.

## 0.39.1 (2026-12-26)

- The notice says who the authors are.

## 0.39.0 (2026-12-26)

- A recording that couldn't load in Explore says so and has a button to try again. A gallery starts at its first picture for each title.
- Titles that aren't for everyone keep their pictures and recordings behind sign-in in the feed too, and nothing is loaded ahead that counts
  towards a workspace's downloads.
- **Feed and playback** in the settings is there only where Explore is.
- The page where you add files for an assistant is translated, and takes the upload link out of the browser's history.
- A bug report says which page it is about, and leaves private links, keys and what an object holds out of the browser's log.
- **Settings → Files** shows sizes in MiB and GiB, as the plans do.

**For publishers**

- An assistant can have four works of one title and 32 of one workspace waiting for files or checks at a time. Pictures of a work that was
  replaced or never finished are removed by themselves.

- For self-hosters: pictures load from the app itself only. If an identity provider hosts profile pictures elsewhere, add its HTTPS origins to
  `CSP_IMG_SRC`. Shared packages 0.1.0-rc.37. Update Accounts to 0.30.0 first.

## 0.38.0 (2026-12-26)

- For assistants: ChatGPT's directory takes the tools that save a game, a story, a graphic or a track. It refused their fields for files, which
  said that a file may be `null`. What a tool doesn't need is left out now, and a `null` counts as left out.
- **Report a bug** in the account menu writes to the people who run the instance, with a screenshot and the browser's logs unless
  you leave them out. What a game or story shows stays blank in the picture.
- For self-hosters: it appears once Accounts 0.29.0 has an address for the reports (`config.bugReports.email`). Without one
  nothing changes.

**For publishers**

- **Your titles in Creator studio can be searched and filtered** by type, status and access, and come 20 at a time with a button for
  more. The search is in the page's address, so a bookmark opens the same list, and going back from a title leads to the place in
  the list where you opened it.
- **Tools for building** is on the right in Creator studio, below the form for a new draft.
- For scripts with an API key: `GET /api/workspaces/{id}/games` answers a page, `{items, nextCursor}`, instead of a list of everything.
  Read on with `cursor`, up to 100 at a time with `limit` ([API families](docs/contracts.md#api-families)).

## 0.37.0 (2026-12-26)

- A long word in the name of a title, such as Counterclockwise, no longer breaks in the middle on a phone: the letters get smaller until it fits.

**For publishers**

- **Settings → Files** shows how much a workspace stores and what people downloaded of its titles this month, beside what its plan
  includes. Everybody in the workspace sees it.
- At the monthly download limit a title stops opening for other people until the 1st. The workspace's own members can go on to twice
  the limit, so you can still open and check your titles. The page of a title says when it is back.

**For self-hosters**

- **An installation without billing has no limits**: with Accounts 0.28.0 every workspace can publish as much as it likes. Set
  `Billing:FreeLimits` in Accounts to keep the limits of the Free plan ([ways to pay](docs/customize.md#free)).
- What was downloaded this month moves to a new table by itself. The old one stays until the next release.
- The API answers `429` with the code `download-limit` where it said `delivery-quota-exceeded`.

## 0.36.1 (2026-12-25)

- The title printed on a story's cover no longer shows through behind the buttons of the featured story on Home.

## 0.36.0 (2026-12-25)

Ayrport has a new look: red instead of violet, and a red planet for a logo.

**For players and readers**

- **On a phone and a tablet the pages are in a bar at the bottom**, where your thumb is: Home, Discover, Collections, Explore and Studio.
  The bar at the top stays, with the logo, a search button, your notifications and your account.
- **Home shows its featured titles as large pictures**, with a line about each, a button that starts it at once and one that saves it.
- Notifications are a bell with a red dot while something is new. The name of your workspace is in the bar where it matters: in the
  studio and the settings.
- What deletes something and what went wrong are orange, because red is for the buttons to press.
- On a phone held upright Explore has the bar too, and the text of a card takes less room.
- Without signing in, **Add to home screen** is at the end of the page.
- Somebody who opens a track from a link no longer sees two players when it plays.

**For self-hosters**

- `Branding:AccentColor` and `Branding:Logo` replace the red and the planet, as they did the violet and the window.
- `notifications` in `Navigation:Hidden` hides the bell. Pages in `Navigation:Order` have the same order in both bars.

## 0.35.1 (2026-12-25)

- For assistants: `/mcp` says which icon Ayrport has, so an assistant that shows one has the right one. An instance with its own name or
  `Branding:Favicon` shows those.
- For assistants: a change with an empty `stateToken` says that the token is missing. It used to say that the title had changed meanwhile.
- **Ayrport adds its game SDK to a game that needs it.** Load `ayrport.v2.js` in `index.html`, and a build without the file gets
  Ayrport's copy. So an assistant can make a game with saves and scores without you fetching anything first
  ([how it works](docs/game-services.md)).

**For self-hosters**

- The processor's image adds the SDK: update it together with the API's.

## 0.35.0 (2026-12-25)

A title that has to be bought shows what it is before anyone pays.

**For players and readers**

- **The page of a paid title has its description, its pictures and its price**, and **Buy** in place of **Play** or **Read**. Until
  now it only said that a purchase was required. The title itself opens once it is bought, as before.
- Paid titles stand in every list with their picture and their price: Home, Discover, profiles and collections.
- A poem shows the passage its publisher chose, a track plays its sample, and a graphics post shows its cover.

**For API clients**

- `GET /api/games/{id}`, `/api/stories/{id}` and `/api/works/{id}` answer `200` for a paid title that the caller hasn't bought, with
  [`purchase`](docs/workspaces.md#paid-titles), instead of `402`. Lists have `purchase` too. Starting such a title answers `402`
  `purchase-required`.
- The assistants' `ayrport_catalog` says `needsPurchase` and links to the page of such a title.

**For self-hosters**

- **Update Accounts to 0.27.0 first.** It sends the prices. With an older one, pages say **View purchase options** and no price.
- [What people see of a paid title](docs/customize.md#paid-titles-and-passes) has changed: the pictures, the passage of a poem and the
  sample of a track are open to everyone who may see the title. Shared packages 0.1.0-rc.32.

## 0.34.0 (2026-12-25)

- **Ayrport goes on the home screen of your phone**, where it opens full screen under its own icon. Choose "Add to home screen" in the menu with
  your name or in the settings: an Android phone asks you to confirm, and on an iPhone or iPad Ayrport shows which buttons to press
  ([how it works](docs/getting-started.md#on-your-phone)). Ayrport suggests it once, on your second day.
- The browser's own bar on a phone is black, like the page, instead of violet.
- "Powered by Jagveer" in the footer is a link.
- The buttons that choose a file in the box in a chat look like the rest of the box.

**For API clients**

- `/mcp` says its name (`ayrport`), its version and the name of the instance, so that a list of connections shows them.

**For self-hosters**

- The manifest has icons for the home screen. An instance with its own `Branding:Favicon` has that one there, so choose a
  picture of 512 pixels or an SVG. Shared packages 0.1.0-rc.31.

## 0.33.0 (2026-12-25)

What you make in a chat goes straight onto Ayrport, whatever it is.

**For creators**

- **Save games, stories, poems, graphics and music from your chatbot.** Ask ChatGPT, Claude or Gemini to save what you made. It becomes a
  private draft with a preview, and is published when you ask for it ([how it works](docs/agents.md#from-a-chat-to-ayrport)).
- **Stories need no build.** The assistant writes scenes, choices and drawings, and Ayrport makes the reader around them.
- **A link for the files.** When a chatbot can't hand over a picture, a recording or a large game, it gives you a link, or a box in the chat.
  Drop the files there, without signing in. ChatGPT passes the files of a chat along by itself.
- **Connect an assistant** is about everything you can make, and has Gemini beside ChatGPT, Claude, Codex and Claude Code.

**For API clients**

- The assistant tools have new names, because they work with every kind of title: `ayrport_titles` and `ayrport_title` list and read them,
  `ayrport_save_game`, `_save_story`, `_save_poem`, `_save_graphic` and `_save_track` make a title or add a version, `ayrport_edit_title` and
  `ayrport_edit_release` change the details, and `ayrport_publish` and `ayrport_unpublish` do what their names say
  ([permissions](docs/agents.md#tool-permissions)). **Refresh or reconnect a connector** that kept the old list.
- `ayrport_publish` sets the audience, chooses the release and publishes in one step.
- [Upload links](docs/contracts.md#upload-links): `GET /api/upload-links` and `POST /api/upload-links/files/{index}`.

**For self-hosters**

- `Assistants:FileHosts` (`config.assistants.fileHosts`) lists the hosts that files of a chat are fetched from: ChatGPT's, unless you set it.
  With `networkPolicy.allowExternalEgress: false` the API can't fetch them, and people use the link.
- A proxy in front should let `/api/upload-links/files/` take 257 MiB, as it does for ZIP uploads.
- A migration adds the table `PendingWorks`. The previous version runs on the new schema.
- Gemini needs Accounts 0.25.0 or later.

## 0.32.1 (2026-12-25)

- In lists, a poem stands on the color of its page. So does a track without a picture.
- Discover, Poetry, Graphics and Music search while you type, as Home, Games and Stories do. Since 0.32.0, typing or clearing the search
  did nothing there until you pressed Enter.
- On Home and in Stories, a space that you type before a pause stays.
- The Apps menu, which led to the other apps, is gone from the bar. Your account has one, under **Account** in the menu with your name.
- **Connect an assistant** has the steps for Gemini.
- For self-hosters: update Accounts first. The setting `Navigation:ShowAppSwitcher` (`config.navigation.showAppSwitcher`) is gone, and
  the app doesn't start with it. `CSP_CONNECT_SRC` no longer needs the address of Accounts, only that of its sign-in.
  Shared packages 0.1.0-rc.29.

## 0.32.0 (2026-12-25)

Ayrport has a new look: big type, black and white, and one violet.

**For players**

- **Every page is drawn anew.** Home opens on two large titles. A title's page starts with its name, its picture and Play, on a color of its
  own. Lists show the covers, and filters open when you ask for them.
- **Explore uses the whole window of a phone.** The way back to Home is in the row of buttons under the card.
- A track's page has the player itself, with the rest of its album around it. A poem is set large, on a page of its own.
- The word above a title's name, such as Game, takes you back to the list as you left it.

**For publishers**

- **Give a title a color.** Under **Details**, choose the color behind its name on its page and on Home, or pick one that **Suggest from the
  cover** finds. The words on it turn black or white by themselves. Without a color it is gray.

**For API clients**

- Listings have an optional `color` (`#rrggbb`) for every kind of title ([contract](docs/contracts.md), [works](docs/native-studio.md)).
  Clients that don't know it keep what is there.

**For self-hosters**

- A migration adds the columns `Color` and `LiveColor` to `Games`. Every title starts without a color, and the previous version runs on the new schema.
- The accent is violet (`#7a1cff`), and with it the logo and the icons.

## 0.31.0 (2026-12-24)

- **One place for your settings.** **Settings** in the account menu has everything on one page with a menu beside it, the same in every
  app: theme, language, notifications, what Explore shows, your saves, your data, API keys and, below it, the open workspace. The
  studio's Settings tab, and My saves and Your data in the account menu, moved there.
- **Your settings follow you.** Signed in, the types that Explore shows, its sound and the speed of stories are the same in
  every browser. Theme and language are the same in every app. Visitors keep theirs in the browser.
- **Explore feed** is now **Feed and playback**, and has the sound of Explore and the speed of stories too.
- For API clients: `GET /api/settings` and `PUT /api/settings/{key}` ([Settings](docs/workspaces.md#settings)). They need an Accounts
  with `/v1/accounts/{sub}/settings`: update Accounts first.

## 0.30.0 (2026-12-24)

Explore has every kind of title and starts games much faster, and going back no longer loads pages again.

**For players**

- **Explore shows everything**: challenges from games, scenes from stories, poems, graphics and samples of tracks take turns in one
  feed, without a choice of games or stories above it. Choose under **Settings**, **Explore feed** which types you see.
- **Going back shows the page you left, at once.** Lists, title pages and Home stay as they were: the same rows, the same place,
  nothing loads again. Leaving a story or a game no longer waits for its last save, which goes on behind the next page. If that save
  is lost, Ayrport says so there.
- **The music player has a Close button**, on phones too. It was a line of small text before, and hard to find.
- **The speed of a story is easier to find**: the control beside Pause is called Speed and has a sign.
- A story's page says **Watch** where it said Listen.
- **Games in Explore start much faster.** Browsers gave a game that was still loading next to no processing time, because its
  frame was hidden. It is now transparent instead. With enough memory, Chrome and Edge also start the next game while you
  look at the card before it, so that it is there when you swipe.
- The engine that most games share is fetched when you arrive, before you open a game.

**For API clients**

- `GET /api/explore` answers cards of every kind that the instance lists, and takes `kinds=game,poem` instead of `filter`. Cards of
  poems, graphics posts and tracks have no `gameletId` or `entry`, and say their `author`.
  `GET /api/works/{id}/cards` is new, for direct links ([contract](docs/contracts.md#the-explore-feed)).

**For self-hosters**

- Run the database migration before rolling out the workers. Processing and cleanup use short database transactions and
  release connections while copying files. A crashed worker's claim expires after 20 minutes. The migration also adds a
  temporary record of recent posting limits. The processor can stay at 0.29.0.
- Roll out the API and the web app together. A page that was open before needs a reload to show Explore.
- The web app fetches the first entry of each kind in [`GameDelivery:SharedLibraries`](docs/configuration.md#shared-libraries) as
  soon as somebody arrives, so put the build that most games use first. Its Content-Security-Policy now lets it fetch from
  the game origins.

**Fixes**

- Paid games and stories stay out of Explore and daily challenges. Artwork for paid or unlisted titles now
  uses your credentials and cannot be stored in shared caches.
- Withdrawing a comment still counts toward the five posts per minute. Only games can call game services.
- Empty track uploads and interrupted uploads can be cleaned up safely. The cloud storage sweep also removes old
  temporary audio files without a matching upload.
- Turning off delivery also closes game service calls. Play reports accept up to 32 KiB.
- Workspace settings hide the API keys card when keys are disabled. Buttons in the studio, player and collection
  pages no longer submit surrounding forms.

## 0.29.0 (2026-12-23)

**For players**

- **Images are called Graphics**, at `/graphics`, and can move: a post shows still pictures, scalable drawings and animated SVGs together.
  Old links to `/images` still work.
- **Choose the speed of a story**, from half to double, beside Pause. The narrator's voice keeps its pitch, and Ayrport remembers your
  choice in this browser. Stories published before need a new build for it.
- Going back to a list of titles shows it where you left it: the same rows, the same place, and the card you opened.

**For creators and API clients**

- **[Upload SVG files](docs/media.md#svg-graphics) to a graphics post**, still or animated, up to 512 KiB each. Ayrport takes shapes, gradients
  and simple animations, and refuses scripts, CSS and links to other files.
- Studio [deletes inactive editions and unused files](docs/native-studio.md#free-space-on-a-graphics-post) of a graphics post, to make
  room for new ones.
- `GET /api/works` answers `fileCount` and `animated` for a post, and `GET /api/works/{id}` says each file's `mediaType` and whether it is
  `animated`. The kind is still called `image`.

**For operators**

- **Pin the `ayrport-processor` image of this version together with the chart.** An older one can't read SVG files.
- The menu settings call the page `graphics`. The key `images` still works.

## 0.28.0 (2026-12-23)

- **Email addresses of old invitations go.** Ayrport deletes an invitation to a private title
  [30 days after it was declined, withdrawn or expired](docs/workspaces.md#sharing-with-people), and a share 30 days after the access it
  gave ended. Until now they stayed until the title was deleted. An accepted invitation stays as long as its share.

**For operators**

- The first start deletes the invitations and shares that ended more than 30 days ago.
- The migration drops the table `ApiKeys`, which nothing has used since 0.27.0. Upgrade from 0.26.0 or earlier through 0.27.1.

## 0.27.1 (2026-12-23)

- Assistants and scripts can upload a game to `/mcp/games/{gameId}/uploads` again. The chart of 0.27.0 sent these requests to the web app,
  which answered 404. To upgrade from 0.26.0, read the notes of 0.27.0 too.

## 0.27.0 (2026-12-23)

**For players**

- Every dialog has the same frame: a button to close it, Escape and a click outside. What you typed in one isn't lost to a click
  outside.

**For creators and API clients**

- **Make your API keys again.** Keys work as in every other app now, and the old ones stop with this version. Owners and Admins see and
  revoke everyone's keys of their workspace, and a key ends when its person leaves.
- The address of a workspace's keys has its `slug`: `/api/workspaces/{slug}/api-keys`. The list answers `{items}`, and `scopes` replaces
  `permissions`. A name has at most 80 characters. The refusals are 422 `scope-not-allowed` and 409 `too-many-api-keys`.
- A key's request that writes answers 402 `publishing-plan-required` when the workspace's plan has ended, where it was 403.
- When an assistant sends a tool something it doesn't take, the answer names what is wrong.

**For operators**

- **Upgrade from 0.26.0.** Pin the new `ayrport-processor` image. The migration adds the table `AgentKeys`; the old `ApiKeys` goes with
  the next version.
- **The chart is the one that every app shares, and brings a PostgreSQL to try Ayrport out.** With a database of your own, **set
  `postgresql.enabled: false`**. That one has no TLS, so the server no longer refuses a connection without it: the chart asks for
  `Require` in `externalDatabase.sslMode`, unless you set it.
- `secrets.databaseConnectionString`, `serviceAccount.automountServiceAccountToken`, `frontendServiceAccount` and
  `database.migrationJob.serviceAccount.annotations` are gone. Use `externalDatabase.*`. No pod has a Kubernetes token but the
  processing worker, which makes Jobs.
- The files that games share are in `gameContent.sharedLibraries`, and `gameContent.redirectSharedLibraries` turns them off.
- An update of the API or the web app adds a new pod before it stops an old one.
- The web app's image reads the game origins from `CSP_GAME_SRC`. `CSP_FRAME_SRC` is for other origins.

## 0.26.0 (2026-12-23)

**For players**

- **An email tells you about a comment, a reply or somebody who asks for an invitation** when you haven't seen the notice after
  ten minutes. Turn these emails off in your account.
- Following a link in an invitation, signing up and choosing a plan leads back to where you were going.
- When your session ends, a page keeps what you were writing, and goes on once you are signed in again.
- A link to a maker's page shows their name and picture where you share it.
- In stories and poems, the keyboard's focus follows the reader's controls, and every button is named by the words on it. A
  collection that is full, or can't be loaded, says so.

**For creators and API clients**

- **Invite people by email**: Ayrport sends them the link to a private game, story, poem, image or track. The Studio still shows it
  once, and says when no email went out. The API answers `emailed`.
- **A comment in the API has `text`, `hidden` and `canDelete`.** `body` is gone, also in what you send.
- The Studio's page of a poem, an image or a track invites people like that of a game, says why a recording was refused, and keeps
  what you typed when somebody else saves it first. A game's or story's images can be edited several at a time.
- Browser tabs name the title, story or collection that is open. A new leaderboard can't take the key of another.

**For operators**

- **Upgrade from 0.25.0**, with Accounts 0.18.0 or later, which sends the emails.
- **The processor has Debian's FFmpeg**, which gets security fixes, and the API's image has none and is less than half the size.
  Pin the new `ayrport-processor` image. It is a stage of `docker/backend.Dockerfile` now: see
  [how to build the images](docs/self-hosting.md#install-with-helm).
- The settings of the database are [those of every app](docs/shared-settings.md#database). `externalDatabase.maxPoolSize` has no
  default any more, where it was 4: **set it for a small database**. PostgreSQL 16 or later is needed.
- Chart: a stopping pod serves for 60 seconds, a start may take five minutes, and the migration Job has 15 minutes, no resources
  unless you set `database.migrationJob.resources`, and annotations of its own for its ServiceAccount.
- The settings `Xygnal:*` and `config.xygnal` are gone, with the question whether a visit may be counted.

## 0.25.0 (2026-12-23)

**For players**

- **A save loads exactly as the game made it.** Text that a game cut in the middle of an emoji no longer makes a save slot
  unreadable, and saves nested up to 60 levels deep load again.
- Games that read their own pictures and data from memory, such as 3D scenes in one `.glb` file, load them again.
- A burst of moves in a live room no longer ends the connection.
- **Everything your Team shares with you is in one place**: games, stories, poems, images and music are above the catalog of their
  kind when you choose the Team in the header, and the newest are on Home.

**For creators and API clients**

- `GET /api/workspaces/{id}/team-works` lists [all that a Team shares](docs/contracts.md), with the filters of `GET /api/works`. It
  replaces `team-games`, which is gone.
- An edit of a title without its `audience` is a 400. It used to take the title offline.
- A title that a moderator hid can't be edited until it is shown again (409 `title-hidden`).
- A player can send 60 [live events](docs/game-services.md) at once after a quiet moment. An event above the rate fails, and the
  connection stays open.
- The SDK refuses a request over 1 MiB with `too-large`, and one refused autosave no longer blocks the next. Copy
  `ayrport.v2.js` or the Godot add-on again to get this.
- A JPEG may have data after its picture, a package may compress well, and an upload that finds no free place waits for one.

**For operators**

- Upgrade from 0.24.0, not from a version before it: the columns that 0.24.0 stopped using are gone.
- Live events notice a dead database connection within a minute.

## 0.24.0 (2026-12-23)

**For operators**

- **Your own labels sort the titles.** [Set the types of label](docs/labels.md) of each kind, such as a story's style, and their
  values. The catalog, search, title pages, Home, the Studio, the API and assistants all use them, in the languages you name them
  in. `examples/labels.json` has labels for all five kinds. They replace the fixed genres and numbers of players of games and the
  format and "interactive" of stories. No labels are set at first: **set them as you upgrade**, or the catalog has no
  filters until you do.
- Titles keep what they had as the example's labels: one of a game's genres as `genre`, whether more than one can play as
  `multiplayer`, a story's format as the closest `style`, and whether it is interactive as `audience-participation`. With other
  keys, label the titles again.
- **An instance without games or without stories no longer mentions them.** The menu, Home, the Studio, sign-in and a person's own
  pages are about the kinds it has, and it opens on the catalog of the first one.
- The chart has `config.catalog.labels`, and refuses `Catalog` under `config.extraAppSettings`.
- **The titles of a deleted Team or account are [erased within minutes](docs/workspaces.md#a-deleted-workspace)**, and no longer only
  taken offline. That happens only when Accounts says that the workspace was deleted. Remove `config.retention.retiredGamesDays`
  (`Retention__RetiredGamesDays`), which the chart now refuses. When you upgrade, whatever is left of workspaces that were deleted
  before goes too.

**For creators and API clients**

- Choose the labels of any title in the Studio, or send [`labels`](docs/labels.md#label-a-title) such as `{"style":"illustrated"}`
  with its details. `genres`, `players` and a story's `format` and `interactive` are gone from requests and answers.
- `?label=style:illustrated` [filters every catalog](docs/labels.md#filter-by-labels), in place of `genre`, `players`, `format` and `interactive`.
- The assistant tools `ayrport_catalog` and `ayrport_edit_game` take `labels`, and `ayrport_context` lists them.
- Deleting a title [deletes more of it](docs/workspaces.md#deleting-a-game): also everything written about it, its invitations and its
  statistics, and its recordings at once. The address of a title that was never published is free again.

## 0.23.2 (2026-12-23)

- **No blank page while a new version goes live**: a page that asks for a file of the version before loads itself again. When that
  doesn't help, it says so and has a button to try again.
- **My cloud saves** says when it shows only the 500 newest saves, and that downloading or deleting everything includes the older
  ones.
- The guides start with one task, [playing a first game](docs/getting-started.md#play-your-first-game). What else a player can
  do has a guide of its own, [Playing and reading](docs/playing.md). [Publishing a story](docs/publishing.md#publish-a-story)
  goes step by step.

## 0.23.1 (2026-12-23)

- **A new logo**: a window on a world, a cabin window with a ringed planet in it, in place of the airplane.
- Nothing to do when you upgrade.

## 0.23.0 (2026-12-23)

This product is called **Ayrport** from this version on. Everything that carried its earlier name has the new one, and nothing
answers to the old one. And it takes part in the one handle and profile of every app, which Accounts keeps with follows and
blocks. Needs Accounts 0.20.0. Back up the database first: 0.21.0 can't run on it afterwards.

**For people**

- **A new look, after an airport.** An airplane on yellow is the logo, Home opens on a sunset above the clouds and asks
  where to, and every kind of title has its gate: A for games, B for stories, C for poems, D for images and E for music.
- **Every title says who made it**, by their name and handle, and so do comments, collections and scoreboards. The name leads to
  their page at `/u/{handle}`, with their titles and collections. A profile has a page here only once there is something
  public to show on it, so nobody finds out who uses the installation.
- **Your handle, name, picture, bio and links are the same in every app**, and you change them in your account. Publishing for
  everyone, commenting, sharing a collection and showing your name on scoreboards need a handle. Whoever has none is taken to where
  they choose one.
- **Follow** and **Block** on somebody's page count in every app. **Following** in the catalog of everything lists the titles of
  the people and teams you follow. Two people with a block between them don't see each other's titles, comments, collections
  or scores.
- **Player names are gone.** Your handle is your name in games and on scoreboards, once you turn on **Show my name** under **Your
  data**. Player names from before aren't carried over: everybody starts anonymous.

**For creators**

- Games and stories need a new build with this version's SDK. In JavaScript load `ayrport.v2.js` and call `window.Ayrport`. In
  Godot replace the add-on with `addons/ayrport`, enable its plugin and call the `Ayrport` autoload. The optional manifest is
  `ayrport-game.json`. A build with the earlier SDK still opens, but without saves, scores and rooms.
- Pipelines use `ayrport-upload.mjs` with `AYRPORT_URL`, `AYRPORT_GAME` and `AYRPORT_API_KEY`. Create new API keys: they begin
  with `ayrport_pat_`, and earlier ones don't work.
- A Team's titles show the Team, and those of a Personal workspace the person. Creator studio no longer has a publisher name.
- `player()` and leaderboards give games the handle in place of the player name, for whoever chose to be named. A handle can have
  40 characters, a player name had 24: leave room for it.

**For people with an assistant**

- Connect again. The tools and permissions begin with `ayrport`.

**For clients of the API**

- A person or Team in an answer is `{id, kind, handle, name, picture}`: `maker` of a title or collection (in place of `publisher`),
  `author` and `replyTo` of a comment, `player` in a scoreboard's `top` (in place of `name`).
- `GET /api/works` and `GET /api/collections` take `maker` with an `id`, and `GET /api/works` also `following=true`. The routes of
  profiles are under `/api/profiles` ([the guide](docs/contracts.md#people)).
- `PUT /api/me/player-name` takes `{shown}` and answers `{shown, name}`. `DELETE` is gone.
- Where a handle is missing, the answer is 409 `handle-needed`.

**For operators**

- Images, the chart, its helpers and the default database, user and namespace are named `ayrport`. The easiest way is a new
  release next to the old one: restore a copy of the database into it, copy the two buckets, switch the hostnames and
  delete the old release.
- `Instance:Id` is `ayrport` by default, so the clients in the sign-in realm are `ayrport` and `ayrport-service`, and Accounts'
  catalog has the product `ayrport`.
- Database: `Profiles` and `ProfileRelations` are copies of what Accounts has. `NamedPlayers` has who
  chose to be named. `PlayerNames`, `HiddenProfiles` and the publisher names of titles are gone.
- Shared packages 0.1.0-rc.17.

## 0.21.0 (2026-12-22)

Game jams, statistics and notifications for creators, content labels for games, and one first page for every kind of title.
Updating from 0.20.0 needs no new settings. What a client of the API has to change is under **Statistics** and **content label**.
Back up the database first: 0.20.0 can't run on it afterwards, so people also see errors for the short time a rollout runs both.
The old counts of how fast games load are deleted.

- **Game jams** at `/jams`: a theme that shows when the jam starts, a deadline, and a vote. A workspace enters one public game that
  it made for the jam, everyone who is signed in has three votes, and the result shows when the voting ends. The people in
  `Operator:Subjects` run them. The routes are under `/api/jams`.
- **Statistics** in Creator studio says more: how long people played, how many came back on another day, where they came from, what
  they played on, how each build did, and where its scripts failed (file, line and column, never the text). The player page sends it to
  `POST /api/games/{id}/launches/{launchId}/report`, which replaces `/ready`, and the game SDK sends the errors. A
  game gets them with the current SDK file or add-on.
- **Notifications**, in the bar, has new comments on your team's titles, replies to your comments, your finished uploads and
  what a moderator hid, with the number of new ones beside it. It takes the place of **My saves**, which is still in
  your account's menu. The routes are under `/api/notifications`.
- **Operators choose the titles on the first page**: a public game or story with a picture has **Feature on the first page** on
  its own page (`PUT` and `DELETE /api/games/{id}/featured`, for the people in `Operator:Subjects`). A chosen one shows
  each day, in turn. Where none is chosen, the newest take turns as before.
- **An expired invitation isn't the end**: whoever it was for can ask for a new one on **Shared with you**. The title's editors get
  a notification, and **Renew** in Creator studio makes the link that was sent work for seven more days
  (`POST /api/share-invitations/{id}/ask` and `POST …/people/invitations/{id}/renew`).
- **A support link** on a title's page: one `https` address of the creator's own, for tips or a shop, set under **Details**
  in Creator studio (`supportUrl`). The page names the site that it opens.
- **Games have a content label** too, the one stories have: for a general audience, or with mature themes and notes on what to
  expect. A title with mature themes shows its notes before it opens, and **Include titles with mature themes** lists it in
  the catalog. `suitability` and `contentNotes` moved from a story's `story` to the title itself, in the studio's
  `PUT` and in every card, and `POST /api/games/{id}/acknowledge` replaces the stories' route.
- **Home is the first page of every instance that lists games and stories**, also when it lists poems, images or music, which each
  get a row there. The search on Home finds them too. The catalog of everything, which was the first page there, is
  **Discover** in the menu.
- **Report** opens for visitors too: they can sign in there, or send a copyright notice by email without an account. The
  notice goes to the address in the `support` link. After signing in from Explore, the same game is there again.

## 0.20.0 (2026-12-22)

Nothing changes for players and creators.

- The database has one starting migration instead of 53. A database made by an earlier version doesn't upgrade to it by itself:
  start with a new one.

## 0.19.1 (2026-12-22)

Updating from 0.19.0 needs no new settings and changes nothing in the database.

- A poem shows only its own spaces: the first line of a poem, of its card and of a comment started one space in. The rest of a
  line that is too long for the screen is indented, so that it doesn't read as a new line.
- The browser's tab has the title of the poem or images on it.

## 0.19.0 (2026-12-22)

Players can challenge and invite their friends, creators can write stories in the browser and test with a link, and
players' pages speak four languages. Updating from 0.18.0 needs no new settings and changes nothing in the database.

- Winning a challenge in Explore offers **Challenge a friend**: a link to the same challenge with the time to beat. The
  friend sees whether they beat it, and can send their own time back.
- **Today's challenge** is on the first page. It is the same for everyone and changes at midnight UTC, and the browser
  counts the days in a row it was won. `GET /api/explore/daily` returns it.
- **Share** is also in Explore and in the player, beside comments.
- A multiplayer game can invite a friend into its room: `Ayrport.multiplayer.invite({ roomId })` opens a dialog with a
  link, and the friend's game finds the room with `Ayrport.multiplayer.invitation()`. The Godot add-on has
  `invite_to_room()` and `invitation()`.
- **Copy embed code** in Creator studio puts a card of a public title on another site. It shows the title's picture, name
  and description, and opens it here.
- **Unlisted** is a new audience for games, stories and other works: anyone with the link can open the title, and it is in no
  list, search or recommendation. Use it for playtests. Players can comment on it, and moderators can hide it like a
  public title.
- The pages that players see come in German, Spanish and French as well as English. Ayrport takes the browser's language,
  and the picker in the footer changes it. Creator studio stays in English.
- **The story editor** in Creator studio writes a story in the browser: scenes with text, pictures, sound and choices.
  It makes the same package as the Story tools, uploads it as a build, and opens any build that either of them made.
- Creator studio also says when a moderator hid the whole workspace, and no longer calls a hidden game live.

## 0.18.0 (2026-12-22)

Ayrport signs people in, asks about workspaces, takes reports and draws its menus with the code every app in the
family shares (the shared packages 0.1.0-rc.7), and uses the same names for its settings.

- **Report** on a title, a comment or a collection opens a case in Accounts, where moderators handle every app's
  reports in one queue. When they hide something it disappears here within a minute, open games included, and it comes
  back as it was when they show it again. Hiding a person or a Team hides everything they made public. Creator
  studio tells the publisher, with a link to the decision, where they can appeal.
- A personal API key uploads and activates builds from a pipeline, and works on every route that upload tokens did.
  Upload tokens are gone: make a key with Write and Publish, and set it as `AYRPORT_API_KEY`.
- The workspace menu, settings, API keys, assistant connections, usage limits and the sign-in page look and work as they
  do in the other apps.
- Home shows the newest games of the reader's teams. It features only titles that have a picture.
- A multiplayer room stays open while somebody plays, instead of ending after two hours, and closes an hour after a
  player was last there. A player whose phone locked or whose connection dropped is back in with the game's next call.
  When no more rooms can open, the game gets a sentence that says why.
- A link to a public title or collection shows its own title, text and picture wherever people post it, and search
  engines find public pages through `/sitemap.xml`. Before, every link looked the same.
- A long list has one **Load more** button under it. `GET /api/games`, `/api/stories`, `/api/works` and
  `/api/workspaces/{id}/team-games` answer `{items, nextCursor}` and take `cursor`. `page` is gone.
- A gamelet is always a part of its game's build. The HTML documents that gamelets once were, which nobody could upload or
  publish any more, are gone, and a revision no longer has `bytes`. `GET /api/explore` without a `filter` lists games.
- The first version of the game SDK (`ayrport-bridge.v1.js` and the Godot class `AyrportCloudSave`) and of
  `ayrport-game.json` (`"schemaVersion": 1`) are gone. A game that still uses one needs `ayrport.v2.js` or the Godot
  add-on, which read the same saves, and a new upload. A Godot build whose manifest says version 1 is refused as
  `package-invalid-manifest`.
- The API keys page shows how to use a key with Claude Code, Codex, other MCP clients and curl.
- A new account no longer stays on "Setting up your account" until the person presses **Try again**.
- When many files are uploaded at once, the ones that find no place to be processed wait quietly. The worker logged each
  try as an error, and a track that waited longer than half an hour was refused.
- The server no longer logs every database command and every call to Accounts.
- CI runs every end-to-end scenario on the images it builds, and searches the history for secrets.

**For operators.** Settings have new names, and the server and the chart refuse the old ones:

| Before | Now |
|---|---|
| `Auth:Oidc:Authority`, `MetadataAddress` | `Accounts:Issuer`, `Accounts:MetadataAddress` |
| `ControlPlane:BaseUrl`, without `/v1` | `Accounts:ApiUrl` |
| `ControlPlane:ClientSecret`, Secret key `control-plane-client-secret` | `Accounts:ClientSecret`, Secret key `accounts-client-secret` |
| `App:Links:Docs`, `Support`, `Terms`, `Privacy`, `Repository` | `Links:documentation`, `support`, `terms`, `privacy`, `source` |
| `App:Links:Account`, `Billing`, `Usage`, `Upgrade`, `CreateTeam`, `ManageWorkspace`, `Connectors:*` | `Accounts:Url` |
| `Retention:SuspendedGamesDays` | `Retention:HiddenGamesDays` |

- These are gone: the other `Auth:Oidc:*` and `ControlPlane:*` settings (the clients in Accounts are named after
  `Instance:Id`: `ayrport` and `ayrport-service`), `Catalog:RequireReview`, `Analytics:*`, `Cors:*` and
  `Reconciliation:*`. [Shared settings](docs/shared-settings.md) and [Configuration](docs/configuration.md) have
  everything that is left.
- Moderation is in Accounts only. The moderation page and the routes under `/api/admin` are gone, with reviews, holds
  and appeals. Open reports and decisions made here aren't carried over. `Operator:Subjects` can still open a title that
  is hidden.
- The version before this one can't run on the new database, so people see errors for the short time a rollout runs both.

## 0.17.0 (2026-12-22)

Ayrport can publish poems, illustrations and music next to games and stories, people can keep works in collections,
and several faults that could take a server down or lose data under load are fixed.

- Poems, illustrations and tracks are publication kinds of their own, with their own editor in Studio and their own
  reader and player. They are off until an operator lists them in `Catalog:EnabledKinds` (the default stays `game`
  and `story`). `Catalog:RequireReview=true` makes a moderator approve each public edition before it can go live.
- People can save works and put them in ordered collections with notes, private, unlisted or public. Explore can sort
  by new, undiscovered, popular or a surprise.
- **Shared with you** keeps the titles you accepted, with who shared them and when your access ends
  (`GET /api/me/shares`). Accepting a shared poem, illustration or track opens it on its own page.
- Progress you made as a guest comes with you: at the first launch after signing in, Ayrport offers to move it to your
  account, and asks which to keep when both have some. This replaces the story page's copy button.
- The player says where your progress goes in plain words ("Progress stays on this device", "Saved to your account").
  **Start fresh** beside a guest's progress deletes it and starts the game again, for shared computers.
- Search finds games by genre, publisher, number of players and device as well as by title and description, puts the
  closest titles first and forgives small typing mistakes. Publishers can add up to 10 tags and say whether a game is
  for one player, several on one device or online, and the catalog has filters for players and controllers
  (`?players=`, `?controller=true`). PostgreSQL needs the `pg_trgm` extension; the migration adds it.
- When a workspace has used its traffic for the month, play of its titles pauses until the 1st and their pages stay up:
  they say when play returns, and comments, likes and pictures keep working. `GET /api/games/{id}` answers
  `playReturnsAt` instead of 429.
- A page that can't open a title says why and what to do: play is paused, the title is offline (404 `title-offline`,
  only for a title everyone could once open, with others like it), it has to be bought, it is private, or the server
  couldn't be reached.
- Dates, times and numbers follow the instance's language and time zone (`Instance:DefaultLocale`,
  `Instance:TimeZone`) and the language someone picks in the footer everywhere, and comments say how long ago they
  were written. A failure shows once, in its place on the page, with **Try again** where something didn't load.
- Logs no longer name the person who sent or accepted a share invitation by their sign-in ID.
- The chart's processing worker takes `extraContainers` and `initContainers` like the backend, so it can reach
  PostgreSQL through a proxy sidecar.
- Uploads stream straight to storage instead of being written to the server's disk first, so several large uploads at
  once no longer fill it. Joining a package from its parts takes turns; when none is free in 30 seconds the answer is
  503 `uploads-busy` with `Retry-After`.
- Exporting your saves reads and sends one save at a time, so a very long export no longer uses up the server's
  memory. An export that breaks half way now fails instead of leaving a short file.
- The moderation queues load 50 reports at a time, oldest first, and say how many are open.
  `GET /api/admin/reports` and `GET /api/admin/comment-reports` now answer `{items, total, next}` with an `after`
  parameter instead of a bare list.
- Launching a public game no longer asks Accounts about the player's memberships, and Continue reading and
  Recently played look all their publishers up at once, so a slow Accounts slows them far less.
- Each kind of expired data is cleaned up on its own, so one that fails no longer stops the rest.
- An API key that may only edit drafts is refused with 403 `api-key-forbidden` when the game was published between its
  read and its write, instead of a misleading 409.
- A processor's output with a malformed or oversized inventory fails that upload cleanly. Live connections survive an
  Accounts that doesn't answer. Comments can be moderated on titles whose monthly traffic is used up. Names that
  end in a line break are refused everywhere.

**Ayrport now always runs with [Accounts](https://github.com/jagveerllc/accounts)**, which keeps sign-in, workspaces,
members and plans. Everything that ran without it is deleted, with the data it kept. There is no upgrade path from
an installation that kept its own workspaces.

- `Auth:Mode`, `Auth:LocalUser:*` and `Auth:Oidc:UseIdToken` are gone: people always sign in, with an access token. So
  are `Workspaces:Source`, `Workspaces:Product` (use `Instance:Id`), `Instance:Admission`, `Instance:InvitedSubjects`
  and `Instance:ApprovedSubjects`. The chart refuses `config.auth.mode`, `config.auth.localUser`,
  `config.auth.oidc.useIdToken`, `config.workspaces` and the `config.instance` admission values: remove them.
  `config.controlPlane.*` and its client secret are required.
- Creating, renaming, leaving and deleting teams, invitations, roles and ownership are in Accounts. Their pages and
  routes here are gone (`POST /api/workspaces`, `GET|PUT|DELETE /api/workspaces/{id}`, `.../members`,
  `.../invitations`, `.../leave`, `.../transfer-ownership`, `/api/invitations`), and so are an operator's publishing
  grants (`PUT /api/admin/workspaces/{id}/publishing`) and data deletion
  (`POST /api/admin/people/{subject}/data/delete`).
- `GET /api/workspaces` no longer has `externalId`: `id` is the workspace's id in Accounts. `/api/config` no longer has
  `auth.mode`, `auth.oidc.useIdToken` and `workspaces`.
- Sharing a game with one person is by invitation link only. `PUT .../people` with a subject is gone.
- Ayrport reads one version of what Accounts answers about a workspace, with every limit in it.
- Community profiles are gone, with their data: handles, bios, follows and blocks. Collections show no curator.
- `compose.oidc.yaml`, `compose.release.yaml`, the demo realm and `deploy/migration-inventory.sql` are gone. To run
  everything on one machine, use Accounts' development stack (README.md). The chart's guide for upgrading from 0.1.x
  is gone too.

- People who play without an account keep a game's settings between visits: the player stores them in the browser and
  reports `canPreferencesLocally`. The SDK's `preferences.load` and `preferences.update` work the same way for them.
- The game SDK, the Godot add-on, the Story tools, the upload scripts and the examples are under the Apache License
  2.0 now, so a game or story can include them whatever its own license. Ayrport itself stays AGPL-3.0-only.
- Lifting a moderation hold puts a title back as its publisher left it. One that was published is live again.
- Every refusal says why in one sentence, in the problem's `detail`, and the app shows it as it is. It used to be in
  `title`, which now only names the status.
- Creator studio offers everything needed to build: the game SDK and its types, the Godot add-on, the Story tools with
  their six starters, the desktop and pipeline uploaders, and a sample game that can be uploaded as it is.
- A refused upload says what is wrong and what to change in its `detail`, the same words in Studio, the upload scripts
  and the assistant tools. Studio keeps following an upload through a dropped connection.
- The desktop uploader accepts ordinary asset names such as `secret-door.png` and `forest.map`, and `--allow PATH`
  includes a file it would refuse.
- A game's request to Ayrport always gets an answer before the SDK stops waiting, and a room or live event connection
  that fails is reported once.
- A title's page in Creator studio starts with what is left before it can go live, each step a link to where it is done,
  and with its live link and next steps once it is. Builds, details, scores, gamelets, statistics and comments are in
  tabs. Long release IDs and hashes are gone from the page.
- Creator studio's title list shows the plan's limits next to what is used, with one link to upgrade. A new draft opens
  at once. Titles that went offline because the plan ended return in one step when it's back
  (`POST /api/workspaces/{id}/games/return`).
- A title's page shows its pictures right under Play. Likes, comments and achievement rates that would say nothing yet
  (none, or fewer than 10 players) are left out. "Page not found" keeps the header.
- An assistant's refusals use the same sentences as Studio's.
- The guide for assistants and API keys is [docs/agents.md](docs/agents.md) (it was `connectors.md`). The Stories
  rollout guide and its preflight script are gone: [Configuration](docs/configuration.md#stories) has the settings.
- `GET /api/workspaces/{id}/games` lists every kind of title. `?includeNative` is gone.
- The app runs on Angular 22 and the shared packages 0.1.0-rc.3. A read that fails with a server error is tried twice
  more, and a refusal about the plan links to where it can be changed. The upload bar shows progress again.

## 0.16.1 (2026-12-22)

- Building from source now gets the shared packages (0.1.0-rc.2) from a private registry instead of archives in the
  repository. Run `python3 -I cloudbuild/packages.py` before `npm ci`, a .NET restore or an image build
  (CONTRIBUTING.md). The published images and chart work as before.

## 0.16.0 (2026-12-22)

Ayrport now builds on versioned shared packages, with a few fixes to sign-in and consent. There are no changes to
settings, the API, the chart or the database schema.

- The design tokens, shared controls and shared app code (sign-in, footer, settings, community pages, workspace
  home) now come from two versioned packages, `@jagveerllc/design` and `@jagveerllc/platform`, and the shared backend code
  from the `Jagveer.Platform` .NET packages. The repository carries the exact archives (`spa/ayrport/vendor/`,
  `backend/vendor/`), so building from source needs no extra registry or token.
- Sign-in state is kept per identity provider and client, so installations that share an origin no longer disturb
  each other's sign-in. A sign-in that is under way during the upgrade still completes.
- A 401 ends the session only when it comes from the app's own API. Before, a 401 from any address did.
- Permission to measure a campaign belongs to the person who gave it. Someone else signing in on the same tab is
  asked again, and permission saved by an earlier version is dropped.
- Builds install exactly the locked .NET dependencies (`packages.lock.json`, restored with `--locked-mode`). After
  changing a dependency, run `dotnet restore` and commit the lock files.

## 0.15.0 (2026-12-22)

Ayrport gets optional community profiles, a light theme and private installations, and self-hosters can brand an
installation and switch features off.

- Community profiles: people who sign in through OIDC can choose a handle, a display name, a short bio and links under
  **Community profile** in the footer. A profile is private until its owner makes it public, and then only other
  signed-in members see it. People can follow, block and report each other, export their community data and withdraw
  the profile. Moderators and operators review the reports. `Features:community=false` turns it off and still lets
  people export or delete what they had.
- People can choose the System, Light or Dark theme in the footer. Dark stays the default. `Branding:Theme` changes
  the default and `Branding:AllowUserTheme=false` hides the choice.
- Operators can set the logo, favicon, social image, tagline, accent color and font (`Branding:*`), order or hide menu
  entries, add links and hide the app switcher or the "Powered by" line (`Navigation:*`, `Links:*`). In Helm these are
  `config.branding`, `config.navigation` and `config.links`. An invalid value stops startup and names the key.
- Feature switches (`Features:*`, all on by default): `community`, `apiKeys`, `teamCreation`, `connectors`,
  `publishing`, `processing`, `discovery`, `delivery` and `publicAccess`. A switched-off feature answers 404 or
  refuses its credentials, and existing keys can still be listed and revoked.
- One control plane can serve several Ayrport installations. Each has its own `Instance:Id`, database, browser client
  and service client. Leave `Instance:Id` unset on an existing installation. The database records the ID with the
  identity provider at startup and refuses a different one later.
- `Features:publicAccess=false` makes an installation private: the catalog, search, media and launches need a
  signed-in person who was admitted, and it is checked again on every request.
- The chart sets first sign-in rules and purchase mappings with `config.instance.*` and `config.commerce.resources`,
  for the API and the processing worker together. If you set these through `extraEnv` or `config.extraAppSettings`,
  move them in the same upgrade (the chart's README).
- The chart's images can be pinned by digest (`backend.image.digest`, `frontend.image.digest`).

## 0.14.0 (2026-12-21)

Self-hosters can control who joins, a game or story can need a purchase, and only a confirmed deletion retires a
workspace's games.

- Before upgrading, check that `Auth:Oidc:Authority` still names your existing issuer. The first OIDC start after the upgrade records
  it in the database (`IdentityAuthority`), and later starts refuse a different issuer before they serve requests or
  run jobs, because the same subject at another issuer can be another person ([self-hosting.md](docs/self-hosting.md)).
- With local workspaces, `Instance:Admission` is `open` (the default), `invite`, `approval` or `closed` for new people,
  with exact OIDC subjects (workspaces.md). Public games stay public, and
  the workspace screen explains a refused sign-in.
- With a control plane, an operator can map a game or story to a purchase (`Commerce:Resources:<publication id>`). Players
  then need a current purchase to open, launch or load it, and its page links to where to buy. Works without a mapping
  don't change, and editors can still preview.
- Retention asks the control plane for version 2 availability. A workspace's games retire only after the control plane has
  confirmed the deletion for 24 hours, never because of an outage, a suspension or an unknown workspace. Publishing rights
  can be permanent or have an end date.
- Ambiguous or duplicate answers from the control plane are refused instead of read as a grant.
- `deploy/migration-inventory.sql` lists local people, workspaces and memberships to compare before moving to a control
  plane.

## 0.13.0 (2026-12-21)

Stories can be published, discovered and read alongside games, behind four operator switches that start off.

- Operators can [enable Stories](docs/configuration.md#stories) alongside games. Readers can browse
  the Stories catalog, try an excerpt in Explore and continue without losing a bookmark.
- [Publish a story](docs/publishing.md#publish-a-story) using a custom web build or one of six
  editable templates. Studio and the API support private previews and individual excerpt reviews.
- Authors can mark spoilers in discussions. Publishers can appeal a moderation hold from Studio.

## 0.12.2 (2026-12-21)

Moderation holds cover a game's images and releases, and package checks match the gamelet routes and the exact
compression limit.

- A game suspended by moderation keeps its images and releases as they are: editors can still list images, but
  uploading, editing, reordering and deleting them answer 409 `game-suspended`, and so does removing a release
  ([media.md](docs/media.md), [contracts.md](docs/contracts.md)). A logo replacement still processing when the hold
  takes effect no longer replaces the current logo.
- Packages may not have files at or under `__gamelet`, which game hosts answer for gamelets
  (`package-reserved-name`), and an entry that expands even one byte past the 200:1 compression ratio is refused.
- The desktop uploader finds the game in a ZIP made with Finder's **Compress**: it ignores the top-level `__MACOSX`
  folder when locating `index.html`, as Ayrport does, but still checks those entries for credentials and uploads the
  original ZIP ([publishing.md](docs/publishing.md)).
- The SPA no longer ships Python bytecode next to the desktop uploader, and image builds leave out Python caches.

## 0.12.1 (2026-12-21)

Pages no longer fail or sign people out when a session ends, and rolling updates no longer drop requests.

- A request made while the app starts goes out as whoever is signed in once startup ends. Before, when the stored
  session turned out to be over, the request failed with "The signed-in account changed" before it reached the server,
  and Ayrport's games page showed "Games are unavailable right now". When a session can't be renewed for the moment
  (the identity provider unreachable, a laptop waking up), requests fail as network errors and the session is kept,
  instead of going out without a token, answering 401 and signing the person out.
- Helm chart: a stopping API or frontend pod keeps serving for `shutdownDelaySeconds` (20 s, a preStop sleep, on
  Kubernetes 1.30 and later) while the load balancer or ingress stops sending it requests, then gets SIGTERM;
  `terminationGracePeriodSeconds` (API 50, frontend 30) covers the wait and the shutdown after it. The chart refuses a
  grace period that doesn't outlast the wait, and 0 turns the wait off ([self-hosting.md](docs/self-hosting.md)). A
  new pod also has to stay ready for `minReadySeconds` (30) before an old one stops, so the load balancer is already
  sending it requests (a zone the Service had no pods in can take that long to join).

## 0.12.0 (2026-12-19)

Publishers can add short [gamelets](docs/gamelets.md) to a game, and players swipe through them in
**Explore**.

- Declare up to 20 challenges in the `gamelets` array of a v2 `ayrport-game.json`. Each one runs in
  the game's own `index.html`. [Publish gamelets](docs/publishing.md#publish-gamelets) from the studio
  or the API: preview a revision privately, then publish it once the game is public.
- **Explore** plays a shuffled feed of public challenges and moves on when a player swipes or finishes
  one. A signed-in player's first win of a challenge counts once and can unlock one of the game's
  achievements. Wins reported from the full game count too. Ayrport now opens on the Games catalog,
  and older links to a gamelet open it in Explore.
- A public game and its gamelets share one [discussion](docs/workspaces.md#game-discussion) with
  comments, replies, likes and reports. Publishers can hide comments or close the discussion, and
  moderators review reported comments.
- The JavaScript SDK's `Ayrport.game.gamelet` and the Godot add-on's `Ayrport.gamelet_slug` name the
  challenge to start. The Godot exporter writes the declarations from `project.godot`.
- The `GameletsAndDiscussion`, `ProjectGamelets` and `ServedGameLaunch` migrations add the new tables
  and columns.

## 0.11.0 (2026-12-19)

- Scripts can [set up a game](docs/agents.md#set-up-a-game-from-a-script) with a personal API key.
  Use `GET /api/api-keys/current` to find the key's workspace ID. Add logos and gallery images,
  configure scoreboards and define achievements with Write. Editing a published game also requires Publish.
- If a proxy limits request size, [upload a ZIP in parts](docs/publishing.md#upload-a-file-in-parts)
  of up to 8 MiB each. Ayrport checks the assembled ZIP's SHA-256 before processing it. If you lose
  the response, repeat the same completion request to retrieve the original upload.

## 0.10.0 (2026-12-19)

- On phones, games fill the screen. Open the Ayrport controls from a tab on either edge and
  move it to the other side if it covers a game control.
- Games using the [autosave slot](docs/game-services.md#saves) can resume a guest's progress in
  the same browser. The player shows when a checkpoint is saving, has been saved or failed to save.
- After the download, the player shows the game's first gallery illustration until the game is ready.
  Keyboard controls work without a click. If startup takes a while, choose **Show game** to see the game.
- Operators can [share approved libraries](docs/configuration.md#shared-libraries) across games so
  browsers can reuse a cached engine. Sharing is off by default. Only list JavaScript and WebAssembly
  files that can be distributed publicly.

## 0.9.2 (2026-12-19)

A refusal that shares a route's message, such as "Invalid game details", now names the arguments an
assistant has to fix.

## 0.9.1 (2026-12-19)

Clearer refusals for assistants, and optional campaign measurement for self-hosters who use it.

- When an assistant connection or MCP client sends a request that fails validation, the refusal says
  what to fix. A taken game slug suggests another one, since slugs are unique across Ayrport and a
  deleted game keeps its slug.
- Optional campaign measurement records a
  consented visitor's first verified use. It stays off unless it is fully configured, and it sends no
  account or content data.

## 0.9.0 (2026-12-19)

Create [API keys](docs/agents.md#api-keys) in the account menu for scripts and MCP clients.

- Each key works in one workspace and defaults to read-only access for 90 days. Add **Write** to
  upload builds and **Publish** to activate or publish a release, subject to your workspace role.
- The `PersonalApiKeys` migration adds the `ApiKeys` table. Existing CI upload tokens and OAuth
  connections keep working.
- Keys work on standalone servers. With sign-in disabled, everyone shares the local user's keys.

## 0.8.1 (2026-12-18)

Game sessions keep working when the game domain is on the Public Suffix List.

- Every HTTPS launch's session cookie is `Secure; SameSite=None; Partitioned`, also when the game domain is
  under the app's domain. Before, such launches used `SameSite=Lax`, which browsers neither set nor send once
  the game domain is a public suffix, so no game would load. Local HTTP launches keep `SameSite=Lax`.
  [Self-hosting](docs/self-hosting.md) names the list's main requirements.
- In Windows high contrast, pressed toggles and selected options show the system's selection colours.
- Refreshed .NET 10 SDK, ASP.NET and runtime base images.

## 0.8.0 (2026-12-17)

Fixes from the 16 Dec review: game services keep working past the delivery cap, and errors and settings are
more consistent.

- Saves, game services, scores, achievements and reports keep working when a workspace has used its monthly
  delivery; the catalog listing, game pages, launches and game files stop (429 `delivery-quota-exceeded`). The player answers every refused bridge request, so a
  game gets an error instead of a timeout.
- Problem bodies carry `type` (the code) as well as `code`. The 503 for an unreachable control plane is now
  `control-plane-unavailable` (was `account-not-ready`). Every code is listed in the docs.
- `Connectors:DisplayName` names the sign-in provider on the connect page (default: the issuer's host). The chart
  sets both with `config.connectors.issuer` and `config.connectors.displayName`, and `/api/config` adds
  `features.mcp`, `mcp` and `connectors.name`.
- The desktop helper is now `ayrport-desktop-upload.py`, and it takes the issuer from the server it uploads to.
- The chart and `compose.release.yaml` have no default image registry: set `global.imageRegistry` (and
  `image.repositoryPrefix`) or `AYRPORT_REGISTRY` and `AYRPORT_VERSION`.
- Packages can't use the paths game hosts answer themselves (`api/`, `mcp/`, `health/`,
  `.well-known/oauth-protected-resource`, `__launch`, `__session`).
- A moderation hold freezes scoreboards and achievements as well (409 `game-suspended`). Placing or lifting a hold
  needs an explicit `suspended` (400 `invalid-suspension`).
- Live-connection tickets have the same 43-character format as the other tokens. The Godot add-on gains
  `format_score` and refuses Web exports not named `index.html`.

## 0.7.0 (2026-12-16)

Studio checks what you reviewed before publishing, and listing edits detect conflicts.

- Listing edits now require the [state token](docs/contracts.md#game-page-details)
  from the Studio game response. Update the API and Studio together and reload
  older tabs. Studio keeps your edits on a conflict and asks before changing
  access to a live game.
- Studio checks the reviewed audience, build and listing when publishing.
  [API clients](docs/contracts.md#publication) must send the expected target.
  Release preview links retain the chosen build and explain shared saves.
- Preserve republication after delayed plan changes and recheck holds before
  removing builds. Recover interrupted copies and abandoned temporary objects.
- Validate optional manifests in the desktop helper. Bound workspace and
  release queries in the assistant connector.

## 0.6.0 (2026-12-14)

Publish games directly from Studio or connect an assistant to one Ayrport workspace.

- [Connect ChatGPT, Claude, Codex or Claude Code](docs/agents.md) to browse games, check releases
  and play counts, and upload a small web game from chat or a local build with the desktop helper.
  Publishing requires separate permission.
- Publishers can publish a validated build directly. New uploads to a live game stay private
  until the publisher activates them. Saved changes to a live listing take effect immediately.
- Moderators can find a game without waiting for a player report and take it offline across all
  releases. Lifting the hold leaves the game offline until its publisher republishes it.
- The review request, decision and moderator preview endpoints have been removed. Remove review
  steps from integrations. [Publish the game](docs/publishing.md#7-publish) from Studio or through
  an authorized assistant. CI upload tokens can activate a release but cannot publish a game.
- Apply the `RetirePublicationReviews` migration before starting the new API and worker. It expires
  moderator previews and lets release deletion clear obsolete review records. The Helm chart runs
  the migration automatically with `database.migrate: job`.

## 0.5.0 (2026-12-14)

More room to play on phones and quicker access to games and drafts.

- On phones, games fill the available space in portrait and landscape. Players can switch to the publisher’s
  original frame without restarting the game.
- Fixed a blank screen that could appear when entering fullscreen.
- The catalog puts game artwork and filters first. Use **Works on phones** to find games that publishers
  recommend for phones.
- Studio adds a shortcut to the draft form on small screens and accepts titles up to 200 characters
  when creating or editing a game.

## 0.4.1 (2026-12-13)

Workspace switching, dialog accessibility, error reporting and room connection fixes.

- Switching workspaces keeps you on Members or Settings when available and clears resource IDs, query parameters and fragments.
- Dialogs keep toast feedback accessible while the rest of the page is inert.
- Member, invitation, save and package actions report failures once. Optional retention notices fail silently and the invitation loading state has one announcement.
- Database failures during a room connection close the socket without retrying the ticket.
- The Helm chart omits the unused AI project setting from its defaults. Older shared values files still work.

## 0.4.0 (2026-12-13)

Hardened processing and delivery, partitioned game sessions and scoreboard title review. Apply the additive migration before the new API and worker.

- The web app remembers the selected workspace separately for each account, keeps sign-in retries on the
  requested page and supports keyboard navigation in the account and app menus.
- Switching teams clears pending forms and confirmations. Late responses cannot show another workspace’s
  members, invitations or upload token. The studio waits briefly for a new hosted account’s workspaces.
- Public scoreboard titles now go through game detail review. A moderator lock on player names survives self-service data deletion and ends with full account erasure.
- Game sessions work with partitioned cookies for cross-site HTTPS embeds. Game and personal save requests have separate rate limits, and the player distinguishes write contention from changes on another device.
- Fixed recent games on startup, game navigation, moderator access checks, and studio actions after publishing access changes. The app retries transient read failures once.
- Hardened package and media processing, worker egress, cluster certificate handling, deletion readiness and abandoned-upload cleanup. Processor Jobs support an optional Kubernetes RuntimeClass.
- Reduced database contention by moving control-plane calls outside transactions, batching entitlement checks and isolating worker duties. Budget one additional PostgreSQL connection per API replica for realtime events.
- Apply the additive database migration before starting the new API and worker. It tracks draft scoreboard titles and temporary media cleanup, and coordinates publishing checks across replicas. New retention periods remain opt-in.
