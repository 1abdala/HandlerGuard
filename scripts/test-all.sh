#!/usr/bin/env bash
# Linux/macOS equivalent of test-all.ps1. Usage: scripts/test-all.sh [--skip-e2e]
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
source ~/.hg_env.sh 2>/dev/null || true
unset PYTHONPATH
step() { echo "==> $1"; shift; "$@"; }
step "Backend build" dotnet build "$root/backend/HandlerGuard.sln" --nologo -v q
step "Backend tests" dotnet test "$root/backend/HandlerGuard.sln" --no-build --nologo
cd "$root/frontend"
step "Frontend lint" npm run lint
step "Frontend format check" npm run format:check
step "Frontend typecheck" npm run typecheck
step "Frontend unit tests" npm test
step "Frontend build" npm run build
[ "${1:-}" = "--skip-e2e" ] || step "Playwright E2E" npm run e2e
echo "All checks passed."
