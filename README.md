# Ayrport

[![License: AGPL-3.0-only](https://img.shields.io/badge/license-AGPL--3.0--only-blue.svg)](LICENSE)

Ayrport is a self-hosted platform for **games, stories, poetry, graphics and music**.
Each installation chooses which media to accept. Web games and stories run on
isolated origins. The other formats use built-in readers and players.

[Make it your own](docs/customize.md) ·
[Start from a preset](charts/ayrport/examples/catalog/README.md) ·
[Publish a poem, graphics or music](docs/native-studio.md) ·
[Discover, save and collect](docs/catalog.md)

Publishers upload a web ZIP, preview it privately and choose an audience.
Games can use HTML and JavaScript, Godot or another engine's web export.
Stories can use the [Stories reader](sdk/stories/README.md) or a custom web
project. Players and readers own their cloud saves.

- **A studio for publishers**: upload a ZIP, follow its processing, keep
  several releases, preview privately, then publish to named people, your
  team, or everyone, and follow each game's daily plays and players; build
  pipelines upload and activate releases with an API key and the SDK's
  upload script ([SDK](sdk/README.md#publishing-from-a-build-pipeline))
- [Connect an assistant](docs/agents.md) such as ChatGPT, Claude or Gemini to save games, stories,
  poems, graphics and music from a chat as private drafts, and to publish them when you ask. Scripts use a [personal API key](docs/agents.md#api-keys) over MCP or HTTP.
- [Gamelets](docs/gamelets.md) let publishers attach up to 20 small, playable challenges to each
  game. Swipe through them in Explore, earn progress and join the same discussion as the full game.
- [Explore](docs/playing.md#explore) is one feed of every type of title: challenges, scenes, poems,
  graphics and music take turns, and people choose in their settings what they see.
- [Stories](docs/playing.md#read-stories) can appear alongside games on Home and
  in their own catalog. Try a scene in Explore, then return to your bookmark or follow
  the excerpt into the story. Operators can [turn stories on](docs/configuration.md#stories) in stages.
- **A catalog for players**: browse what is popular this week, new, recently
  updated or top rated, search every public game, narrow it by your own [labels](docs/labels.md) or to
  games that work on phones, like the ones you enjoy, pick up the ones you
  played recently from "Continue playing", and see each game's controls,
  scoreboards (and where you rank), and more games like it on its page
- **Untrusted packages stay untrusted**: every ZIP is checked by an isolated
  processor (a credential-free child process locally, a restricted Kubernetes
  Job in a cluster), and every launch gets a browser origin of its own, framed
  only by the app, with no access to the person's account
- **Fast loads**: every release is precompressed with Brotli when it is processed, so
  browsers download a Godot export's engine at about a quarter of its size, and only the bytes
  sent count toward the publisher's limit of monthly downloads
- **Game services** through a small JavaScript SDK: cloud saves with conflict
  detection, preferences, best scores, leaderboards, achievements, turn-based rooms and
  live events over WebSocket ([SDK](docs/game-services.md)), and settings for
  Unity, Godot, Phaser, Defold, Construct and GameMaker exports ([engine guide](docs/engines.md))
- **Moderation**: people report titles, comments and collections, and moderators
  [hide them or show them again](docs/workspaces.md#moderation) in Accounts, in one queue for every app
- **Game media**: a logo and a gallery per game, uploaded by publishers,
  converted to WebP by the isolated processor and visible when ready
  ([media](docs/media.md))
- **Workspaces**: a personal workspace for everyone and teams with Owner,
  Admin, Member and Viewer roles. [Accounts](https://github.com/jagveerllc/accounts)
  keeps them, with sign-in, plans, reports and what each may publish
  ([workspaces](docs/workspaces.md))
- Players can list, export and delete their own saves at any time

[Start playing](docs/getting-started.md) · [Playing and reading](docs/playing.md) · [Publish a game](docs/publishing.md) ·
[Publish a story](docs/publishing.md#publish-a-story) ·
[Integrate the SDK](sdk/README.md) · [Self-host Ayrport](docs/self-hosting.md)

This README describes `main`. For a tagged release, use the docs and SDK from
the same tag.

## Quick start

Ayrport signs people in and gets their workspaces from
[Accounts](https://github.com/jagveerllc/accounts), whose repository runs the whole
stack on one machine. Use Docker with Compose v2, Node.js 22.22.3+ (22.x) or 24.15+ (24.x), Python 3 and Chrome,
Edge or another Chromium-based browser.

```bash
git clone https://github.com/jagveerllc/accounts.git
git clone https://github.com/jagveerllc/ayrport.git
make -C accounts/dev up APPS=ayrport
make -C accounts/dev seed
make -C accounts/dev urls    # every address and login
```

The shared `@jagveer/*` and `Jagveer.Platform.*` packages come from a private registry
until they are published. Run `python3 -I cloudbuild/packages.py` in a fresh checkout
and again when its npm login has expired (an hour). The top of the script lists the
settings it needs. Do this in both repositories, and set `NPMRC="$HOME/.npmrc"` before `make`.

[Its guide](https://github.com/jagveerllc/accounts/blob/main/dev/README.md) lists what
it needs. Chromium-based browsers resolve every `*.localhost` name to your machine
and treat it as a secure context, which the games' own origins
(`g-l<launch id>.games.ayrport.localhost`) rely on.

Sign in to Ayrport as one of the test people whose plan includes publishing. Run
`python3 examples/web-game/package.py` in this repository, open **Creator studio**,
create a game and upload `examples/web-game/dist/rocket-run.zip`. Once the first
release is ready, select **Open private preview** and try
[Rocket Run](examples/web-game/README.md). You can do this before publishing.

## Install on Kubernetes

Use the chart in this checkout with images you build from the same revision.
From the repository root, replace the example registry with one you can push
to and your cluster can pull from. Choose a unique tag for each build. First run
`python3 -I cloudbuild/packages.py`, which the images need for the shared packages
([Quick start](#quick-start)).

```bash
registry=registry.example.org
tag=$(git rev-parse --short HEAD)
image() {
  name="$registry/project/images/ayrport-$1:$tag"; shift
  docker build --secret id=npmrc,src="$HOME/.npmrc" -t "$name" "$@" . && docker push "$name"
}
image backend -f docker/backend.Dockerfile
image processor -f docker/backend.Dockerfile --target processor
image frontend -f docker/frontend.Dockerfile
kubectl create namespace ayrport
kubectl -n ayrport create secret generic ayrport-secrets \
  --from-literal=database-password='<password>' \
  --from-literal=accounts-client-secret='<client secret>'
helm install ayrport ./charts/ayrport -n ayrport \
  --set-string global.imageRegistry="$registry",image.repositoryPrefix=project/images,image.tag="$tag" \
  --set externalDatabase.host='<postgres host>' \
  --set secrets.existingSecret=ayrport-secrets \
  --set config.accounts.url='https://account.example.com' \
  --set config.accounts.apiUrl='http://accounts-api.accounts.svc.cluster.local:8080' \
  --set config.accounts.issuer='https://id.example.com/realms/example'
```

Ayrport needs an external PostgreSQL reached over TLS, and Accounts. Publishing (private buckets and processor Jobs in a namespace of
their own) and game delivery (a wildcard game domain) are off until you turn
them on. Follow [docs/self-hosting.md](docs/self-hosting.md) for a production
install, and see [the chart's README](charts/ayrport/README.md).

The [Helm guide](docs/self-hosting.md#install-with-helm) also covers the
private OCI chart and image overrides. Set `processor.image` by digest when
enabling publishing.

## Configuration

Everything is configured at runtime through environment variables, Helm values
or an optional JSON file; nothing is baked into the images. The main switches:

| Setting | Options | Default |
|---|---|---|
| Accounts (`Accounts:*`) | its addresses, who signs people in, and the secret of Ayrport's client there | required |
| Storage (`Storage:Mode`) | `disabled`, `local` (Development only), `gcs` | `disabled`; compose uses `local` |
| Processing (`Processing:Mode`) | `disabled`, `local` (Development only), `job` | `disabled`; compose uses `local` |
| Game delivery (`GameDelivery:*`) | off, or a root domain for every game origin | off; compose uses `games.ayrport.localhost` |
| [Stories](docs/configuration.md#stories) (`Stories:*`) | uploads, reading, discovery and excerpts | off in Compose and Helm |
| Links (`Links:*`) | documentation, support, terms, privacy and more, in the footer | none |

See [docs/configuration.md](docs/configuration.md) for Ayrport's own settings and
[docs/shared-settings.md](docs/shared-settings.md) for those every app has, with the Helm value and secret key of each.

## Development

[CONTRIBUTING.md](CONTRIBUTING.md) covers the development setup, tests, CI and releases. The contracts
between the parts, and with games, are in [docs/contracts.md](docs/contracts.md).

## Security

Please report vulnerabilities privately as described in
[SECURITY.md](SECURITY.md).

## License

Copyright (C) 2026 The Ayrport Authors.
SPDX-License-Identifier: `AGPL-3.0-only`

Ayrport is licensed under the [GNU Affero General Public License, version 3
only](LICENSE) (not "or any later version"); see [NOTICE](NOTICE). If you run
a modified version as a network service, the AGPL requires you to offer its
source code to the service's users. The [game SDK](sdk/) and the
[examples](examples/) are under the [Apache License 2.0](sdk/LICENSE) instead, so
you can include them in a game under any license. Games published on an Ayrport
keep their publishers' own licenses.
