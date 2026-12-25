#!/usr/bin/env bash
# Run from the repository root with kind, kubectl, Docker and the web and .NET builds available.
set -euo pipefail
umask 077
unset NUPLANE_AZURE_PROOF
mkdir -p .artifacts/kubernetes
config="$PWD/.artifacts/kubernetes/operator.config"
if [[ " $* " == *" --keep-preview "* ]]; then
  config="$PWD/.artifacts/kubernetes/preview.config"
  if [[ " $* " == *" --managed-kubernetes "* ]]; then config="$PWD/.artifacts/kubernetes/managed-preview.config"; fi
fi
if [[ -e "$config" ]]; then
  echo "An isolated cluster configuration already exists. Finish or clean up that run first." >&2
  exit 1
fi
name="packboat-$(openssl rand -hex 4)"
node="kindest/node:v1.33.4@sha256:25a6018e48dfcaee478f4a59af81157a437f15e6e140bf103f85a2e7cd0cbbf2"
docker image inspect "$node" >/dev/null
export KIND_EXPERIMENTAL_DOCKER_NETWORK="$name"
docker network create --driver bridge --subnet "${PACKBOAT_TEST_KIND_SUBNET:-10.228.214.0/24}" "$name" >/dev/null
cleanup() {
  KUBECONFIG="$config" kind delete cluster --name "$name" --kubeconfig "$config"
  if docker network inspect "$name" >/dev/null 2>&1; then docker network rm "$name" >/dev/null; fi
  rm -f "$config"
}
trap cleanup EXIT
if [[ " $* " == *" --managed-kubernetes "* ]]; then
  KUBECONFIG="$config" kind create cluster --name "$name" --kubeconfig "$config" --image "$node" --wait 120s --config=- <<'EOF'
kind: Cluster
apiVersion: kind.x-k8s.io/v1alpha4
containerdConfigPatches:
- |-
  [plugins."io.containerd.grpc.v1.cri".registry]
    config_path = "/etc/containerd/certs.d"
EOF
else
  KUBECONFIG="$config" kind create cluster --name "$name" --kubeconfig "$config" --image "$node" --wait 120s
fi
PACKBOAT_PILOT_SUBNET_SERVICES="${PACKBOAT_PILOT_SUBNET_SERVICES:-10.228.211.112/28}" \
  npm --prefix src/Web run test:e2e -- "${1:-Sqlite}" --application-definitions --local-kubernetes "${@:2}"
