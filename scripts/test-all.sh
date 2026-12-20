#!/usr/bin/env bash
# Linux/macOS equivalent of test-all.ps1. Usage: scripts/test-all.sh [--skip-e2e]
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
source ~/.hg_env.sh 2>/dev/null || true
unset PYTHONPATH
step() { echo "==> $1"; shift; "$@"; }
# Generated files go to artifacts/test-output. The run fails if the published docs artifacts change meanwhile.
docs_state() { (cd "$root/docs" && find screenshots evaluation -type f -exec cksum {} + | sort); }
docs_before="$(docs_state)"
check_docs() {
  local status=$?
  echo "==> Published docs artifacts unchanged"
  if ! diff <(echo "$docs_before") <(docs_state); then
    echo "Files in docs/ changed during the run (listed above). Tests must write to artifacts/test-output." >&2
    status=1
  fi
  [ "$status" -ne 0 ] || echo "All checks passed. Test output: $root/artifacts/test-output"
  exit "$status"
}
trap check_docs EXIT
step "Backend build" dotnet build "$root/backend/HandlerGuard.sln" --nologo -v q
step "Backend tests" dotnet test "$root/backend/HandlerGuard.sln" --no-build --nologo
cd "$root/frontend"
step "Frontend lint" npm run lint
step "Frontend format check" npm run format:check
step "Frontend typecheck" npm run typecheck
step "Frontend unit tests" npm test
step "Frontend build" npm run build
[ "${1:-}" = "--skip-e2e" ] || step "Playwright E2E" npm run e2e
