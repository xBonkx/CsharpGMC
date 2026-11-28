#!/usr/bin/env bash
# Read-only candidate inventory at a tracked commit. No checkout or database access.
set -euo pipefail
if (( $# > 1 )); then echo 'Usage: bash tools/local-qa/legacy-storage-inventory.sh [commit-or-ref]' >&2; exit 2; fi
root=$(git rev-parse --show-toplevel)
cd "$root"
commit=$(git rev-parse --verify --end-of-options "${1:-HEAD}^{commit}")
printf '# commit\t%s\n' "$commit"
printf 'scope\tmatch\tpath\n'
scan() {
    local label=$1 pattern=$2 status=0 matches path scope
    matches=$(git grep --full-name -I -l -i -E -e "$pattern" "$commit" -- .) || status=$?
    if (( status > 1 )); then return "$status"; fi
    if (( status == 1 )); then return 0; fi
    while IFS= read -r path; do
        path=${path#"$commit:"}
        case "$path" in
            src/*) scope=runtime-source ;;
            tests/*) scope=test ;;
            tools/*) scope=tool ;;
            docs/*|*.md|schema_reference.sql) scope=history-or-doc ;;
            *) scope=other ;;
        esac
        printf '%s\t%s\t%s\n' "$scope" "$label" "$path"
    done <<< "$matches"
}
# Distinct categories are intentional: one file may match several candidate classes.
scan provider 'Microsoft[.]Data[.]Sqlite|System[.]Data[.]SQLite|Sqlite(Connection|Command|Transaction|DataReader|Exception|ConnectionStringBuilder)|sqlite3|SQLITEPCLRaw'
scan legacy-api '(^|[^[:alnum:]_])(Database[.](OpenBase|Open|EnsureSchema|GetMeta|SetMeta|TableExists|CompareVersions)|RowWriter[.]|Migrations[.]AddMissingColumns|Seeding[.]Run|Catalog[.](Entries|PriceHistory|ItemId|Unit))([[:space:](]|[[:alnum:]_]|$)'
scan file-sql 'sqlite_master|PRAGMA[[:space:]]|Data Source=:memory:|base[.]db|pto[.]sqlite3'
scan mention 'SQLite'
