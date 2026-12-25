#!/usr/bin/env bash
# Builds a version of Packboat for one server: its three images in the local Docker, and the packboat command in the given folder.
set -euo pipefail
version=${1:?Usage: build.sh <version> <folder>}
output=${2:?Usage: build.sh <version> <folder>}
cd "$(dirname "$0")/../.."

for program in portal worker runner; do
  docker build --platform linux/amd64 --file deploy/azure/Dockerfile --target "$program" \
    --label org.opencontainers.image.source=https://github.com/valence-works/packboat \
    --label org.opencontainers.image.version="$version" \
    --label org.opencontainers.image.licenses=MIT \
    --tag "ghcr.io/valence-works/packboat-$program:$version" .
done
dotnet publish src/Cli -c Release -r linux-x64 -p:Version="$version" -o "$output"
