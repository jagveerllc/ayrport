# Studio checks

`test/creation/check.sh` checks the desktop uploader, the tools that check and restore releases, and the builders with their
gateway. It needs Python 3.10 or newer, Node 22 or newer and `npm ci` in `spa/ayrport`.

The [manifest and project contract tests](../../spec/artifacts/README.md) and the
[Studio workflows](../e2e/specs/stack/artifact-workspace.spec.ts) run separately.
