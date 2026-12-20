<#
.SYNOPSIS  Runs every check: backend xUnit (incl. diagnostic benchmark), frontend lint/typecheck/format/Vitest/build, Playwright E2E.
.DESCRIPTION  Generated files go to artifacts/test-output. The run fails if the published files in docs/screenshots or
              docs/evaluation change meanwhile; scripts/generate-docs-artifacts.ps1 replaces those on purpose.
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
function Get-DocsState {
    Get-ChildItem "$root/docs/screenshots", "$root/docs/evaluation" -Recurse -File |
        ForEach-Object { "$((Get-FileHash $_.FullName).Hash)  $($_.FullName)" }
}

$docsBefore = @(Get-DocsState)
$docsChanged = @()
try {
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
} finally {
    # Also checked when a step failed: the next run would otherwise take the changed files as its starting point.
    Write-Host '==> Published docs artifacts unchanged' -ForegroundColor Cyan
    $docsChanged = @(Compare-Object $docsBefore @(Get-DocsState) | ForEach-Object { $_.InputObject.Substring(66) } | Sort-Object -Unique)
    $docsChanged | ForEach-Object { Write-Host "  changed: $_" -ForegroundColor Red }
}
if ($docsChanged) { throw "$($docsChanged.Count) file(s) in docs/ changed during the run (listed above). Tests must write to artifacts/test-output." }
Write-Host "Test output: $(Join-Path $root 'artifacts\test-output')"
Write-Host 'All checks passed.' -ForegroundColor Green
