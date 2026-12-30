# Studio checks

Run `test/creation/check.sh` from a clean checkout using Python 3.10 or newer.
The suite checks the packaging CLI and desktop uploader. Run the
[manifest and project contract tests](../../spec/artifacts/README.md) separately. For runtime checks see [the artifact tests](../artifacts/)
and [Studio workflows](../e2e/specs/stack/artifact-workspace.spec.ts).

The [baseline](artifact-baseline.md) records the original pre-cutover test environment.
