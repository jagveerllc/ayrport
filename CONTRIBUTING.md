# Contributing to Ayrport

Thanks for your interest in Ayrport. Bug reports, fixes, documentation and
features are all welcome. By participating you agree to the
[Code of Conduct](CODE_OF_CONDUCT.md).

## Reporting issues

- **Bugs**: open an issue with the version (`/api/config` shows it), how you
  run Ayrport (compose, Helm), what you did, what you expected and what
  happened. Logs help.
- **Security problems**: don't open an issue; see [SECURITY.md](SECURITY.md).
- **Features**: open an issue to discuss larger changes before you build them.

## Development setup

You need the .NET 10 SDK, Node.js 22.22.3+ (22.x) or 24.15+ (24.x) and Docker. The web app's packages bring a
stand-in for Accounts that signs anyone in by username:

```bash
(cd spa/ayrport && npm ci)
docker compose -f compose.yaml -f test/e2e/compose.e2e.yaml up -d --wait postgres accounts

# Each in a terminal of its own
dotnet run --project backend/Ayrport.Api   # http://localhost:5084, with local storage in ./data and the local processor
(cd spa/ayrport && npm start)              # http://app.ayrport.localhost:4200
```

Titles have no [labels](docs/labels.md) until you set some: copy `examples/labels.json` to
`backend/Ayrport.Api/config/appsettings.extra.json` before you start the API.

Open the web app at that address in a Chromium-based browser, which
resolves `*.localhost` to your machine. Games run on `http://g-l<launch id>.games.ayrport.localhost:5084`.

