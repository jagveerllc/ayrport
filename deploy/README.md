# Local Studio profiles

The root Compose stack is for one trusted development machine. It uses
local storage and the local publication processor. Start with a fresh or
verified database, configure [Accounts](../docs/self-hosting.md), then set
`STUDIO_PROJECTS_ENABLED=true` (the local default). Manual editing, import,
private tests and versioning need no model or isolated-build credential.

```sh
docker compose -f compose.yaml config --quiet
docker compose -f compose.yaml up --build
```

Open the configured application origin, normally
`http://app.ayrport.localhost:8080`. A publishing workspace should offer a
blank project and examples. With no gateways configured the manual path
remains available.

## AI in Studio

Set `AI_PROVIDER`, its model or key and `AI_TOKEN_PRICE` in `.env` ([the AI model](../docs/configuration.md#ai-in-studio)). Workspaces pay for it
from their usage in Accounts, so its catalog needs `ai` and `ayrport.ai_tokens`. No overlay is needed. With [builders](artifact-builds/README.md), results are played
before people get them.

With `gemini`, `AI_PICTURES_MODEL` and `AI_VOICE_MODEL` name the models that draw pictures and read texts aloud. Without them Studio doesn't
offer it.

## Builders

The overlay adds settings to the backend only. Never give the app the
Docker socket or a cluster credential. Install
and test the private HTTPS service independently. Supply credentials
through a trusted local secret launcher and keep them out of source control.
Compose renders environment secrets into its configuration. Avoid sharing
the rendered configuration, logs or container inspection output.

- [Builds](compose.builds.yaml) needs `ARTIFACT_BUILD_GATEWAY` ending in
  `/` and `ARTIFACT_BUILD_TOKEN`. Set up a separate [isolated build
  host](artifact-builds/README.md) first.

Include the overlay on each Compose command. For example, to validate
the manual stack with the build gateway configured, run

```sh
docker compose -f compose.yaml -f deploy/compose.builds.yaml config --quiet
```

Use `up --build` in place of `config --quiet` to apply reviewed settings.
Run `bash deploy/check-compose.sh` from the repository root to check the
profiles offline with synthetic credentials. For a hosted installation use
the [Helm profiles](../charts/ayrport/README.md#studio-profiles) and
[operations guide](../docs/operations.md).
