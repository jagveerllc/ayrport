# Checks for operators

Read-only checks of the versions in an installation's database and storage. They print no titles, people or contents. To make a title, use the
format's own command instead ([Engines and tools](../../docs/engines.md)).

| File | For |
| --- | --- |
| `check-catalog.sql` | Whether the catalog is whole, with fingerprints that compare two copies of it |
| `release-files.sql`, `verify-storage.py` | Whether every stored file is there and unchanged |
| `check-restore.sh` | Both, for a restored copy beside its original ([restore](../../docs/operations.md)) |
| `review-release.sql` | The files of one version that is offered for sale, for a review ([paid titles](../../docs/paid-artifacts.md)) |
| `operations.sql` | Uploads, storage and plays that need attention, for monitoring |

Run `python3 -I tools/artifacts/test_storage.py` after a change.
