# Selected-text suggestion broker

This optional service accepts one private `POST /runs` grant per API reservation. It uses the pinned OpenCode 2.7.0 text-generation API. A single-use subprocess gets only the selected text, creator brief and offline SDK configuration. Its home, cache and temporary SQLite database are disposable. It has no project mount, inherited environment, model credential, command capability, custom plugins or file editing tools. The SDK transport rejects discovery and routes one exact prompt to the parent via IPC. The parent constructs the HTTPS request from the approved grant and returns a validated proposal for creator review. No edit is applied here.

## Offline verification

Use Node 24.22.3. Run `node --test *.test.mjs` without dependencies. For the real SDK checks install with `npm ci --ignore-scripts --legacy-peer-deps --omit=optional --no-audit` in a clean disposable directory. The explicit Redis dependency satisfies an Effect import. No Redis server is needed.

Run `npm run sdk` and `npm run integration` in an isolated, credential-free container with external networking disabled. The former opens and interrupts an empty session. The latter exercises a loopback API request, the permission-restricted OpenCode process and a simulated proxy. Neither calls a provider. Recheck both before any SDK or Node update. The SQLite adapter forces extension loading off so Node permissions stay enabled.

## Deployment requirements

Build here with `docker build --build-arg NODE_IMAGE="$REVIEWED_NODE_DIGEST" -t ayrport-agent .` using an approved digest-pinned Node 24.22.3 bookworm-slim image. Deploy unprivileged with read-only root, a private ephemeral /tmp, no host mounts or service account tokens, resource limits and a sandboxed runtime. One concurrent request per process. Restrict ingress to the API through authenticated private TLS, disable retries and request or response logging, and propagate disconnects. Restrict egress to the enforcing proxy. The container listens internally on port 8080 or PORT. Never expose this endpoint directly to browsers.

All settings are mandatory. Deploy only after IAM, budget, disclosure, cancellation and proxy tests pass in staging with explicit authorization.

| Variable | Value |
| --- | --- |
| AYRPORT_BROKER_ENABLED | Exact value `true` |
| AYRPORT_BROKER_TOKEN | API bearer credential of 32–256 printable non-space ASCII characters |
| AYRPORT_PROVIDER_URL | Full canonical HTTPS chat completions endpoint of an internal budget-enforcing proxy, without query or credentials |
| AYRPORT_PROVIDER_TOKEN | Separate scoped proxy credential of 32–256 printable non-space ASCII characters |
| AYRPORT_PROVIDER | Exact operator-configured provider name |
| AYRPORT_MODEL | Exact operator-configured model ID |
| AYRPORT_MAXIMUM_MICROS | Positive integer maximum USD millionths per request, identical to the API reservation |

Inject credentials only into the parent at runtime from a secret store. Keep the actual model key at the proxy. The API supplies a fresh UUID, draft UUID, decimal release revision, expiry within 50 seconds, up to four selected text slices (16,000 UTF-16 units total), a 2,000-unit brief, provider, model, maximumMicros and maximumTokens of 32,768. Ranges refer to the original source. Hidden paths, dist, node_modules, AGENTS.md and OpenCode configuration are excluded. Input byte preflight includes JSON escaping, framing margin and 8,192 output tokens. Over-limit requests are refused without truncation.

The proxy must independently enforce the exact provider and model, price and token caps, expiry and durable idempotency across replicas before dispatch. It receives `Idempotency-Key` (server run UUID), `X-Ayrport-Provider`, `X-Ayrport-Expires-At`, `X-Ayrport-Maximum-Tokens`, `X-Ayrport-Maximum-Micros`, and a nonstreaming OpenAI-compatible body with max_tokens 8192. Disable retries and redirects. Require one completed assistant text choice and trusted prompt, completion and total token usage. The broker makes no cost claim. The API conservatively reserves the full price cap. Its durable ledger and the enforcing proxy are required even with the broker's short-lived local replay cache.

The offline event proof in `proof.mjs` is a separate simulation. Hosted activation and any paid canary remain operator decisions.
