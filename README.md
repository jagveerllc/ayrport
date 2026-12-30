# Ayrport

[![License: AGPL-3.0-only](https://img.shields.io/badge/license-AGPL--3.0--only-blue.svg)](LICENSE)

Create and share **games, stories, poems, graphics and music** in the browser.
[Start in Creator Studio](docs/native-studio.md) or upload a web build. Try it in private,
then share it with friends, your team or everyone.

**[Open Ayrport](https://app.ayrport.com) · [Website](https://ayrport.com) · [Publish a game](docs/publishing.md) · [Run it yourself](#run-it-on-your-computer)**

![Ayrport's home page, which asks "Where to?" above a featured game and a featured story.](.github/screenshot.webp)

## What it does

- **Create in Studio.** Write a branching story, revise a poem, design a game, draw artwork
  or mix a track. Workspace editors can reopen private drafts and review a version before
  it goes live. The [operator chooses which tools to enable](docs/configuration.md).
  Manual editing works without an AI provider.
- **Takes any web game**: HTML and JavaScript, Godot, Unity or another engine's web export, as one ZIP
  ([engines](docs/engines.md)).
- **Keeps it apart**: an isolated processor checks each upload, and each launch runs on an origin of its own that can't reach
  the player's account.
- **Gives games services** through a small SDK: cloud saves, leaderboards, achievements, rooms and live events
  ([SDK](sdk/README.md)).
- **Shows other work too**: [stories](docs/publishing.md#publish-a-story) with narration, and
  [poems, graphics and music](docs/native-studio.md) with readers and players built in.
- **Helps people find it**: search, labels, collections, and Explore, one feed of short challenges and scenes to try
  ([playing](docs/playing.md)).
- **Publishes from anywhere**: Creator studio, a [build pipeline](sdk/README.md#publishing-from-a-build-pipeline), or an
  [assistant](docs/agents.md) such as ChatGPT, Claude or Gemini.
- **Becomes your own**: choose the kinds of work, the name, the look and what you charge for ([customize](docs/customize.md)).

## How it fits together

```mermaid
flowchart LR
  people([Players and publishers]) --> web[Web app<br>Angular]
  tools([Assistants, pipelines]) -- MCP, HTTP --> api
  web --> api[API<br>.NET]
  web -- frames, talks to --> game[A game or story<br>on an origin of its own]
  api -- files --> game
  worker[Worker<br>.NET] --> job[Processor<br>one isolated job per upload]
  api & worker --> db[(PostgreSQL)]
  api & job --> files[(File storage)]
  api --> accounts[Accounts<br>sign-in, teams, plans]
```

## Run it on your computer

You need Docker with Compose v2, Make and Node.js 22.22.3+ (22.x) or 24.15+ (24.x), and Python 3 for the sample game. Ayrport runs next to
[Accounts](https://github.com/jagveerllc/accounts), which signs people in and keeps their teams and plans, so its
repository starts both:

```bash
git clone https://github.com/jagveerllc/accounts.git
git clone https://github.com/jagveerllc/ayrport.git
make -C accounts/dev up APPS=ayrport    # builds everything from source, so the first time takes a while
make -C accounts/dev seed            # people, a team and plans
```

Open <http://localhost:17640> and sign in as `alice@example.com` with the password `dev-password-alice`.
Then publish something. This makes a ZIP of [a small game](examples/web-game/README.md):

```bash
python3 ayrport/examples/web-game/package.py
```

In **Studio**, create a draft and upload `ayrport/examples/web-game/dist/rocket-run.zip`. When it is ready, choose **Open
private preview** and play. Use Chrome, Edge or another Chromium browser, because games run on `*.localhost` addresses.

`make -C accounts/dev down` stops it and keeps the data.

## Read on

- [Getting started](docs/getting-started.md), for players and publishers.
- [Self-hosting](docs/self-hosting.md) on Kubernetes, [ready-made catalogs](charts/ayrport/examples/catalog/README.md) to start
  from and [every setting](docs/configuration.md).
- [How the parts talk to each other](docs/contracts.md), and with games.
- [Changelog](CHANGELOG.md): what changed in each release. [Upgrades](docs/self-hosting.md#upgrades-and-migrations) says how to take one.
- [Contributing](CONTRIBUTING.md): the development setup, the tests and how to send a change.
- [Security](SECURITY.md): how to report a vulnerability in private. Fixes go into the latest release.

## License

Ayrport is free software under the [GNU Affero General Public License, version 3 only](LICENSE) ([NOTICE](NOTICE)). You may run
it, change it and charge for it. If people use your changed version over a network, offer them its source code: the
**Source code** link in the footer is there for that ([setting](docs/shared-settings.md)). The parts it shares with other apps
are in [packages](https://github.com/jagveerllc/packages), under the same license. The [SDK](sdk/) and
the [examples](examples/) are under the [Apache License 2.0](sdk/LICENSE) instead, so you can put them in a game under any
license. What people publish keeps its own license.

The name and the logo aren't covered by the license. [TRADEMARKS.md](TRADEMARKS.md) says how you may use them.
