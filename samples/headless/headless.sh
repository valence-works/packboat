#!/usr/bin/env bash
# From an empty server to an application in Azure, without opening a browser.
# Usage, as root on a new Ubuntu 24.04 server: headless.sh <address> <package.nupkg> <expected text> [installation options]
# Installation options: nothing for a Packboat without a website, or for example:
#   --sign-in provider --provider https://login.microsoftonline.com/<tenant>/v2.0 --client-id <id> --verified-email-claim xms_edov --email <owner>
# From the environment: AZURE_TENANT, AZURE_SUBSCRIPTION, AZURE_CLIENT, AZURE_GROUP, AZURE_SECRET, REGISTRY (its name in Azure), ENVIRONMENT (optional),
# and PACKBOAT_CLIENT_SECRET for a provider. Running it again goes on where it stopped, but first let a build or deployment finish.
set -euo pipefail
address=$1 package=$2 expected=$3; shift 3
[ $# -gt 0 ] || set -- --sign-in nobody
environment=${ENVIRONMENT:-headless}
: "${AZURE_TENANT:?}" "${AZURE_SUBSCRIPTION:?}" "${AZURE_CLIENT:?}" "${AZURE_GROUP:?}" "${AZURE_SECRET:?}" "${REGISTRY:?}"
[ -f "$package" ] || { echo "There is no $package" >&2; exit 1; }
say() { echo "$(date -u +%T) $*"; }

if ! command -v docker >/dev/null; then say "Installing Docker"; curl -fsSL https://get.docker.com | sh >/root/docker-install.log 2>&1 || { tail /root/docker-install.log >&2; exit 1; }; fi
command -v jq >/dev/null || { apt-get update -qq; apt-get install -y -qq jq >/dev/null; }

if ! command -v packboat >/dev/null || [ ! -f /root/packboat.key ]; then
  if ! command -v packboat >/dev/null || ! packboat status >/dev/null 2>&1; then
    say "Installing Packboat"
    release=https://github.com/valence-works/packboat/releases/latest/download
    curl -fsSLO $release/packboat; curl -fsSL $release/packboat.sha256 | sha256sum --check
    chmod +x packboat
    ./packboat install --address "$address" --https caddy --organization Proof --backup-to none "$@" </dev/null
  fi
  (umask 077; packboat key create --name proof --days 1 > /root/packboat.key.new)
  mv /root/packboat.key.new /root/packboat.key
fi

api=https://$address/api/v1
# The key and the body go through files that only exist in memory, so no secret is in the list of processes.
call() { # method path [json, or @file for a package]
  local answer status body=()
  case ${3:-} in
    '') ;;
    @*) body=(-H 'Content-Type: application/octet-stream' --data-binary "$3") ;;
    *) body=(--json @/dev/fd/3) ;;
  esac
  answer=$(printf 'header = "Authorization: Bearer %s"\n' "$(cat /root/packboat.key)" |
    curl -sS --config - -X "$1" -w '\n%{http_code}' "${body[@]}" "$api$2" 3< <(printf %s "${3:-}")) || return 1
  status=${answer##*$'\n'} answer=${answer%$'\n'*}
  [[ $status = 2* ]] || { echo "$1 $2 gave $status: $answer" >&2; return 1; }
  echo "$answer"
}
follow() { # path: shows every new status and prints the end
  local row last='' now
  while row=$(call GET "$1"); do
    now=$(jq -r '[.status, .step // empty] | join(" ")' <<< "$row")
    [ "$now" = "$last" ] || say "  $now" >&2; last=$now
    case $(jq -r .status <<< "$row") in
      succeeded) echo "$row"; return ;;
      failed) jq -r .error <<< "$row" >&2; return 1 ;;
      waiting) echo "This waits for a yes, but the script gave one" >&2; return 1 ;;
    esac
    sleep 5
  done
  return 1
}

# A new name or certificate can take a moment.
curl -sS --connect-timeout 5 --retry 24 --retry-delay 5 --retry-all-errors -o /dev/null "$api/me"
me=$(call GET /me)
say "Signed in as $(jq -c . <<< "$me")"
say "Connecting Azure"
login=$(jq -n '{name: "azure", tenant: env.AZURE_TENANT, subscription: env.AZURE_SUBSCRIPTION, client: env.AZURE_CLIENT, resourceGroup: env.AZURE_GROUP, secret: env.AZURE_SECRET}')
for attempt in $(seq 20); do # A new login can take minutes in Azure.
  problem=$(call POST /azure-connections "$login" 2>&1 >/dev/null) && break
  echo "$problem" >&2
  [[ $problem = *azure-not-ready* && $attempt -lt 20 ]] || exit 1
  sleep 20
done
say "Creating the registry and the environment"
registry=$(call POST /azure-registries "$(jq -n '{name: "images", connection: "azure", azureName: env.REGISTRY, approve: true}')" | jq -r .id)
place=$(call POST /environments "$(jq -n --arg name "$environment" '{name: $name, connection: "azure", approve: true}')" | jq -r .id)
follow "/infrastructure-changes/$registry" >/dev/null
follow "/infrastructure-changes/$place" >/dev/null

say "Building an image from $(basename "$package")"
call POST /projects '{"name": "hello", "registry": "images", "settings": {"CShells":{"Shells":{"demo":{"Configuration":{"WebRouting":{"Path":"demo"}},"Features":{"Hello":true}}}}}}' | jq -c .
uploaded=$(call POST /projects/hello/packages "@$package")
build=$(call POST /projects/hello/builds "$(jq '{packages: {(.id): .version}}' <<< "$uploaded")" | jq -r .id)
image=$(follow "/projects/hello/builds/$build" | jq -r .image)
say "Published $image"

say "Deploying"
saved=$(call POST /applications "$(jq -n --arg image "$image" '{name: "hello", file: ({packboat: 1, name: "Hello", services: {web: {image: $image, port: 8080, health: "/demo/hello"}}} | tojson)}')")
jq -c . <<< "$saved"
call POST "/applications/hello/environments/$environment/check" '{}' | jq .
change=$(call POST "/applications/hello/environments/$environment/deploy" "$(jq '{version}' <<< "$saved")" | jq -r .id)
follow "/applications/hello/environments/$environment/changes/$change" >/dev/null
url=$(call GET "/applications/hello/environments/$environment" | jq -r .address)
answer=$(curl -fsS "${url%/}/demo/hello")
[ "$answer" = "$expected" ] || { echo "$url says: $answer" >&2; exit 1; }
say "$url says: $answer"
