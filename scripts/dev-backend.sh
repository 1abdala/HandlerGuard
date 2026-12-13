#!/usr/bin/env bash
# Linux helper used during development: build and run the API in the background (logs in .run/api.log).
set -euo pipefail
cd "$(dirname "$0")/.."
source ~/.hg_env.sh 2>/dev/null || true
mkdir -p .run
if [ -f .run/api.pid ] && kill -0 "$(cat .run/api.pid)" 2>/dev/null; then kill "$(cat .run/api.pid)"; sleep 1; fi
dotnet build backend/HandlerGuard.Api -v q --nologo 2>&1 | tail -3
cd backend/HandlerGuard.Api
setsid nohup dotnet bin/Debug/net10.0/HandlerGuard.Api.dll "$@" > ../../.run/api.log 2>&1 &
echo $! > ../../.run/api.pid
for i in $(seq 1 30); do curl -fs localhost:5080/api/health >/dev/null 2>&1 && { echo "API up (pid $(cat ../../.run/api.pid))"; exit 0; }; sleep 1; done
echo "API failed to start"; tail -20 ../../.run/api.log; exit 1
