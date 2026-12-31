# Ayrport Helm chart

Run the API and web app on Kubernetes. When publishing is enabled, the
processing worker checks each upload in a separate restricted Job.
See [self-hosting](../../docs/self-hosting.md) and
[configuration](../../docs/configuration.md) for the full setup.

## Requirements

- Kubernetes 1.27 or later, and Helm 3.8 or later (OCI charts).
- PostgreSQL 16 or later, reached over TLS (`externalDatabase`). To try
  Ayrport out, the chart brings its own (`postgresql.enabled`, the default).
- Accounts, with [two clients for Ayrport](../../docs/self-hosting.md#accounts).

## Install

From the repository root, [build and push the matching images](../../docs/self-hosting.md#install-with-helm)
to a registry your cluster can pull from. Replace the example host, path and tag below.
The chart has no default registry: `global.imageRegistry` is required.

```sh
kubectl create namespace ayrport
kubectl -n ayrport create secret generic ayrport-secrets \
  --from-literal=database-password='<password>' \
  --from-literal=accounts-client-secret='<client secret>'
helm install ayrport ./charts/ayrport -n ayrport \
  --set-string global.imageRegistry=registry.example.org,image.repositoryPrefix=project/images,image.tag='<your tag>' \
  --set postgresql.enabled=false,externalDatabase.host='<postgres host>' \
  --set secrets.existingSecret=ayrport-secrets \
  --set config.accounts.url='https://account.example.com' \
  --set config.accounts.apiUrl='http://accounts-api.accounts.svc.cluster.local:8080' \
  --set config.accounts.issuer='https://id.example.com/realms/example'
```

Migrations run in a pre-install and pre-upgrade hook Job. Without an Ingress
or HTTPRoute, reach the app with
`kubectl -n ayrport port-forward svc/ayrport-frontend 8080:8080`.

Cloud Build publishes the chart and `linux/amd64` images to a private registry.
If you have access, authenticate Helm and use
`oci://registry.example.org/project/charts/ayrport --version X.Y.Z` in place of
`./charts/ayrport`, substituting your host, path and version. Use matching values
and image tags. The packaged chart sets both `version` and `appVersion` from the
release tag. The source chart uses placeholder versions.

`ci/base.yaml` has what every install says. The other values files in `ci/`
add to it and show the chart's other configurations, and
`ci/template-assertions.sh` checks how it renders them.

The chart refuses values it knows can't work: a missing Accounts
address, a database without a host or password, publishing without its worker,
a processor image that isn't pinned by digest, or an app origin under
the game domain. `values.schema.json` rejects unknown keys.

## Accounts

Accounts signs people in and keeps workspace membership and publishing rights. Set `config.accounts.*` and its client secret (key
`accounts-client-secret`). Every lookup that fails, fails closed. See
[docs/workspaces.md](../../docs/workspaces.md#accounts).

### Private catalogs and paid publications

Set `config.features.publicAccess: false` to keep the catalog, media and game
launches to signed-in people. Accounts decides who can sign in.

To require a purchase on top of the normal audience and safety rules
([paid titles and passes](../../docs/customize.md#paid-titles-and-passes)), add the
UUID of each protected publication under `config.commerce.resources`. Use a nonzero
hyphenated UUID and an Accounts resource key of up to 63 lowercase letters,
digits, hyphens and underscores starting with a letter or digit. The
[buyer example](examples/commerce.yaml) overlays
[the publishing values](ci/publishing-values.yaml). Removing a mapping removes its purchase check. To stop sales,
keep the mapping and close sales in Accounts.

Set `config.commerce.creatorSales: true` only with the creator marketplace configured in Accounts. Both this option and operator resources need the key
`delivery-check-key` in the Secret (`secrets.deliveryCheckKey`), with the same value as Accounts has for this product.
[Creators' sales](../../docs/creator-marketplace.md) use the API database to keep a title paid
across restarts and offer changes. Turning off this switch leaves those purchase checks in place.

### Independent instance releases

Each connected release needs its own namespace, database and role, Secrets,
storage buckets, processor namespace and game domain. Keep the hosts of Accounts
and its sign-in outside every game wildcard. Set `config.instance.id`
to the immutable product key registered in Accounts (default `ayrport`). Use
the ID for the browser client and append `-service` for the
server's client. Set `backend.image.digest` and
`frontend.image.digest` to SHA-256 digests to pin images independently of
their tags. Set `processor.image` to the full digest reference when enabled.

## Publishing

Publishing is off until you turn it on. Uploaded ZIPs are untrusted, so they
are never unpacked by the API: the processing worker creates one Job per
upload in a namespace of its own, and that Job gets only two short-lived signed
URLs (read this upload's ZIP, write its checked output), no Kubernetes token,
no Secret and no cloud identity. The worker checks the output again before it
commits a release.

```yaml
config:
  storage:
    mode: gcs
    uploadBucket: example-ayrport-uploads
    releaseBucket: example-ayrport-releases
  processing:
    mode: job
    runtimeClassName: gvisor
processingWorker:
  enabled: true
processor:
  enabled: true
  image: registry.example.org/project/images/ayrport-processor@sha256:<digest>
  serviceAccount:
    namespace: ayrport-process   # create it first; never the release's namespace
```

Use separate private buckets and a dedicated dispatcher service account.
The API's and the processing worker's identities
(for example workload identity through `serviceAccount.annotations` and
`processingWorker.serviceAccount.annotations`) need read and write access to
them. The chart renders the worker's Role (Jobs in the processor namespace,
nothing else), a ResourceQuota and the processor's NetworkPolicy (public HTTPS
and DNS only, or only the addresses in `processor.storageAddresses`). [examples/processor-job.yaml](examples/processor-job.yaml)
shows the Job the worker creates.

## Studio profiles

Deploy a matching processor, backend and frontend as one release. The API
and worker declare `ArtifactProtocol__Version=3`. Check the processor
image with `--artifact-protocol` before deploying it. A chart render cannot
verify the contents of a pinned image. Keep authoring off until the
[release and recovery checks](../../docs/operations.md) pass.

Start with the publishing and delivery settings above and below. Use your
actual sandboxed runtime class, dedicated DNS and TLS wildcard and reviewed
images. Add [manual.yaml](examples/authoring/manual.yaml) to enable private
source editing, local import, versioning and isolated previews. It needs no
model credential. The cluster must enforce the configured runtime class
and network policies.

Layer any of these optional profiles over manual editing, after replacing
the example values. These overlays configure API clients. Deploy the
trusted gateways independently.

| Profile | Secret key | Prerequisites |
| --- | --- | --- |
| [Builds](examples/authoring/builds.yaml) | `artifact-build-token` | [Isolated Web and Godot builders](../../deploy/artifact-builds/README.md), private HTTPS base URL ending in `/` |
| [Assistant](examples/authoring/assistant.yaml) | `assistant-token` | [OpenCode broker](../../tools/agent/README.md) at a private HTTPS `/runs` endpoint, enforcing proxy and approved recipients |
| [Media](examples/authoring/media.yaml) | `media-api-key` | Verified image gateway with licensed receipts. Instrumental audio and voice need separate models, prices and approvals |

Each Secret must already exist in the application namespace. Generate distinct
credentials and grant access only to the API. The model key stays on the
approved proxy. Constrain network egress to each trusted endpoint.
Keep project source, private prompts, receipts and credentials out of logs.

Before enabling paid operations, approve the data disclosure, named workspace
IDs and the request maximum. Both paid profiles use one `config.providerBudget`
for the installation, each workspace and each person. Amounts are millionths of
a US dollar per UTC day. For example, 1000000 represents USD 1. Reconcile the
shared caps in one final values file when enabling both profiles. Also set
the per-service limits. The API reserves the maximum before dispatch.
See [pending charges](../../docs/media-reconciliation.md).

Check all four profiles offline from the repository root. The example
values only render manifests and do not grant access to any provider.

```sh
bash charts/ayrport/ci/template-assertions.sh
```

## Artifact delivery

Private Studio tests use `t-<id>.<gameContent.rootDomain>` and the same
wildcard certificate. Keep this wildcard separate from every login and app host.

Each public launch gets its own browser origin,
`https://g-l<launch id>.<gameContent.rootDomain>`, which only the app may
frame. Use a domain of its own for games, never the app's host or a parent of
it, with wildcard DNS and a wildcard TLS certificate:

```yaml
gameContent:
  enabled: true
  rootDomain: games.example.com
```

The chart adds `*.games.example.com` to its Ingress, or a second HTTPRoute
(`gameContent.parentRefs` when the wildcard listener differs), routed to the
API, which serves validated game files on launch hosts. The web app's
`frame-src` is derived from the same values.

To share public code across launches, set `gameContent.sharedLibraries`
to a list of objects with a unique `name`, a `kind` of `wasm` or `javascript`,
and the lowercase `sha256` of the exact uncompressed file. The list is empty
by default. The existing wildcard routes `shared.games.example.com` to the API.
Only approve standalone files you can redistribute publicly. See
[shared libraries](../../docs/configuration.md#shared-libraries) for examples.

For a rolling upgrade, install the new list with
`gameContent.redirectSharedLibraries: false` first. Once every API replica
serves the new routes, enable redirects (the default). When retiring pins,
turn off redirects, let pending requests finish and only then remove the
pins. Browsers can retain public files they have already cached.

## Security notes

- Every container runs as non-root with a read-only root filesystem.
- Network policies are on by default. Set `networkPolicy.ingressFrom` to
  your ingress controller or load balancer, and `networkPolicy.extraEgress`
  for anything the API reaches on other ports (an in-cluster sign-in
  service, a workload identity metadata server).
- `/health`, `/health/live` and `/health/ready` are never routed by the
  Ingress or HTTPRoute.

## Catalog presets

The [catalog overlays](examples/catalog/README.md) use a single runtime
for interactive multimedia. Keep `config.catalog.enabledKinds: [game]`
and put all [labels](../../docs/labels.md) under `config.catalog.labels.game`.
To prepare a values file from the [example](../../examples/labels.json), run

```bash
jq '{config: {catalog: {labels: {game: .Catalog.Labels.game}}}}' examples/labels.json > labels-values.json
```

Edit the file and add `-f labels-values.json` to your Helm command.
