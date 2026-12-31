# CLAUDE.md

Guidance for coding agents working in this repository.

## Overview

Ayrport publishes and plays works in the Ayrport format: games, stories, poems, graphics and music, each one
`.ayr` file. A publisher uploads one to a workspace, or makes it in Studio; an isolated processor checks it; the publisher previews it, picks an audience (private, named people, the
team, or public) and publishes. Each launch runs on an origin of its own, framed by the app, and uses game services
(saves, preferences, scores, achievements, rooms, live events) through a `postMessage` bridge the app checks. People,
workspaces, members and plans live in Accounts, a separate service every installation needs. AGPL-3.0-only;
`examples/` is Apache-2.0.

## Layout

```text
backend/              .NET 10 solution
  Ayrport.Api/           Endpoints/, options and validators, game delivery, storage and background workers, Mcp/
  Ayrport.Application/   MediatR handlers and validators, with the interfaces they use
  Ayrport.Domain/        Entities and access models
  Ayrport.Infrastructure/ AyrportDbContext, migrations, stores, the questions to Accounts (Accounts/)
  Ayrport.Format/        Reads .ayr files as the format's specification says, for the upload API and the isolated check
  Ayrport.Processor/     The package and media processor: a child process (development) or a Kubernetes Job
  Ayrport.Tests/         xUnit; database tests need AYRPORT_TEST_POSTGRES
spa/ayrport/         Angular SPA: core/ (auth, config, the player and work-services bridges), features/, layouts/, shared/
examples/             rocket-run/ (the sample game as an .ayr project) and labels.json. What a title calls, and the command that packs
                      and publishes files, are in the format's repository
test/e2e/             Playwright scenarios against the Compose stack; test/load/ measures the catalog
docker/, compose.yaml, charts/ayrport/, cloudbuild/    images, the local stack, the Helm chart, CI and releases
docs/                 User guides, and contracts.md (the interfaces between the parts and with games)
```

## Commands

```bash
./test.sh                                   # backend, SPA, SDK, chart and Compose checks
docker compose up -d --wait postgres        # localhost:5436; then, for the database tests:
AYRPORT_TEST_POSTGRES='Host=localhost;Port=5436;Database=ayrport_test;Username=ayrport;Password=ayrport' \
  dotnet test backend/Ayrport.slnx
(cd spa/ayrport && npm ci && npm run lint && npm run typecheck && npm test -- --watch=false && npm run build)
(cd spa/ayrport && npm run downloads)       # after a change of the sample: public/sdk has it packed
backend/scripts/add-migration.sh <Name>     # one DbContext; check-migrations.sh fails on a model change without one
test/e2e/run.sh                             # every scenario on its own stack; -- <playwright args> for one
charts/ayrport/ci/template-assertions.sh   # after a chart change, with helm lint of each ci/*-values.yaml
```

To run Ayrport: the stand-in for Accounts, `dotnet run` and `npm start` (CONTRIBUTING.md). CI runs the end-to-end
scenarios on every push to `main`: run them before one that changes behaviour, and
`specs/stack/accessibility.spec.ts` after any UI change.

## How it works

- One backend image runs as the API and, with `Processing:WorkerEnabled`, as the processing worker. The API owns
  retention, cleanup, the Accounts feeds and live events (one unpooled PostgreSQL LISTEN connection per replica).
- **Accounts** (`Infrastructure/Accounts`, docs/workspaces.md): roles, publishing rights and limits are asked on
  every check and never cached as a grant. Two feeds take games offline when a right is lost and erase deleted people.
- **Publishing**: an upload is stored, processed in isolation (`HostedProcessingWorker` creates one Job with two signed
  URLs), and verified again by trusted code before it commits an immutable release. Media and audio take the same path.
- **Delivery**: a launch returns a one-use, 60-second ticket for `g-l<launch id>.<WorkDelivery:RootDomain>`, exchanged
  there for a session that Ayrport's service worker sends along, or else a host-only cookie. Every file request rechecks access.
- **Settings the SPA needs** come from `GET /api/config` at startup; it has none at build time.
- API keys reach only the routes that opt in (`AllowKeys`). A new MCP tool or
  route needs a review: scope it to the grant's workspace, never expose storage credentials or player data.

## Conventions

- **Backend**: a `sealed record` command or query with its handler and validator in one file under `Application`. An
  endpoint binds, sends and maps the outcome to HTTP. The handler owns access checks and rules, through interfaces
  implemented in Infrastructure. A validator runs first, so it holds only checks that reveal nothing about a game the
  caller may not see.
- **Errors** are `ApiProblems.Problem(status, code, title)` with a stable `code` listed in docs
  (`ProblemCodesDocumentedTests`). What a caller may not see is a 404. A failing Accounts call is 503, never a grant.
- **Settings** are typed options with a validator, registered with `ValidateOnStart`. A new one needs a default that
  keeps startup working, docs/configuration.md, the chart (`values.yaml`, `values.schema.json`, `_helpers.tpl`, an
  assertion) and, for a secret, a key in the chart Secret.
- **Frontend**: standalone components, signals, `@if`/`@for`, imports through `@/`. Use `AuthService`, never a provider
  SDK. Show a link only when it is set. Texts on players' pages are marked for translation (CONTRIBUTING.md,
  "Translations"); Studio stays in English. The CSP is strict: new origins go through the `CSP_*` variables.
- **Shared code** is in the shared packages' repository: design, Angular and .NET packages, and the originals of the build
  scripts, lint rules and image digests that are copied here. Change it there. Its `CLAUDE.md` and `docs/standards.md`
  say what belongs there and how to upgrade.
- **Docs**: keep them in step with behaviour. A page in `docs/` starts with `title` and a quoted `description`, nothing
  else, and has no `# Title`. Releases are tags `vX.Y.Z` on `main` with a CHANGELOG.md section.

## Game isolation (never weaken it)

- Uploaded packages are untrusted. The API never unpacks them; only the processor does, without credentials, in a
  namespace of its own with no Kubernetes token, Secret or identity and a digest-pinned image. Its only access is its
  two signed URLs.
- Every launch has its own origin, never the app's host or a parent of it. Game hosts serve only the launched release's
  files and refuse the API, health endpoints and every service worker but Ayrport's own. Nothing on the app's origin has a type a game controls.
- A game never gets the person's token or another game's data. The bridge checks exact origin, frame, nonce, method and
  payload, and makes every API call itself. Tickets are one-use; cookies are host-only; only the app may frame a game.
- Access is rechecked on every request: audience, moderation, an active publishing right (its end is exclusive). When
  Accounts can't answer, refuse. Only the first page of public collections and the sitemap are shared for a while
  (docs/contracts.md), and only with questions of a few exact values: a kept answer has nothing of one person's in it.

## Don'ts

- Nothing specific to one hosted deployment: no company names, domains, cloud project ids, prices, plan ids or secrets.
  Only the README's links to the running app, TRADEMARKS.md, NOTICE and `Links:Source` name the company or its addresses.
- No billing, payment providers or marketing pages.
- Don't commit `.env`, `config/appsettings.extra.json` or `data/`. Keep `appsettings.Development.json` free of secrets.
- Don't require an optional integration at startup.
