#!/usr/bin/env bash
# Packs the .NET client: deploy/pack-client.sh 1.2.0 <folder>
# From 1.0, it refuses a client that lacks something which the newest release before it had.
set -euo pipefail
version=$1 folder=$2
root=$(cd "$(dirname "$0")/.." && pwd)
major=${version%%.*} check=()
if [ "$major" != 0 ]; then
  published=$(curl --silent --show-error --location --retry 3 --write-out '\n%{http_code}' "${PACKBOAT_FEED:-https://api.nuget.org/v3-flatcontainer}/valenceworks.packboat.client/index.json")
  case ${published##*$'\n'} in
    # An answer without versions stops this script, because a release without a comparison could break programs.
    200) versions=$(jq --raw-output '.versions[]' <<<"${published%$'\n'*}")
         [ -n "$versions" ] || { echo "nuget.org gave no versions, so nothing can be compared."; exit 1; }
         before=$(printf '%s\n' "$versions" "$version" | { grep -E "^$major\.[0-9]+\.[0-9]+$" || true; } | sort --version-sort --unique | grep --before-context 1 --line-regexp --fixed-strings "$version" | head -1);;
    404) before=$version;;
    *) echo "nuget.org gave ${published##*$'\n'}, so nothing can be compared."; exit 1;;
  esac
  if [ "$before" != "$version" ]; then
    echo "Comparing with $before."
    check=(-p:EnablePackageValidation=true "-p:PackageValidationBaselineVersion=$before")
  fi
fi
mkdir -p "$folder"
folder=$(cd "$folder" && pwd)
# The package is also for .NET 11, but global.json picks the SDK of .NET 10 for everybody in the repository.
cd /
dotnet pack "$root/src/Client" --output "$folder" -p:ForNet11=true -p:Version="$version" -p:ContinuousIntegrationBuild=true "${check[@]}"
