#!/usr/bin/env bash
set -euo pipefail
umask 077

# Credentials are exact-blob SAS URLs injected by Batch. Never echo or trace them.
put() {
  curl --silent --show-error --fail --max-time 480 --retry 2 -H 'x-ms-version: 2023-11-03' -H 'x-ms-blob-type: BlockBlob' -T "$1" "$2" >/dev/null
}
claim_code=$(curl --silent --show-error --max-time 20 --output /dev/null --write-out '%{http_code}' \
  -X PUT -H 'x-ms-version: 2023-11-03' -H 'x-ms-blob-type: BlockBlob' -H 'If-None-Match: *' --data '' "$NU_CLAIM_URL")
case "$claim_code" in
  201) ;;
  409|412) exit 0 ;;
  *) printf 'Could not claim this attempt (HTTP %s).\n' "$claim_code" >&2; exit 1 ;;
esac

printf '%s' "$NU_JOB" | base64 --decode > job.json
read -r org project operation package parent kind baseline < <(python3 - <<'PY'
import json, uuid
with open('job.json') as f:
    job = json.load(f)
keys = ['organizationId', 'projectId', 'operationId', 'packageId', 'parentId']
automatic = job.get('automatic')
print(*(uuid.UUID(job[k]).hex if job[k] is not None else '-' for k in keys), job['kind'],
      uuid.UUID(automatic['baselinePlanId']).hex if automatic else '-')
PY
)
workspace="workspace/$org/$project"
result="$workspace/jobs/$operation"
mkdir -p "$result"
if [[ "$kind" == 0 ]]; then
  mkdir -p "$workspace/packages"
  mv source "$workspace/packages/$package.nupkg"
  if [[ "$baseline" != '-' ]]; then
    mkdir -p "$workspace/jobs/$baseline"
    mv baseline.zip "$workspace/jobs/$baseline/inputs.zip"
  fi
  output=inputs.zip
elif [[ "$kind" == 1 ]]; then
  mkdir -p "$workspace/jobs/$parent"
  unzip -q source -d "$workspace/jobs/$parent"
  output=verified-image.tar
else
  exit 2
fi
printf '%s  runner.tar\n' "$NU_RUNNER_SHA" | sha256sum -c --status
sudo -n docker load --input runner.tar >/dev/null

# Only this job's VM exposes its Docker socket. The runner gets the inputs and workspace, without Azure credentials.
sudo -n docker run --rm --network bridge --user "$(id -u):$(id -g)" \
  --group-add "$(stat -c %g /var/run/docker.sock)" -e HOME=/tmp -v /var/run/docker.sock:/var/run/docker.sock \
  -v "$PWD/workspace:/work/workspace" -v "$PWD/job.json:/work/job.json:ro" \
  nuplane-azure-runner:staging bash -ec '
    # Batch VMs may use the classic Docker image store. A separate builder can export OCI archives on either store.
    if [[ "$1" == 1 ]]; then
      builder=$(docker buildx create --driver docker-container --use \
        --driver-opt image=moby/buildkit:v0.35.1@sha256:baf6138eb8c37644800c7c913fba051e840ebb9ba13eaf92d92ef9a1712d0b4c)
      cleanup() { docker buildx rm "$builder" >/dev/null || echo "Could not remove the temporary builder." >&2; }
      trap cleanup EXIT
    fi
    dotnet /app/Nuplane.Portal.Runner.dll --execute-job /work/workspace /work/job.json
  ' runner "$kind" &
runner_pid=$!
status=0
while kill -0 "$runner_pid" >/dev/null 2>&1; do
  for name in stage log; do
    if [[ "$name" == stage ]]; then file="$result/stage.json"; url="$NU_STAGE_URL"; else file="$result/build.log"; url="$NU_LOG_URL"; fi
    if [[ -s "$file" ]]; then cp "$file" "$name.snapshot"; put "$name.snapshot" "$url" || true; fi
  done
  sleep 3
done
wait "$runner_pid" || status=$?
if [[ -f "$result/build.log" ]]; then put "$result/build.log" "$NU_LOG_URL" || true; fi
if [[ "$status" == 0 ]]; then
  if [[ -f "$result/$output" ]]; then
    put "$result/$output" "$NU_OUTPUT_URL"
  elif [[ "$kind" != 0 || "$baseline" == '-' ]]; then
    exit 1
  fi
fi
# Readers treat result.json as the commit marker for the previous transfer.
if [[ -f "$result/result.json" ]]; then put "$result/result.json" "$NU_RESULT_URL"; fi
exit "$status"
