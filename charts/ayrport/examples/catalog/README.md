# Multimedia catalogs

Every title uses the same web runtime. Keep `config.catalog.enabledKinds: [game]` and
use `config.catalog.labels.game` to organize the catalog. The publication manifest
describes how to open each work. A title can span several categories.

Layer `private-community.yaml` over your common values to require sign-in, or
`arcade.yaml` for a games landing page. Both can use the [Studio installation
profiles](../../README.md#studio-profiles). Each requires the same storage,
processing and delivery setup for publishing.

Retire older per-format overlays at cutover. Run the [storage and release
checks](../../../../docs/artifact-api.md) before changing an existing database.
