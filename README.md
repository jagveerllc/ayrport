# Ayrport

[![License: AGPL-3.0-only](https://img.shields.io/badge/license-AGPL--3.0--only-blue.svg)](LICENSE)

Publish an interactive multimedia work as one website. A still illustration, narrated poem,
film, music visualizer, game and branching story can share a single title, release and URL.

**[Open Ayrport](https://app.ayrport.com) · [Create in Studio](docs/native-studio.md) · [Publish](docs/publishing.md) · [Self-host](docs/self-hosting.md)**

> **Breaking change for operators.** This branch requires schema 3 releases and a coordinated
> content cutover. It has no converter for earlier releases. Follow the [cutover checklist](docs/artifact-api.md#cutover)
> before upgrading. Keep account, financial and moderation records separate from any content reset.

## What it does

- Edit source files, add assets, try examples and restore private project versions in [Studio](docs/native-studio.md).
  Manual editing and static tests need no model credentials. Optional [OpenCode assistance](docs/artifact-api.md#private-studio-assistance)
  proposes changes to selected text for review.
- Use the editable [Web](examples/web-starters/tidal-light) and [Godot](examples/godot-starters/README.md)
  projects or upload a [self-contained web export](docs/engines.md). Managed builds need a separate isolated worker.
- Check each upload in an isolated processor. Launch the verified site on a separate origin.
  Add [saves, scores, achievements or rooms](docs/game-services.md) with the optional SDK.
- Publish [free previews](docs/gamelets.md) and let people find your work through
  [categories, search and collections](docs/catalog.md). Configure [sales](docs/paid-artifacts.md) independently.
- Use [MCP or API keys](docs/agents.md) for external tools, with separate permission for editable project source.
- [Customize](docs/customize.md) branding, admission, labels and publishing entitlements.

## How it fits together

```mermaid
flowchart LR
  people([Players and publishers]) --> web[Web app<br>Angular]
  tools([Assistants, pipelines]) -- MCP, HTTP --> api
  web --> api[API<br>.NET]
  web -- frames, talks to --> game[An artifact<br>on an origin of its own]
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
- [Self-hosting](docs/self-hosting.md), [configuration](docs/configuration.md)
  and the [release contract](docs/artifacts.md).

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
