<#
.SYNOPSIS  Regenerates the PUBLISHED evaluation reports and screenshots in docs/. Never run by the tests or by CI.
.DESCRIPTION
    Runs the tests that generate the files (they write to artifacts/test-output), then, after a confirmation, copies the
    results over the files of the same name in docs/evaluation and docs/screenshots. If anything fails, or you do not
    confirm, docs/ is left as it was. Other files in those folders are never touched.
.PARAMETER Only         Evaluation or Screenshots. Default: both.
.PARAMETER Destination  Folder that receives evaluation/ and screenshots/. Default: docs.
.PARAMETER Yes          Skip the confirmation.
.EXAMPLE   .\scripts\generate-docs-artifacts.ps1
.EXAMPLE   .\scripts\generate-docs-artifacts.ps1 -Only Evaluation -Destination C:\temp\preview
#>
param(
    [ValidateSet('Evaluation', 'Screenshots')][string]$Only,
    [string]$Destination,
    [switch]$Yes
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $Destination) { $Destination = Join-Path $root 'docs' }
$Destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
$output = Join-Path $root 'artifacts/test-output'
$kinds = if ($Only) { @($Only.ToLower()) } else { @('evaluation', 'screenshots') }

function Step($name, [scriptblock]$body) {
    Write-Host "==> $name" -ForegroundColor Cyan
    & $body
    if ($LASTEXITCODE) { throw "$name FAILED (exit $LASTEXITCODE); nothing in $Destination was changed" }
}

Write-Warning "This regenerates $($kinds -join ' and ') and then REPLACES files of the same name in $Destination"

# Start empty, so that only files produced by this run can be published.
foreach ($kind in $kinds) {
    $dir = Join-Path $output $kind
    if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
}

$evalOut = $env:HG_EVAL_OUT
$env:HG_EVAL_OUT = $null
try {
    Step 'Backend build' { dotnet build "$root/backend/HandlerGuard.sln" --nologo -v q }
    if ($kinds -contains 'evaluation') {
        Step 'Evaluation benchmarks' { dotnet test "$root/backend/HandlerGuard.sln" --no-build --nologo --filter 'FullyQualifiedName~HandlerGuard.Tests.Evaluation' }
    }
    if ($kinds -contains 'screenshots') {
        Push-Location "$root/frontend"
        try {
            Step 'Frontend build' { npm run build }
            Step 'Playwright end-to-end tests' { npm run e2e }
        } finally { Pop-Location }
    }
} finally { $env:HG_EVAL_OUT = $evalOut }

$files = foreach ($kind in $kinds) {
    $found = @(Get-ChildItem (Join-Path $output $kind) -File -ErrorAction SilentlyContinue)
    if (-not $found) { throw "No $kind files were generated; nothing in $Destination was changed" }
    foreach ($f in $found) { [pscustomobject]@{ Source = $f.FullName; Target = Join-Path (Join-Path $Destination $kind) $f.Name } }
}

Write-Host "`nReady to write:" -ForegroundColor Cyan
$files | ForEach-Object { Write-Host "  $(if (Test-Path $_.Target) { 'replace' } else { 'new    ' })  $($_.Target)" }
if (-not $Yes -and (Read-Host "Type 'yes' to write these $(@($files).Count) files") -ne 'yes') {
    Write-Host "Cancelled. The new files are still in $output"
    return
}
foreach ($f in $files) {
    New-Item -ItemType Directory -Force (Split-Path -Parent $f.Target) | Out-Null
    Copy-Item $f.Source $f.Target -Force
}
Write-Host "Wrote $(@($files).Count) files to $Destination. Check the tables in README.md against new evaluation reports." -ForegroundColor Green
