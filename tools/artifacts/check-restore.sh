#!/usr/bin/env bash
# Compare two frozen snapshots using read-only psql services. No database or object writes.
set -euo pipefail
umask 077
if [[ $# != 4 || ! $1 =~ ^[A-Za-z0-9_.-]+$ || ! $2 =~ ^[A-Za-z0-9_.-]+$ || $1 == "$2" ]]; then
  echo 'Usage: check-restore.sh source_service restored_service source_objects restored_objects' >&2
  exit 2
fi
if [[ ! -d "$3" || ! -d "$4" || "$3" -ef "$4" || -L "$3" || -L "$4" ]]; then
  echo 'Provide two distinct, read-only snapshot directories.' >&2
  exit 2
fi
cd_script=$(cd -- "$(dirname -- "$0")" && pwd)
reports=$(mktemp -d)
trap 'rm -f -- "$reports"/{before,after} && rmdir -- "$reports"' EXIT
inspect() {
  local database=$1 root=$2 report=$3
  local -a sql=(psql -X -q -v ON_ERROR_STOP=1 "service=$database")
  "${sql[@]}" -A -t -f "$cd_script/check-catalog.sql" >"$report"
  "${sql[@]}" -f "$cd_script/release-files.sql" | python3 -I "$cd_script/verify-storage.py" "$root"
}
inspect "$1" "$3" "$reports/before"
inspect "$2" "$4" "$reports/after"
if ! cmp -s "$reports/before" "$reports/after"; then
  echo 'Database fingerprints differ. Keep the restored system offline.' >&2
  exit 1
fi
special=$(find "$3" "$4" ! -type d ! -type f -print -quit)
if [[ -n "$special" ]] ||
    ! diff -qr -- "$3" "$4" > /dev/null 2>&1; then
  echo 'Object copies differ or contain non-regular files. Keep the restored system offline.' >&2
  exit 1
fi
echo "Database fingerprints and storage copies agree. Check external entitlements and intervening erasures before recovery."
