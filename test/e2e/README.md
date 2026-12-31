# End-to-end tests

Scenarios that drive the real stack (the frontend's nginx, the API with its local package and media processor,
PostgreSQL and a stand-in for Accounts) in Playwright's headless Chromium, through the app's pages where a
person would act and through the API and the database for setup and for what a browser can't show. CI runs all of
them, and lints and typechecks them.

## Browser checks without Compose

CI runs `specs/browser` against the built SPA with per-test API fixtures. Run these checks from the repository root with Node.js 22.22.3+ (22.x) or 24.15+ (24.x).

```sh
(cd spa/ayrport && npm ci && npm run build)
(cd test/e2e && npm ci && npx playwright install chromium && npm run browser)
```

These checks use loopback port 18074 (override with `BROWSER_PORT`). Failures preserve screenshots and traces under
`test/e2e/test-results/browser` locally or `ci-reports/browser` in Cloud Build. Keep the Playwright image in
`cloudbuild/ci.yaml` aligned with the package version.

After a change of the player, the history or a frame's rights, run them in the other engines too, for example in Playwright's own image of the same
version. A few tests send Chromium's own touches or look at its list of rights, and fail there:

```sh
npm run browser -- --browser firefox specs/browser/player.spec.ts specs/browser/going-back.spec.ts specs/browser/explore.spec.ts
```

## Run it

From the repository root, with Docker (Compose v2) and Node.js 22.22.3+ (22.x) or 24.15+ (24.x):

```bash
test/e2e/run.sh
```

The runner installs the web app's packages (they bring the stand-in for Accounts and what packs `.ayr` files) and the test tools once. It
starts the stack, waits until it is healthy and runs the specs. It stops the stack and removes its volumes even when a spec fails or
you press Ctrl-C.

A cold image build takes several minutes. Much of a run waits out the backend's rate limits (below).
An error in the server's log fails the run too, even when every spec passed (`lib/server-errors.ts`).

```bash
test/e2e/run.sh -- specs/stack/publish.spec.ts -g "replacement"   # arguments after -- go to Playwright
E2E_FILES=~/works test/e2e/run.sh -- specs/stack/files.spec.ts    # your own .ayr files, from the upload to a player
test/e2e/run.sh --keep                     # leave the stack up afterwards; test/e2e/run.sh --down stops it
(cd test/e2e && npx playwright show-report)    # the last run
```

With a kept stack, specs run directly too: `cd test/e2e && npx playwright test specs/stack/saves.spec.ts` (with the
same `COMPOSE_PROJECT_NAME`, `COMPOSE_FILE` and ports in the environment). Names carry a run suffix (`E2E_RUN`), so the
specs can run again on it.

### Environment

| Variable | Default | |
|---|---|---|
| `COMPOSE_PROJECT_NAME` | `ayrport-e2e` | the stack's containers, volumes and network; specs use it for `docker exec` (psql) and `docker pause` |
| `HTTP_PORT` | `18061` | the app, `http://app.ayrport.localhost:$HTTP_PORT`, and every game origin, `http://g-l<launch>.games.example.localhost:$HTTP_PORT` |
| `WORK_ROOT_DOMAIN` | `games.example.localhost` | the domain of all works, another site than the app's as in production |
| `POSTGRES_PORT`, `ACCOUNTS_PORT` | `18062`, `18063` | published on 127.0.0.1 only |
| `E2E_RUN` | a timestamp suffix | names this run's workspaces and games |
| `E2E_IMAGE_PREFIX` | `ayrport-e2e` | the test stack's image names (`<prefix>-backend:local`, `<prefix>-frontend:local`), so two test stacks on one machine don't replace each other's |
| `E2E_FILES` | none | a folder: `files` takes each `.ayr` file in it from the upload to a player and back to a file, instead of the sample |
| `BROWSER_EXECUTABLE` | Playwright's Chromium | another Chromium to run the specs in |
| `E2E_BROWSERS` | none | `firefox` runs every spec in Firefox too |

Chromium resolves every `*.localhost` name to this machine and treats it as a secure context, which the plain-HTTP game
origins rely on. The suite's own API calls (Node) need `app.ayrport.localhost` to resolve to 127.0.0.1 as well; macOS
and systemd-resolved do that, and elsewhere a line in `/etc/hosts` does. Its requests to game origins connect to
127.0.0.1 directly and only name the host (`lib/http.ts`).

## What's here

| File | |
|---|---|
| `run.sh` | the one command above |
| `compose.e2e.yaml` | on top of `compose.yaml`: the stand-in for Accounts, the backend's settings for it, 30-day retention, and image names of its own (`ayrport-e2e-*:local`), so a test stack never replaces another stack's images |
| `lib/` | the API client, the stand-in for Accounts, sign-in, game delivery without a browser, the player page, `.ayr` files (from `examples/rocket-run` or a few lines of HTML) and images for the specs, the stack's containers and the rate-limit pacing |
| `specs/stack/`, `specs/browser/` | the scenarios, and the browser checks without Compose |

### Accounts and people