To work against the real [Accounts](https://github.com/jagveerllc/accounts) with plans, email and the other apps, check it
out next to this repository and use its development stack ([its guide](https://github.com/jagveerllc/accounts/blob/main/dev/README.md)):
`make -C ../accounts/dev up DEV_APP=ayrport`, then `host-api` and `host-spa` there.

Useful commands:

| Task | Command |
|---|---|
| Local checks | `./test.sh` (backend, web app, uploaders, end-to-end tooling, chart and Compose checks where available) |
| Browser scenarios | [`test/e2e/run.sh`](test/e2e/README.md) (starts a separate Compose stack) |
| Backend tests | `dotnet test backend/Ayrport.slnx` |
| Database-backed tests | `AYRPORT_TEST_POSTGRES='Host=localhost;Port=5436;Database=ayrport_test;Username=ayrport;Password=ayrport' dotnet test backend/Ayrport.slnx` (a dedicated database: the tests write to it and create temporary databases next to it, so the user needs `CREATEDB`) |
| Web app lint / typecheck / tests / build | `cd spa/ayrport && npm run lint && npm run typecheck && npm test -- --watch=false && npm run build` |
| Translations | `cd spa/ayrport && npm run i18n:extract`, then `npm run i18n:check` (see [Translations](#translations)) |
| Uploader tests | `node --test sdk/upload/*.test.mjs && python3 -I -B sdk/upload/test_desktop_upload.py` |
| Creators' downloads | `cd spa/ayrport && npm run downloads` after a change of the example or an upload script |
| Add a migration | `backend/scripts/add-migration.sh <Name>` |
| Check for missing migrations | `backend/scripts/check-migrations.sh` |
| Chart checks | see below |
| Compose smoke test | `export COMPOSE_FILE=compose.yaml:test/e2e/compose.e2e.yaml; docker compose up --build --wait && scripts/compose-smoke.sh` (after `npm ci` in `spa/ayrport`) |

Chart checks, as CI runs them (kubeconform needs the CRD catalog for the
Gateway API `HTTPRoute`):

```bash
for f in charts/ayrport/ci/*-values.yaml; do
  helm lint charts/ayrport --strict --values charts/ayrport/ci/base.yaml --values "$f"
  helm template ayrport charts/ayrport --namespace ayrport --values charts/ayrport/ci/base.yaml --values "$f" |
    kubeconform -strict -summary \
    -kubernetes-version 1.33.0 -schema-location default \
    -schema-location 'https://raw.githubusercontent.com/datreeio/CRDs-catalog/3eb90d47aba8d61919d4419dd38301536e32a94b/{{.Group}}/{{.ResourceKind}}_{{.ResourceAPIVersion}}.json'
done
charts/ayrport/ci/template-assertions.sh    # behaviour checks (refused values, secrets, isolation, routes)
docker compose config -q
```

## Translations

The pages that players see come in English, German, Spanish and French. Creator studio, what a game
gets from Ayrport and the server's own sentences stay in English. So does everything people wrote.

- In a template, mark the text with `i18n` and an attribute with `i18n-title` and the like. In TypeScript, use
  `` $localize`Saved.` `` with named placeholders: `` $localize`${n}:count: likes` ``.
- An `aria-label` with a value in it goes through TypeScript, because Angular loses it otherwise:
  `[attr.aria-label]="label"`.
- Give a short word a meaning when it could be read in two ways: `i18n="everything|"`.
- Write one and many as two texts, and leave the units of a time to `formatDuration`.
- `npm run i18n:extract` in `spa/ayrport` rewrites `src/locale/messages.json`, the English source. Add the new texts to
  `messages.de.json`, `messages.es.json` and `messages.fr.json` next to it. `npm run i18n:check` says what is missing,
  left over or has other placeholders. CI runs it.

The shared packages translate their own words. Change those there.

## Pull requests

1. Fork and create a branch from `main`.
2. Keep the change focused. Add or update tests for behaviour you change,
   especially authorization, publishing rights, untrusted packages, game
   isolation and anything that must fail closed.
3. Make sure `./test.sh` passes and, for packaging changes, the chart and
   compose checks above. Cloud Build runs only after the merge.
   A pull request runs the tests of the server and the web app on GitHub
   ([`pull-request.yml`](.github/workflows/pull-request.yml)), without any secret.
4. Update the docs (`docs/configuration.md` for new settings,
   `docs/contracts.md` when a contract changes).
5. Open a pull request describing what changed and why.

Style: the backend follows the existing Clean Architecture layout and .NET
conventions; the web app uses the repository's ESLint and Prettier settings
(`npm run lint`, `npm run format`). [CLAUDE.md](CLAUDE.md) lists the
conventions in more detail.

The format's player, SDK and packer come from the format's repository, which [NOTICE](NOTICE) names. Until they are on npm, builds of them are in
`spa/ayrport/vendor/`. To renew one, build it there, `npm pack` it into that folder and run `npm install` in `spa/ayrport`.

### Commit messages

We encourage, but don't require, [Conventional Commits](https://www.conventionalcommits.org/)
(`feat: ...`, `fix: ...`, `docs: ...`, `chore: ...`). Maintainers write the
release notes from the history, so a clear title matters most.

## Continuous integration

CI runs on Google Cloud Build, from the configs in [`cloudbuild/`](cloudbuild/):

- `ci.yaml`, on every push to `main`: shellcheck and yamllint, a search for secrets in the history, the backend tests
  against PostgreSQL and the missing-migration check, the web app's lint, typecheck, unit tests and build, the
  [Chromium checks](test/e2e/README.md#browser-checks-without-compose), the uploaders and builders, the chart
  checks above, the three images, and from those a compose stack with the smoke test and the
  [end-to-end scenarios](test/e2e/README.md), except the one that needs Godot. Every check runs even when another fails,
  and the build names the ones that failed.
- `publish.yaml`, on every push to `main`: the images that `images.txt` lists, tagged `sha-<commit>`
  (the 7-character short sha) and `main`, for testing.
- `release.yaml`, on a release tag: see below.

The configs take the registry and the rest of their environment from the triggers' substitutions,
so they name no project. To try one in a Google Cloud project of your own:

```bash
gcloud builds submit --config=cloudbuild/ci.yaml --substitutions=_TEST_COMMIT=$(git rev-parse HEAD) .
```

### Shared files

`cloudbuild/` except `ci.yaml` and `images.txt`, the lint and editor rules, three chart
templates, `docs/shared-settings.md` and every image digest are copies. Their originals are in the shared packages'
repository, which also says how to upgrade the packages. Change them there: a change here is overwritten.

## Releases

Ayrport uses a single version. Tag a release only after every required test has passed on the exact
`main` revision and `CHANGELOG.md` has a matching entry.

```bash
set -eu
: "${VERSION:?Set a new semantic version without v}" "${TESTED_SHA:?Set the tested commit SHA}"
git fetch origin main --tags
test "$(git rev-parse origin/main)" = "$TESTED_SHA"
git show "$TESTED_SHA:CHANGELOG.md" | grep -F "## $VERSION ("
git tag "v$VERSION" "$TESTED_SHA"
git push origin "refs/tags/v$VERSION"
```

`cloudbuild/release.yaml` then builds and publishes, all at that version:

- the `ayrport-backend`, `ayrport-frontend` and `ayrport-processor` images
  for `linux/amd64`,
- the Helm chart `ayrport` (chart `version` and `appVersion` both set to the
  tag), after its images.

Final versions also update the `X.Y` and `latest` image tags; pre-releases
(`-rc.N`, `-beta.N`) only publish their exact version. A tag that isn't
Semantic Versioning, or isn't on `main`, publishes nothing. Cloud Build pushes
images under `$REGISTRY/images` and charts under `$REGISTRY/charts` in a private
registry. It does not create a GitHub Release.

Every push to `main` also publishes `main` and `sha-<commit>` image tags
(amd64 only) for testing; those builds report version
`0.0.0-main.sha-<commit>` (the `sha-` prefix keeps it valid SemVer when the
sha is all digits).
Versions follow [Semantic Versioning](https://semver.org/).

## License

By contributing, you agree that your contributions are licensed under the
[AGPL-3.0-only](LICENSE), the license of this project (see [NOTICE](NOTICE)). Contributions
to `sdk/` and `examples/` are licensed under the [Apache License 2.0](sdk/LICENSE).
