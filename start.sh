#!/bin/bash
set -e

# Validate the optional per-replica budget before touching a running container.
pool_args=()
if [[ -n ${Database__Pool__MaximumSize+x} ]]; then
  if [[ ! $Database__Pool__MaximumSize =~ ^[1-9][0-9]{0,8}$ ]]; then
    echo "Database__Pool__MaximumSize must be a positive integer (up to nine digits)." >&2
    exit 2
  fi
  pool_args+=(-e Database__Pool__MaximumSize)
fi
if [[ -n ${Database__Pool__MinimumSize+x} ]]; then
  if [[ ! $Database__Pool__MinimumSize =~ ^(0|[1-9][0-9]{0,8})$ ]] ||
     (( Database__Pool__MinimumSize > ${Database__Pool__MaximumSize:-100} )); then
    echo "Invalid Database__Pool__MinimumSize for the selected budget." >&2
    exit 2
  fi
  pool_args+=(-e Database__Pool__MinimumSize)
fi
if [[ -n ${Database__ApplicationName:-} ]]; then
  pool_args+=(-e Database__ApplicationName)
fi
for key in Database__Pool__IdleLifetimeSeconds Database__Pool__PruningIntervalSeconds; do
  if [[ -v $key ]]; then
    if [[ ! ${!key} =~ ^[1-9][0-9]{0,8}$ ]]; then
      echo "$key must be a positive integer in seconds." >&2
      exit 2
    fi
    pool_args+=(-e "$key")
  fi
done
if [[ -v Database__Pool__IdleLifetimeSeconds && -v Database__Pool__PruningIntervalSeconds ]] &&
   (( Database__Pool__IdleLifetimeSeconds < Database__Pool__PruningIntervalSeconds )); then
  echo "Database pool idle lifetime must cover the pruning interval." >&2
  exit 2
fi

SCRIPT_DIR="$( cd "$( dirname "${BASH_SOURCE[0]}" )" && pwd )"
# Set IMAGE_REPO=ghcr.io/philfanzhou/quaestura to run a published release instead of a local build.
IMAGE_REPO="${IMAGE_REPO:-quaestura}"
IMAGE_TAG="${IMAGE_TAG:-latest}"
IMAGE_NAME="${IMAGE_REPO}:${IMAGE_TAG}"
CONTAINER_NAME="quaestura"
NETWORK_NAME="quaestura-net"
# HTTP listen port is hardcoded to 5007 inside the container (Program.cs).
# Port is the host port mapped to the container's 5007.
Port="5007"

CONSUL_HTTP_ADDR="${CONSUL_HTTP_ADDR:-host.docker.internal:8500}"
CONSUL_TOKEN="${CONSUL_TOKEN:-}"

DB_NAME="quaestura"

docker network inspect "$NETWORK_NAME" >/dev/null 2>&1 || docker network create "$NETWORK_NAME"

if [ -n "$(docker ps -q --filter "name=^/${CONTAINER_NAME}$")" ]; then
    echo "Container is already running, stopping it..."
    docker stop "$CONTAINER_NAME"
fi
if [ -n "$(docker ps -aq --filter "name=^/${CONTAINER_NAME}$")" ]; then
    echo "Removing old container..."
    docker rm "$CONTAINER_NAME"
fi

docker run -d \
  --name "$CONTAINER_NAME" \
  --restart unless-stopped \
  --network "$NETWORK_NAME" \
  --add-host=host.docker.internal:host-gateway \
  -p "${Port}:5007" \
  -e TZ=Asia/Shanghai \
  -e WorksheetCatalog__ReaderKey \
  -e WorksheetCatalog__LayoutKey \
  -e CONSUL_HTTP_ADDR="${CONSUL_HTTP_ADDR}" \
  -e CONSUL_TOKEN="${CONSUL_TOKEN}" \
  "${pool_args[@]}" \
  -e Database__Name="${DB_NAME}" \
  -e APP_TITLE="${CONTAINER_NAME}" \
  "$IMAGE_NAME"

echo "${CONTAINER_NAME} started"
