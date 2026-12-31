---
title: Self-hosting Ayrport
description: "Run Ayrport on Kubernetes with the Helm chart: Accounts, sign-in, storage, processing, game origins and operations."
---

This guide runs Ayrport for real people on Kubernetes with the Helm chart.
Ayrport needs a running [Accounts](https://github.com/jagveerllc/accounts), which
signs people in and keeps their workspaces, plans and reports: install it first with
its own charts. To try everything together on one machine,
see [Running on one machine](#running-on-one-machine).

[Make an Ayrport your own](customize.md) covers what yours offers, how it looks and what it charges for.
See [Shared settings](shared-settings.md) and [Configuration](configuration.md) for the settings and
[Workspaces](workspaces.md) for publishing rights.

- [Components](#components)
- [One file for the whole installation](#one-file-for-the-whole-installation)
- [Install with Helm](#install-with-helm)
- [Production checklist](#production-checklist)
- [Database](#database)
- [Secrets](#secrets)
- [Accounts](#accounts)
- [Exposing the app](#exposing-the-app)
  - [Check public pages](#check-public-pages)
- [Game delivery](#game-delivery)
- [Publishing](#publishing)
- [Network policies](#network-policies)
- [Google Analytics](#google-analytics)
- [Backups](#backups)
- [Deleting a person's data](#deleting-a-persons-data)
- [Retention](#retention)
- [Monitoring](#monitoring)
- [Upgrades and migrations](#upgrades-and-migrations)
- [Limits worth knowing](#limits-worth-knowing)
- [Running on one machine](#running-on-one-machine)
- [External profile images](#external-profile-images)

## Release prerequisites

An installation from before 0.60.0 follows [Upgrade to 0.60.0](#upgrade-to-0600) instead.

1. Install Accounts, storage, PostgreSQL, wildcard delivery and the matching trusted processor.
   Use the same release for the app, workers, processor and migrations.
2. Start with [manual Studio](configuration.md#game-projects). No provider credentials are needed.
   Test an editable draft, restore it and verify a private and a public launch.
3. Add [managed builds](../deploy/artifact-builds/README.md) only after proving job isolation.
   External builds remain available without a builder. Confirm which single-threaded web
   exports work in the target browsers.
4. Keep [AI in Studio](configuration.md#ai-in-studio), [media jobs](configuration.md#private-media) and paid publication
   off until the [checks](operations.md#turn-features-on-one-at-a-time) of each pass. For sales
   configure and test [delivery checks](paid-artifacts.md#configuration-and-activation) in both services.

## Components

| Component | Image | What it does |
|---|---|---|
| API | `ayrport-backend` | The HTTP API, and the files of every game origin. Runs the migrations (in the chart's hook Job), retention and the readers of [Accounts' feeds](workspaces.md#accounts) |
| Web app | `ayrport-frontend` | nginx serving the Angular SPA, with a strict Content-Security-Policy |
| Processing worker | `ayrport-backend` | Optional, one replica. Creates one processor Job per upload, verifies its output and commits the release. The only pod with a Kubernetes token |
| Processor Jobs | `ayrport-processor` | One for each uploaded file or picture, in a namespace of their own. Check the `.ayr` file or make the picture's sizes, with signed URLs |
| PostgreSQL | yours | Everything but the game files: games, releases, saves, scores, rooms, usage |
| Accounts | [its own](https://github.com/jagveerllc/accounts) | Sign-in, workspaces, members, plans, publishing rights, reports and connections to assistants |
| Object storage | Google Cloud Storage | Upload staging, protected project assets and verified release files in private storage |

Game services (cloud saves, scores, rooms, live events) run in the API. Their
live events use PostgreSQL `LISTEN`/`NOTIFY`, which costs one database
connection per API replica on top of its pool.

## One file for the whole installation

Accounts has a script that writes most of the configuration for you [from one JSON file](shared-settings.md#one-file-for-the-whole-installation):
the Helm values, the plans, and lists of the databases and secrets that you create yourself. One installation can run several Ayrports
that share people, sign-in and plans, each with its own titles, database and address.

Start from `deploy/installation.ayrport.example.json` in a checkout of Accounts, which has seven Ayrports to choose from. The settings
under `config` in [Make an Ayrport your own](customize.md) go into the `config` of its entry. Only the labels and `frontend` go into a
values file of your own, which you give Helm as well.

You still [build the images](#install-with-helm) and set up [game delivery](#game-delivery) and [publishing](#publishing) as below.
The Compose file that the script also writes runs everything on a single server. In production, uploads need an isolated processor. Use local processing only in development.

## Install with Helm

You need Kubernetes 1.27+, Helm 3.8+, PostgreSQL 16+ reachable over TLS and
[Accounts](#accounts) with Ayrport registered there.

From the Ayrport repository root, build the three images from the same revision
as the chart. Sign in to your registry and replace the example host and project path.
The chart has no default registry: `global.imageRegistry` is required.

```sh
(
  set -e
  registry=registry.example.org
  tag=$(git rev-parse --short HEAD)
  image() {
    name="$registry/project/images/ayrport-$1:$tag"; shift
    docker build -t "$name" "$@" .
    docker push "$name"
  }
  image backend -f docker/backend.Dockerfile
  image processor -f docker/backend.Dockerfile --target processor
  image frontend -f docker/frontend.Dockerfile
  printf 'Image tag: %s\n' "$tag"
)
```

Use the same registry, repository prefix and tag in `values.yaml`. Give the cluster
pull access, for example with `global.imagePullSecrets` in the app namespace.

```sh
kubectl create namespace ayrport
kubectl -n ayrport create secret generic ayrport-secrets \
  --from-literal=database-password='<password>' \
  --from-literal=accounts-client-secret='<secret of the client ayrport-service>'
```

A minimal `values.yaml`:

```yaml
global:
  imageRegistry: registry.example.org
image:
  repositoryPrefix: project/images
  tag: "<your image tag>"
config:
  publicUrl: https://ayrport.example.com
  accounts:
    url: https://account.example.com
    apiUrl: http://accounts-api.accounts.svc.cluster.local:8080
    issuer: https://id.example.com/realms/example
  links:
    terms: https://example.com/terms
    privacy: https://example.com/privacy
    support: mailto:help@example.com
  # Your ingress controller's addresses (here its pod network), so rate limits
  # see each client's address rather than the proxy's.
  forwardedHeaders:
    knownNetworks: [10.0.0.0/8]
postgresql:
  enabled: false
externalDatabase:
  host: postgres.example.internal
  sslMode: VerifyFull
secrets:
  existingSecret: ayrport-secrets
ingress:
  enabled: true
  className: nginx
  annotations:
    nginx.ingress.kubernetes.io/proxy-body-size: 257m
  hosts: [ayrport.example.com]
  tls:
    - secretName: ayrport-tls
      hosts: [ayrport.example.com]
networkPolicy:
  ingressFrom:
    - namespaceSelector:
        matchLabels:
          kubernetes.io/metadata.name: ingress-nginx
```

```sh
helm install ayrport ./charts/ayrport -n ayrport -f values.yaml
helm test ayrport -n ayrport
```

Cloud Build publishes `linux/amd64` images to a private registry under
`$REGISTRY/images` and the packaged chart under `$REGISTRY/charts`. If you
have access, authenticate Helm to the registry host and use this install
command instead. Omit `image.tag` to use the chart's `appVersion`. Keep the
source, images and chart at one version.

```sh
REGISTRY=registry.example.org/project
export AYRPORT_VERSION=X.Y.Z
git switch --detach "v$AYRPORT_VERSION"
helm install ayrport "oci://$REGISTRY/charts/ayrport" --version "$AYRPORT_VERSION" -n ayrport -f values.yaml
```

The chart refuses values it knows can't work and lists what it needs in its
notes. To launch any artifact, configure [game delivery](#game-delivery)
and [publishing](#publishing).

## Production checklist

- [ ] PostgreSQL of your own (`postgresql.enabled: false`) with TLS (`externalDatabase.sslMode`
      `VerifyFull` where you can), backups and a tested restore.
- [ ] Accounts and a staffed [report queue](workspaces.md#moderation).
- [ ] `config.publicUrl` set to the URL people open.
- [ ] Secrets in a Secret (or your secret manager), never in values files.
- [ ] `networkPolicy.ingressFrom` set to your ingress controller or load
      balancer, and `config.forwardedHeaders.knownNetworks` to the same proxies.
- [ ] A game domain of its own with wildcard DNS and TLS, for every multimedia release.
- [ ] A processor namespace, private buckets and a digest-pinned processor
      image, if you accept uploads.
- [ ] Links people need: `config.links.terms`, `privacy`, `support`.
- [ ] Resources and replicas sized for your load; `podDisruptionBudget`.
- [ ] `backend.shutdownDelaySeconds` and `frontend.shutdownDelaySeconds` (60 by default)
      long enough for your load balancer to stop sending a stopping pod requests, with
      `terminationGracePeriodSeconds` covering the wait and the shutdown after it (the wait
      needs Kubernetes 1.30 or later; older clusters skip it), and `minReadySeconds` (30)
      long enough for it to start sending a new pod requests before an old one stops.

## Database

The chart brings a small PostgreSQL to try Ayrport out (`postgresql.enabled`, the default), one pod without TLS or
backups. For anything more, use a managed PostgreSQL or your own with TLS.
`externalDatabase.sslMode` is `Require` unless you change it, which encrypts; `VerifyCA` and `VerifyFull` also check the server's
certificate (mount its CA and point Npgsql at it with
`backend.extraEnv`/`extraVolumes` if it isn't publicly trusted).

`externalDatabase.maxPoolSize` caps each process's pooled connections. It is 100 unless you set it, so set it for a small
database.
Budget `replicas × maxPoolSize` for the API, the same for the processing
worker, one listener connection per API replica for game services, and one for
the migration Job.

With a database of your own, migrations run in a pre-install and pre-upgrade hook Job
(`database.migrate: auto`), which gets only the database settings. `startup`
migrates in the API instead (one replica at a time), as with the bundled PostgreSQL, and `skip` leaves it to
you.

## Secrets

The chart reads `database-password` and `accounts-client-secret` from `secrets.existingSecret`, or creates a
Secret from `secrets.*`. The database password may come from a Secret of its own
(`externalDatabase.existingSecret`, `passwordKey`). A
Secret that the chart doesn't create must exist before `helm install`, because
the migration Job runs first. [Every key](configuration.md#helm-secret-keys) is in the configuration guide.

## Accounts

Set `config.accounts.url` (the account center, as people open it), `apiUrl` (its service API, inside the cluster)
and `issuer` (who signs people in). Ayrport asks Accounts on every check, so run both in one cluster. When pods reach
the issuer on another address than browsers do, set `config.accounts.metadataAddress` too.

Accounts needs two clients for Ayrport, both named after its instance (`config.instance.id`, `ayrport` by default):

- `ayrport`, public, for the web app: authorization code flow with PKCE (S256), redirect URI
  `https://ayrport.example.com/auth/callback`, post-logout redirect URI
  `https://ayrport.example.com/`, web origin `https://ayrport.example.com`, and access tokens with `ayrport` in `aud`.
- `ayrport-service`, confidential, for the API: client credentials, with `accounts-api` in `aud`. Its
  secret is the key `accounts-client-secret`.

A workspace may publish when its plan at Accounts says so. While Accounts can't be reached, nothing is served or
published that needs its answer. What Ayrport asks, and the feeds it reads, are in
[workspaces.md](workspaces.md#accounts).

By default, the people named in Accounts answer reports there. `config.operator.subjects` lists who can open a
[hidden title](workspaces.md#moderation) in Ayrport to look at it, and who [chooses the titles on the first
page](workspaces.md#operators). [Delegating to Administration](configuration.md#delegating-featured-titles)
moves the choice of titles there, and jam management too if you want. A [founding catalog](configuration.md#founding-catalog)
can limit publication to named publishers and workspaces independently of delegation.

## Reports

People report titles, comments, collections, people and bugs. Accounts takes these reports, unless you
[send them to Administration's Support](shared-settings.md#reports) instead. Ayrport's kinds for Support are the first three. Set all
of it on the `backend` alone, and never on the processing Jobs:

```text
AdministrationSupport__ItemKinds__0=title
AdministrationSupport__ItemKinds__1=comment
AdministrationSupport__ItemKinds__2=collection
```

- A gamelet is reported as its title and hidden with it.
- A hidden title also leaves the sitemap, link previews and embeds, and running games stop at their next file. It stays offline while
  either its own decision or one about its publisher holds.
- Who chooses featured titles and runs jams is a [separate setting](configuration.md#delegating-featured-titles).

## Exposing the app

The Ingress or HTTPRoute sends `/api`, `/mcp` and `/.well-known/oauth-protected-resource`
to the backend. Other app paths go to the frontend. Health endpoints stay internal.
MCP accepts [API keys](agents.md#api-keys) and [connections](connect.md) that Accounts grants. Give the route:

- a body limit of at least 257 MiB for uploads
  (`nginx.ingress.kubernetes.io/proxy-body-size: 257m` with ingress-nginx),
- WebSocket support and long timeouts for
  `/api/works/{id}/rooms/{room}/socket` (game services' live events),
- `config.forwardedHeaders.knownNetworks` and `forwardLimit` for the proxies
  in front, so rate limits see client addresses. Signed-in people are counted
  by subject, but anonymous callers, every launch's ticket redemption and every
  live connection carry no sign-in and are counted by address: behind an
  untrusted proxy they would all share the proxy's one allowance. The chart's notes
  warn when `knownNetworks` is empty.

### Check public pages

Set `config.publicUrl` to the HTTPS address visitors use. Route `/robots.txt`,
`/sitemap.xml` and title pages to the frontend. Its nginx asks the API for the
[public metadata and previews](contracts.md#public-pages) without forwarding the
visitor's credentials. The chart sets [`PAGE_HEAD_UPSTREAM`](configuration.md#frontend-container)
even when a gateway handles `/api` directly.

Check from outside the cluster. Use the ID of a listed, unrestricted game on your installation.

```sh
app=https://ayrport.example.com
id=00000000-0000-0000-0000-000000000001
curl -fsS "$app/robots.txt"
curl -fsS "$app/sitemap.xml" | grep -F "$app/artifacts/$id"
curl -fsS "$app/artifacts/$id" | grep -F 'application/ld+json'
```

The sitemap can take ten minutes to reflect a publication. If the game opens in a
browser but the last check fails, check that nginx can reach the API. It can serve
the app shell even when a preview request times out. Keep the shell out of shared
caches. An unlisted game can have a link preview but gets neither the structured
data nor a sitemap entry.

Turning off [`publicAccess` or `discovery`](configuration.md#what-people-can-do-here)
asks crawlers to stay out of the entire site. To require sign-in for browsing,
turn off `publicAccess`. Anonymous requests to the sitemap then return 404.

### WebSockets and proxies

Game services' live events run over a WebSocket on the app's origin, relayed
between API replicas with PostgreSQL `LISTEN`/`NOTIFY` (one connection per
replica on top of its pool). The frontend's nginx and the Angular development
proxy forward upgrades. Any other proxy in front must forward them, with idle
timeouts longer than the 20-second heartbeat. Use HTTPS (and so WSS) in
production.

With Gateway API, set `httpRoute.parentRefs` and `hostnames`. The chart has no
cloud-specific objects; add things like a load balancer health check policy
through `extraObjects` (the backend's is `/health/live`, the web app's
`/health`).

## Game delivery

Games are untrusted code. Each launch runs on an origin of its own,
`https://g-l<launch id>.<root domain>`, so a game can't read the app's
storage, another game's, or an earlier launch of its own, and the API refuses
its own routes on those hosts. Only the app may frame them, the frame is
sandboxed, and the game never gets the person's token: the app makes every
API call for it over `postMessage` and checks each one.

1. Choose a game domain of its own. It must not be the app's host or a parent
   of it. In production, put it on a registrable domain of its own, such as
   `games.example-usercontent.com` for an app at `ayrport.example.com`, as
   large hosts of user content do. A subdomain of the app's domain
   (`games.example.com`) works, since every launch is an origin of its own and
   Ayrport's cookies are host-only, but browsers give each site, not each
   origin, its own process, so a game there can share a process with the app,
   which holds the person's token. Every game and app response asks for an
   agent cluster per origin (`Origin-Agent-Cluster: ?1`), and the backend logs a
   warning at startup when the game domain is on the app's site. The examples
   below use `games.example.com` for brevity. HTTPS launches use a host-only
   `Secure; HttpOnly; SameSite=None; Partitioned` cookie, partitioned by the
   app's site that embeds the game, so the session works whether or not a
   browser counts the game domain as the app's site. Test launches in the
   browsers you support: when the game domain is a site of its own, a browser
   that blocks third-party cookies and lacks partitioned cookie support may
   refuse the session.
   A game can also set a cookie of its own on the whole game domain
   (`Domain=games.example-usercontent.com`), or on the app's domain when the
   game domain is under it: browsers allow it unless the game domain is a
   public suffix, and every later launch of every game would receive it, a
   channel between games that also lets one game fill every game's requests
   (or the app's) with cookies. For production, register the game domain on
   the [Public Suffix List](https://publicsuffix.org/submit/) (GitHub's
   `github.io` and `githubusercontent.com` are), which makes each launch host
   a site of its own. Read the list's guidelines first: they ask for a
   registration that runs more than two years ahead, abuse and security
   contacts for the game domain itself, and thousands of users. Browsers pick
   up a new entry at different times; Ayrport's cookie works before and
   after. Ayrport's own cookies are host-only either way.
2. Create wildcard DNS for `*.games.example.com` pointing at your ingress, and
   a wildcard certificate.
3. Turn it on:

   ```yaml
   workContent:
     enabled: true
     rootDomain: games.example.com
   ingress:
     tls:
       - secretName: ayrport-tls
         hosts: [ayrport.example.com, "*.games.example.com"]
   ```

   With Gateway API the chart renders a second HTTPRoute for
   `*.games.example.com`; set `workContent.parentRefs` if the wildcard listener
   is a different `sectionName`.

The web app's `frame-src` follows. Check it with a launch: the game's frame
must load from `g-l…`, and `https://g-l….games.example.com/api/config` must
answer 404.

For games that bundle the same engine, you can [approve shared libraries](configuration.md#shared-libraries)
to reduce repeat downloads. The wildcard must also serve `shared.games.example.com` in this example.
Browser cache partitions can limit reuse when each launch is a separate site.

## Publishing

Publishing needs object storage, the processing worker and processor Jobs.
The API never unpacks an uploaded file.

1. Create two private Google Cloud Storage buckets, for uploads and releases.
   Give the API's and the processing worker's identities read and write access
   to both (on GKE, Workload Identity through `serviceAccount.annotations` and
   `processingWorker.serviceAccount.annotations`). The processor Jobs get no
   identity.
2. Create the processor namespace, for example `ayrport-process`. Consider a
   default-deny NetworkPolicy and the restricted Pod Security Standard for the
   whole namespace. For extra isolation configure `config.processing.runtimeClassName`
   with a sandbox runtime installed in the cluster, for example `gvisor` on a
   compatible node pool. It applies to each upload Job. An unavailable class
   prevents Jobs from starting. Leave it empty for the cluster default.
3. Pin the processor image by digest. Inspect the matching build with
   `docker buildx imagetools inspect registry.example.org/project/images/ayrport-processor:<tag>`.
   Ensure the cluster can pull the image in the processor namespace too.
4. Turn it on:

   ```yaml
   config:
     storage:
       mode: gcs
       uploadBucket: example-ayrport-uploads
       releaseBucket: example-ayrport-releases
     processing:
       mode: job
   processingWorker:
     enabled: true
   processor:
     enabled: true
     image: registry.example.org/project/images/ayrport-processor@sha256:<digest>
     serviceAccount:
       namespace: ayrport-process
   ```

The chart renders the worker's Role (Jobs in the processor namespace, nothing
else), a ResourceQuota (`processor.quota`) and the processor's NetworkPolicy:
DNS and public HTTPS only, no private, link-local or metadata addresses. To let
a Job reach nothing but Cloud Storage, not even DNS, set
`processor.storageAddresses`: on Google Cloud, `199.36.153.8` to
`199.36.153.11`, which a subnet with Private Google Access reaches. Try an
upload after you set it. For
each upload the worker creates a Job with signed URLs for that upload's file
and its output only ([example](../charts/ayrport/examples/processor-job.yaml));
the Job has no token, Secret or identity, a read-only root filesystem, and
10 minutes. The worker then checks the output's inventory, paths and checksums
again before it writes the release.

Then give a workspace a plan that includes Ayrport publishing at Accounts
([plans for publishers](customize.md#decide-what-to-charge-for)).

Only Google Cloud Storage is supported for publishing in Kubernetes today. The
local filesystem storage and processor are for development.

## Network policies

On by default. The API may receive traffic on 8080 (from
`networkPolicy.ingressFrom`, or anyone when it is empty) and reach every
address but the cloud's metadata server. The web app reaches
only the API. The processing worker accepts nothing and reaches DNS, HTTPS,
the database and the Kubernetes API (`networkPolicy.kubernetesApiPort` when it
isn't 443). Setting `networkPolicy.allowExternalEgress=false` removes the
general HTTPS and database rules for both the API and the worker. Supply
specific replacements for the services they use, including the Kubernetes
API on port 443. The separate non-443 Kubernetes API rule is unchanged.
Add anything else with `networkPolicy.extraEgress`, for example an
in-cluster sign-in service, or the metadata server that workload identity
needs:

```yaml
networkPolicy:
  extraEgress:
    - to: [{ipBlock: {cidr: 169.254.169.254/32}}]
      ports: [{protocol: TCP, port: 80}]
```

## Google Analytics

Google Analytics 4 (GA4) is **off by default**. To count the actions below, use your own web stream and
[configure the API and website consent flow](shared-settings.md#google-analytics). The API counts successful actions by
signed-in visitors who opted in. The first eligible action also sends `activation`.

Keep analytics out of titles: their addresses can reach nobody else. The app reports the action without the title or the player's content.

| Event | When Ayrport counts it |
| --- | --- |
| `work_started` | A full artifact becomes ready outside preview mode |
| `preview_completed` | A gamelet finishes on its own or inside a game |
| `title_shared` | The app confirms that it copied a share link |
| `publication_completed` | A publication request returns a published title |

## Backups

Back up PostgreSQL (everything but game files) and the release bucket (game
files, their Brotli copies under `encoded/`, and image renditions). The upload bucket only holds files and pictures until
they are checked: the processing worker deletes each upload's source and
processor output once its result is recorded, and sweeps up any it missed
every minute. Restoring
a database older than the bucket is safe: releases it doesn't know are never
served.

## Deleting a person's data

Signed-in players can delete their Ayrport data under **Settings**, **Your data**
(`POST /api/me/data/delete`, [player data](contracts.md#player-data)).
Their account stays. Their name on scoreboards and their API keys go too.

When someone deletes their whole account at Accounts, each API replica learns it from the
[account-deletion feed](workspaces.md#accounts). Ayrport blocks the person at once, waits a
minute for requests under way to finish, then erases player data and retries failures on later passes. A
record of the subject remains to reject old access tokens. The games of workspaces deleted with the account go
offline within seconds and are [erased](workspaces.md#a-deleted-workspace) within minutes.

Cleanup workers remove the corresponding files asynchronously. Database backups keep deleted data
until the backups expire. Include that period in your privacy notice.

## Retention

By default Ayrport keeps every build and upload. To remove builds nobody can
use after a while, set `config.retention.*` (days): the builds of workspaces
whose publishing right ended and of hidden games, inactive releases, and uploads that never finished
([configuration](configuration.md#retention)). Editors see the date in the
studio and can download their packages until then; turning a policy on gives
everything already affected the full period. Publish the periods in your
terms.

## Monitoring

The API counts what it serves on the .NET meter `Ayrport.Delivery`. Collect it from every replica with your metrics
collector, and send log events 7110 and 7112 to whoever is on call. Ayrport sends no notifications to operators itself.

| Signal | Meaning |
|---|---|
| `ayrport.delivery.requests` | Completed requests by `action` (`Game`, `Gamelet`, `Continue`, `Preview`, `Prefetch`, `Save`) and `result`: `ok`, `rejected` (an expected 4xx) or `error` (429 and 5xx) |
| Event 7110 | A workspace used 80% of its month's downloads. From 70% on, new Explore pages stop downloading its titles ahead of time. At 100% its titles pause until the 1st ([limits](workspaces.md#limits)). The event can repeat, because servers count ahead and return what they didn't need |
| Event 7111 | Requests and errors per action over the last five minutes, for one replica |
| Event 7112 | More than 1% errors for the same action in two five-minute windows in a row |

If a workspace approaches its limit, check release sizes and download volumes.
Keep private source, provider requests, signed URLs and account identifiers out of logs.

## Upgrades and migrations

`helm upgrade` runs the migration Job before anything else changes. If it
fails, Helm stops the upgrade and the old version keeps running; its logs say
why (`kubectl -n ayrport logs job/ayrport-migrate`).

Keep one processing worker. The chart uses `Recreate` so the old worker exits before the new one starts.
For a manual upgrade, drain the old worker before starting a replacement. This matters when switching to
the new database leases because earlier workers cannot see those leases. Uploads and cleanup resume automatically
after a restart. If a worker stops mid-copy, its claim expires after 20 minutes.

Back up the database before upgrading. To go back to an earlier version, restore
that backup and deploy the version it came from.

### Upgrade to 0.60.0

Titles from before 0.60.0 can't be opened or converted, and 0.60.0 needs a database of its own: it doesn't start on an older one.

1. Upgrade Accounts to 0.47.0 or later right before Ayrport. In between, Accounts links to pages that Ayrport
   doesn't have yet.
2. Change your Helm values. `helm upgrade` refuses the old ones. `--reuse-values` brings back the old chart's defaults too, so
   use `--reset-then-reuse-values` or give all your values again.

   | Remove | Instead |
   |---|---|
   | `config.stories` | Nothing: stories are titles like the others. For `disableWarmup`, set [`Explore:DisableWarmup`](configuration.md#game-delivery) |
   | `config.catalog.enabledKinds` | Nothing: there is one catalog |
   | The kinds in `config.catalog.labels` | One list of [labels](labels.md) for all titles |
   | `gameContent` | `workContent`, with the same settings |
   | `config.retention.hiddenGamesDays` | `config.retention.hiddenWorksDays` |
   | `config.suggestions` | `config.ai`, for [AI in Studio](configuration.md#ai-in-studio), with `tokenPricePerMillionUsd`. Move the model from `config.suggestions.ai` there, and `ai-api-key` into the chart's own Secret. Workspaces pay for it from their usage, so Accounts' catalog needs `ai` and `ayrport.ai_tokens` first |

   Settings given as environment variables change in the same way: `GameDelivery__*` is `WorkDelivery__*` now. With Docker Compose, remove
   `STORIES_*` from `.env` and write `WORK_ROOT_DOMAIN` for `GAME_ROOT_DOMAIN`. Studio's projects are on there now:
   `STUDIO_PROJECTS_ENABLED=false` turns them off.
3. Stop the API and the workers, and keep a matched backup of the database and the files. When titles are for sale, end the
   listings and settle the purchases in Accounts first.
4. Create an empty database, and empty the storage: both buckets, or `Storage:Root`. Only the
   [shared libraries](configuration.md#shared-libraries) under `shared/` can stay. Then upgrade.
5. Tell publishers that everything is an [`.ayr` file](artifacts.md) now. Ayrport's own upload scripts and SDK are gone: the
   [format's command](engines.md) packs, tests and [uploads](publishing.md#upload-from-your-computer-or-a-build-pipeline) a title, and the format has an
   [SDK](game-services.md). To fill a catalog again, raise [`Processing:UploadsPerMinute`](configuration.md#storage-and-processing) for a while.
6. When the titles are back, check the catalog: `psql -X -v ON_ERROR_STOP=1 -f tools/artifacts/check-catalog.sql` only reads, and fails when a
   title or a version isn't whole.

## Limits worth knowing

- An `.ayr` file is at most 256 MiB, 512 MiB unpacked and 2,000 files. Titles run single-threaded (no cross-origin
  isolation, so no `SharedArrayBuffer`), can't open popups or navigate the
  top window, and can fetch files only from their own origin and the
  optional shared library path.
- A player has at most 10 save slots of 1 MiB per game, and 100 MiB in all titles together.
- Rate limits, fixed, per signed-in person, or per client address for
  anonymous callers: 30 launches a minute (including editor previews), 30 ticket redemptions on game origins (counted for the launch's
  player), 30 live-connection handshakes (counted for the ticket's player),
  120 game save requests, 60 requests for the person's own data, 6 exports of it, 8 requests to the assistant in Studio,
  5 uploads of `.ayr` files ([a setting](configuration.md#storage-and-processing)), 20 image uploads, 60 times creating, changing, publishing or deleting a title, 120 changes to galleries,
  gamelets, collections and jams, 90 cards of Explore marked as seen, and 20 of each sensitive action (reports, invitations, API keys, the choice to be named
  and deleting data) a minute; browsing the catalog and game
  pages, 120 requests at once and then 2 a second; images, 600 at once and
  then 10 a second, up to 4 GiB a day; 300 game-service calls a minute per person and game; game files per
  launch, 2,000 at once (the most files a title has) and then 10 a second,
  and per launch's player across all their launches (an anonymous launch's
  address), 10,000 at once and then 50 a second.
  Redemptions and handshakes carry no token, so their routes also allow at
  most 300 a minute from one address, whoever sends them. Shared library
  requests have a separate limit of 300 per minute per address. Over a limit is
  `429` (a refused handshake closes with a policy violation, `rate-limited`).
  Each API replica counts on its own, so with N replicas a caller can reach up
  to N times these limits.
  What one visitor downloads of one workspace has [a limit too](workspaces.md#one-visitors-share).
  Every game file request rechecks access, and a live game-services
  connection is rechecked at most every 5 seconds.
- Workspace limits are in [workspaces.md](workspaces.md#limits).
- One processing worker, and at most `processor.quota.activeJobs` processor
  Jobs at once, one for each uploaded file or picture
  ([media.md](media.md#processing-and-isolation)). Workspaces take turns, whatever they send, so one that sends many
  files at once waits for itself and doesn't hold up the others. What finds no place waits for one. Finished Jobs count too
  until they are deleted: the worker deletes each as soon as its result is
  recorded (ready, or failed for any reason), and Kubernetes deletes any it
  missed 5 minutes after it finished (`ttlSecondsAfterFinished: 300`). A
  Job that goes before its output was collected runs again.
- A game has one logo and at most 8 gallery images of up to 16 MiB each
  ([media.md](media.md#limits)).

## Running on one machine

Accounts' repository has the whole stack for one machine: Accounts, sign-in and
the apps, with test people and plans. With `accounts` and `ayrport` checked out
next to each other:

```sh
make -C accounts/dev up APPS=ayrport
make -C accounts/dev seed
make -C accounts/dev urls    # every address and login
```

It serves Ayrport from this checkout, in containers, with local storage and
the local processor. Use Chrome, Edge or another Chromium browser: they resolve
`*.localhost` to this machine and treat it as a secure context, which game
origins over plain HTTP rely on. Its
[guide](https://github.com/jagveerllc/accounts/blob/main/dev/README.md) lists what it
needs. It is for your own machine: don't expose it to a network you don't trust.

Then take [the sample game](publishing.md#try-it-with-the-sample-game), upload it
in **Creator studio** and [open a private preview](publishing.md#4-try-the-private-preview).

## External profile images

Images load from the app itself, local data and browser blobs by default. If your identity provider
serves profile pictures elsewhere, set the frontend environment variable `CSP_IMG_SRC` to the exact
HTTPS origins you trust, separated by spaces. For example, set it to `https://images.example.org` for
that host alone. In Helm, list them in `frontend.csp.imgSrc`. Leave it empty if you only use local images.
