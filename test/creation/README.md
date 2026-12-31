# Studio checks

`test/creation/check.sh` checks the packager, the desktop uploader, the builders and their gateway, the assistant's broker and
the pinned examples. It needs Python 3.10 or newer, Node 22 or newer and `npm ci` in `spa/ayrport`.

The [manifest and project contract tests](../../spec/artifacts/README.md), the [browser checks of the examples](../artifacts/)
and the [Studio workflows](../e2e/specs/stack/artifact-workspace.spec.ts) run separately.
