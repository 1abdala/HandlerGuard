<#
.SYNOPSIS  Runs every check: backend xUnit (incl. diagnostic benchmark), frontend lint/typecheck/format/Vitest/build, Playwright E2E.
.PARAMETER SkipE2E  Skip the browser tests (they take several minutes).
#>
param([switch]$SkipE2E)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
function Step($name, [scriptblock]$body) {
    Write-Host "==> $name" -ForegroundColor Cyan
    & $body
    if ($LASTEXITCODE) { throw "$name FAILED (exit $LASTEXITCODE)" }
}

Step 'Backend build' { dotnet build "$root\backend\HandlerGuard.sln" --nologo -v q }
Step 'Backend tests' { dotnet test "$root\backend\HandlerGuard.sln" --no-build --nologo }
Push-Location "$root\frontend"
try {
    Step 'Frontend lint'        { npm run lint }
    Step 'Frontend format check'{ npm run format:check }
    Step 'Frontend typecheck'   { npm run typecheck }
    Step 'Frontend unit tests'  { npm test }
    Step 'Frontend build'       { npm run build }
    if (-not $SkipE2E) { Step 'Playwright end-to-end tests' { npm run e2e } }
} finally { Pop-Location }
Write-Host 'All checks passed.' -ForegroundColor Green
