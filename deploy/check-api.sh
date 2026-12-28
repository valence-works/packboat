#!/usr/bin/env bash
# Checks before a release that programs for an earlier one keep working: deploy/check-api.sh 1.2.0
# From 1.0, it compares with the newest release of the same major version, whatever a pull request did to the file since.
set -euo pipefail
version=$1 major=${1%%.*}
cd "$(dirname "$0")/.."
released=tests/Packboat.Tests/Api/openapi-released.json
cmp tests/Packboat.Tests/Api/openapi.json "$released" || { echo "Copy openapi.json over openapi-released.json first, in a pull request. From then on, nothing in it can disappear."; exit 1; }
[ "$major" != 0 ] || exit 0
before=$(git ls-remote --tags --refs origin | { grep --only-matching --extended-regexp "refs/tags/v$major\.[0-9]+\.[0-9]+$" || true; } | sort --version-sort | tail -1)
[ -n "$before" ] || exit 0
echo "Comparing with ${before#refs/tags/}."
git fetch --quiet --depth 1 origin "$before"
trap 'git checkout --quiet -- "$released"' EXIT
git show "FETCH_HEAD:$released" > "$released"
dotnet test --project tests/Packboat.Tests -- --filter-method "*Nothing_that_was_released_has_disappeared"
