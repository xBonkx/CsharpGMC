#!/usr/bin/env bash
# Read-only candidate inventory at a tracked commit. No checkout or database access.
set -euo pipefail
if (( $# > 1 )); then echo 'Usage: bash tools/local-qa/legacy-storage-inventory.sh [commit-or-ref]' >&2; exit 2; fi
root=$(git rev-parse --show-toplevel)
cd "$root"
commit=$(git rev-parse --verify --end-of-options "${1:-HEAD}^{commit}")
tmp=$(mktemp)
trap 'rm -f -- "$tmp"' EXIT
printf '# commit\t%s\n' "$commit"
printf 'scope\tmatch\tpath\n'
emit() {
    local label=$1 path=$2 scope
    # The output is TSV: refuse ambiguous record delimiters rather than silently corrupt paths.
    if [[ "$path" == *$'\t'* || "$path" == *$'\n'* || "$path" == *$'\r'* ]]; then
        echo 'Inventory cannot represent a tracked path containing a tab or newline.' >&2; return 2
    fi
    case "$path" in
        src/Directory.Build.targets) scope=runtime-guard ;;
        src/*) scope=runtime-source ;;
        tests/GmcSmeta.Core.Tests/Legacy/*|tests/GmcSmeta.Core.Tests/LegacyFileDatabaseFixture.cs) scope=historical-test-implementation ;;
        tests/*) scope=test ;;
        tools/*|.github/workflows/*) scope=tool ;;
        docs/*|*.md|schema_reference.sql) scope=history-or-doc ;;
        *) scope=other ;;
    esac
    printf '%s\t%s\t%s\n' "$scope" "$label" "$path"
}
scan() {
    local label=$1 pattern=$2 status=0 path
    git grep --full-name -I -l -z -i -E -e "$pattern" "$commit" -- . > "$tmp" || status=$?
    if (( status > 1 )); then return "$status"; fi
    if (( status == 1 )); then return 0; fi
    while IFS= read -r -d '' path; do
        emit "$label" "${path#"$commit:"}"
    done < "$tmp"
}
# Path-based entries include historical helpers without provider tokens and archived DDL.
git ls-tree -r --name-only -z "$commit" > "$tmp"
while IFS= read -r -d '' path; do
    case "$path" in
        tests/GmcSmeta.Core.Tests/Legacy/*|tests/GmcSmeta.Core.Tests/LegacyFileDatabaseFixture.cs) emit historical-implementation "$path" ;;
        schema_reference.sql) emit archived-schema "$path" ;;
        *.db|*.sqlite|*.sqlite3|*.db-wal|*.db-shm) emit tracked-database-file "$path" ;;
    esac
done < "$tmp"
# One file may match multiple categories. Source assertions/comments remain candidates,
# not proof of executable use. Boundary characters exclude SqlServerDatabase.Open.
scan provider 'Microsoft[.]Data[.]Sqlite|System[.]Data[.]SQLite|Sqlite(Connection|Command|Transaction|DataReader|Exception|ConnectionStringBuilder|OpenMode|CacheMode|Parameter|Type|Factory)|sqlite3|SQLITEPCLRaw'
scan legacy-api '(^|[^[:alnum:]_])(Database[.](OpenBase|Open|EnsureSchema|GetMeta|SetMeta|TableExists|CompareVersions|StampVersion|CheckVersion|Exec)|RowWriter|Migrations[.]AddMissingColumns|Seeding[.]Run|Catalog[.](Entries|PriceHistory|ItemId|Unit)|Schema[.](Version|Ddl)|Legacy(FileDatabaseFixture|Documents|ActRead|Area|CatalogRead|Catalog|ChangeLog|Trash)|PositionEditor(Apply)?|SchemaData|OldProgramException|InitLock)([^[:alnum:]_]|$)'
scan file-sql 'sqlite_master|(^|[^#[:alnum:]_])PRAGMA[[:space:]]+[[:alnum:]_]+|Data Source=:memory:|base[.]db|pto[.]sqlite3'
scan mention 'SQLite'
