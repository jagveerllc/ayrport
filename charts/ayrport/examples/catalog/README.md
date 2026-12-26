# Choose an independent Ayrport catalog

Start with [the chart installation](../../README.md). These files are overlays on a
reviewed base, with one origin, instance in Accounts, PostgreSQL role and database,
runtime Secret and source link per installation. Use a build that supports the
chosen formats. Check access to the private package registry before building
from source. Obtain matching image and chart versions from the release owner
or build and push the full release. Pin the processor separately by digest.

| Overlay | Landing page | Services in addition to API, web, Accounts and database |
| --- | --- | --- |
| [Story Library](story-library.yaml) | Stories | Private buckets, processing and isolated web launches |
| [Poetry Journal](poetry-journal.yaml) | Poetry | None for text |
| [Visual Gallery](visual-gallery.yaml) | Graphics | Private buckets and processing |
| [Listening Room](radio.yaml) | Music | Private buckets and processing |
| [Arcade](arcade.yaml) | Games | Private buckets, processing and isolated web launches |
| [Arts Club](mixed.yaml) | Collections | All of the above |
| [Private Journal](private-community.yaml) | Poetry | None for text. Only signed-in people can browse |

## Apply a preset

Copy the selected overlay and change the instance name. Configure branding,
a visible landing page and links ([what you can choose](../../../../docs/customize.md)). Accounts decides
who can sign in. The public access switch closes browsing to everyone else.

```sh
base=./operator-base.yaml  # Replace with the path to your own installation values.
chart=charts/ayrport
preset=$chart/examples/catalog/poetry-journal.yaml
helm lint "$chart" -f "$base" -f "$preset"
helm template journal "$chart" -n journal -f "$base" -f "$preset" >journal-render.yaml
```

Review the result with the same values used for installation. The API and
worker receive each entry in order as `Catalog__EnabledKinds__0`,
`Catalog__EnabledKinds__1` and so on. Verify the effective settings at
`/api/config`, including the selected landing page. A hidden link has no
effect on access. Try a direct URL, an API request, a Studio draft and a
search for a disabled kind as well as the expected open and publish flows.
Verify the private profile from a guest browser. In CI run
`bash charts/ayrport/ci/template-assertions.sh`.

## Provision only the services the installation uses

- Every file-backed preset needs separate private GCS buckets. For uploads
  follow [Publishing](../../README.md#publishing) and isolate processor Jobs
  in their own restricted namespace. Supply the digest, workload identities,
  runtime class, quota and network policies. Limit credentials to the trusted
  API and worker. For existing read-only works keep storage and delivery,
  disable publishing and processing, and set `config.stories.uploads: false`.
- Games and stories both execute web packages. Follow
  [Game delivery](../../README.md#game-delivery) for a unique wildcard origin,
  DNS, TLS and frame policy outside trusted hosts. No wildcard is needed for
  a new native-only site. Track file storage, processing time, stream traffic
  and each workspace's downloads separately.
- Enable story reading before discovery or excerpts. To rehearse uploads privately, disable discovery and excerpts
  and choose Studio as the landing page. Keep the isolated launch host for
  preview. When switching away from stories clear their switches explicitly.
- Before upgrading, back up the database and both buckets, retain previous
  image digests and compare the final render. Verify existing purchase rights,
  bookmarks and private works on a restored copy. Drain outstanding jobs
  before removing a worker. Keep the earlier wildcard reserved until all
  associated launches, signed URLs and data have been retired. To recover,
  pause writes and restore compatible images and consistent database and
  bucket versions only for the affected installation.