The stand-in is [`@jagveerllc/platform`'s `test-accounts`](https://github.com/jagveerllc/packages/blob/main/packages/platform/test-accounts/README.md):
it signs anyone in by username, without a password, and answers what Ayrport asks Accounts. `lib/accounts.ts` makes
people, Teams, plans, outages and moderators' decisions through its test API. The specs use `publisher`, `member`,
`viewer`, `friend`, `stranger`, `player` and `demo` (`Operator:Subjects`, who may open hidden titles and chooses the featured ones); each has the
verified email `<username>@example.test`. Browser sessions are saved per person in `test-results/.state/`.

### Rate limits

The backend's rate limits are fixed (`RateLimits.cs`): 30 launches, 30 `/__ayr/…/session` redemptions (counted for the launch's
player) and 30 WebSocket handshakes (counted for the ticket's player) a minute per
signed-in subject, or per client address for an anonymous caller (an anonymous launch's redemption counts for its
address), and 20 media uploads per person. The stack takes 100 `.ayr` files a minute (`Processing__UploadsPerMinute`); browsing (the catalog and game details) and images are token buckets of 120
and 600 per caller, and game files of 2,000 per launch and 10,000 per launch's player, which the suite doesn't come
near. Every request of the suite reaches nginx from Docker's gateway
address, so `lib/pace.ts` keeps one sliding one-minute log per policy for every user (in `test-results/.state/pace.json`)
and waits before a call would exceed it; a launch and its redemption share the `launch` log, and a browser launch is
counted before the page starts it. That is stricter than the backend is for signed-in calls, and the waiting is most of
a run's time.

### Scenarios

| Spec | Covers |
|---|---|
| `accessibility` | axe (WCAG 2.2 A and AA, best practices) on every page a publisher reaches, menus and comments open, the player with a game running, and a phone width, in both themes; serious and critical violations fail, and so does a page wider than a window of 667 px |
| `accounts` | the workspace list, roles and switcher from Accounts; publishing with a plan, and roles resolved on every request; a lost right (402, games not served); a `serving_lost` event taking a public game offline, and a restored right not republishing it; everything failing closed while Accounts answers 503 or doesn't answer, with saves still working; `product` on every question; a deleted account blocked, then erased |
| `artifact-preview` | a preview in Explore from the moment its title is public: paused, started again at another address, gone on from in the whole title, turned off by its maker |
| `artifact-test` | a draft opened at an address of its own, taken back, and made a version that isn't active |
| `artifact-workspace` | the Studio editor: create, edit, test, save and restore a version; two editors on one draft |
| `ask` | from an idea to a plan, a first version and a change with the stand-in for the AI model (`lib/model.mjs`); undone and brought back; what a request used, and one that fails and costs nothing |
| `audiences` | a Team's game set to Private, People, Team and Public in turn, for its Owner, a Member, a Viewer, a named person, an unrelated person and a visitor: details, images, launches and previews; editing rights by role; an expired grant |
| `auth` | sign-in and back; sign-out ends the session at Accounts too; a protected page returns after sign-in, also when Accounts ended the session; 401 without a valid token |
| `drafts` | a repeated request to create making one title; a draft that only editors see; a version from elsewhere refusing one that was made without it |
| `explore` | the feed: followed creators only, nothing twice, mature themes on request, a challenge won |
| `files` | an `.ayr` file from the upload to the catalog, the player, a preview in Explore and back to the same file; each of its files served, and nothing else |
| `isolation` | an origin per launch; one-use, expiring tickets; cookies and tickets refused on another launch's host; no app token or cookie on a game origin; `/api`, `/health` and service workers refused there; the content CSP, and another site unable to frame a game; HEAD and Range |
| `jams` | a jam that an operator announces, a creator enters and a player votes in, until everyone sees the result |
| `labels` | a title labelled in the Studio from the instance's own labels and found by them; an unknown label refused |
| `media` | a logo and a screenshot added in the studio and shown on the preview and public pages; caching and HEAD; every kind of refused image leaving nothing behind; a hidden game's images |
| `moderation` | a player reports a game, and the report reaches Accounts; once a moderator hides it nobody plays it, open sessions included, and only an operator opens it; shown again, it is back as it was |
| `network` | every way out of a page tried inside a running game against a listener on this machine: requests, sockets, direct calls, hints, workers, frames and leaving the page reach nothing, and the game's own files still load |
| `notifications` | a comment that reaches the publisher, and the answer that reaches its author |
| `pipeline` | an API key shown once; the format's `ayrport publish` sending a new version with it, and a new title for everybody; revoked |
| `player-data` | Your data: deleting with the email typed again; saves, open sessions and shares gone at once, others' data kept, a repeat finding nothing |
| `profiles` | someone without a handle is refused publishing for everyone, chooses one at Accounts and comes back; a maker's page, a Team's too once it has something public; following, comments under a handle, a name on a scoreboard; a block hides what both made from each other |
| `publish` | create, upload, preview, publish to Public, play signed in and out, then activate a replacement while existing sessions keep their release; addresses from before redirected to the catalog |
| `retention` | the file of each version for editors only; the dates an inactive release and a lapsed workspace's builds go |
| `saves` | a game that goes on where it was, and two windows that both save; My saves: export and delete, also after a game goes offline |
| `services` | two players in one room: durable turns, live events both ways, scores; one loses access mid-session |
| `share-invitations` | an invitation link for an address nobody has signed in with, opened signed out, accepted once and played; refused to others; revoked by id; a withdrawn link |
| `statistics` | a play from a card on another site in the game's studio: where it came from, how long it was, on what, and a script error |

Not covered: WebKit, which doesn't load the stack's plain-HTTP game origins (production serves them over HTTPS);
third-party cookie rules (the stack keeps the app and the games on one registrable domain); processing as Kubernetes Jobs with Cloud Storage; and TLS game origins. Headless
Firefox has no WebGL 2 without a GPU, so Godot games in `E2E_FILES` don't start in it.
