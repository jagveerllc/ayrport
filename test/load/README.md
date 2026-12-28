# Catalog load tests

A repeatable measurement of the routes every visitor hits, against the compose stack's backend: the public catalog
(`GET /api/games`) and a game's details (`GET /api/games/{id}`). These scenarios use the
default `popular` order. The catalog also supports search, label, mobile and explicit sort parameters.
Those requests aren't measured here. Earlier results and the changes they motivated are in
[docs/testing.md](../../docs/testing.md#catalog-load).

| File | |
|---|---|
| `seed.sql` | 2,000 published public games of 200 Team workspaces (`-v games=N` for another count), each with a five-file release, a ready logo and a screenshot with their renditions. Ids derive from `md5`, so running it again changes nothing |
| `compose.load.yaml` | Publishes the backend's port on `127.0.0.1:${LOAD_API_PORT:-8082}`, so the tool reaches the API directly |
| `run.mjs` | The load tool: Node 22+, no dependencies. `--teams` makes the 200 Teams in the stand-in for Accounts. Fixed concurrency for a set time per scenario after a warm-up; prints requests, req/s, p50, p95, p99, max and the share of answers that weren't 200 |

Why straight to the backend: nginx appends the address it sees to `X-Forwarded-For`, and every request from this
machine arrives from Docker's gateway, so through nginx all requests would be one visitor and hit the per-visitor rate
limits (`catalog`: 120 at once, then 2 a second). The backend trusts the Docker networks as proxies, so the tool's own
`X-Forwarded-For` spreads requests over 2,000 simulated visitors, each well under its limit: the numbers are the API's,
not the limiter's. nginx and the browser's cache are left out.

Run from the repository root in Bash. Use a disposable Compose project. The final command deletes
the project's volumes.

```bash
export COMPOSE_PROJECT_NAME=ayrport-load POSTGRES_PORT=5437 LOAD_API_PORT=8082 E2E_IMAGE_PREFIX=ayrport-load
files=(-f compose.yaml -f test/e2e/compose.e2e.yaml -f test/load/compose.load.yaml)
docker compose "${files[@]}" up -d --build --wait backend
node test/load/run.mjs --teams | docker compose "${files[@]}" exec -T postgres psql -U ayrport -d ayrport
docker compose "${files[@]}" exec -T postgres psql -U ayrport -d ayrport -v games=2000 < test/load/seed.sql
node test/load/run.mjs --base "http://127.0.0.1:$LOAD_API_PORT"            # every scenario, 20 s each
node test/load/run.mjs --scenarios last-page --seconds 10 --concurrency 4  # one, shorter
docker compose "${files[@]}" down -v
```

The tool first follows the catalog's cursors to its end. Scenarios: `first-page`, `last-page`, `any-page` (one at
random) and `details` (a seeded game at random). `--json results.json` keeps the numbers.

To see a query plan, run it in `psql` with `EXPLAIN (ANALYZE, BUFFERS)`; the catalog's candidate query is in
`backend/Ayrport.Infrastructure/Database/AccessRepositories.cs` (`ListCatalogCandidatesAsync`).
