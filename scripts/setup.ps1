<#
.SYNOPSIS  One-time setup: verifies prerequisites and installs dependencies (Windows PowerShell 5.1+ or PowerShell 7).
.EXAMPLE   .\scripts\setup.ps1
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

function Require($cmd, $hint) {
    if (-not (Get-Command $cmd -ErrorAction SilentlyContinue)) { throw "'$cmd' was not found. $hint" }
}
Require dotnet 'Install the .NET 10 SDK: https://dotnet.microsoft.com/download'
Require node   'Install Node.js 22 LTS: https://nodejs.org'
Require npm    'npm ships with Node.js.'

$dotnet = [version](dotnet --version).Split('-')[0]
if ($dotnet.Major -lt 10) { throw ".NET SDK 10 or newer is required (found $dotnet)." }
# The frontend toolchain (Vite 8) needs Node 20.19+ or 22.12+; Node 22 LTS is what CI uses.
$node = [version](node -p 'process.versions.node')
$nodeOk = ($node.Major -eq 20 -and $node.Minor -ge 19) -or ($node.Major -eq 22 -and $node.Minor -ge 12) -or ($node.Major -gt 22)
if (-not $nodeOk) { throw "Node.js 20.19+ or 22.12+ is required (found $node). Install Node.js 22 LTS: https://nodejs.org" }

Write-Host '==> Restoring backend packages' -ForegroundColor Cyan
dotnet restore "$root\backend\HandlerGuard.sln"
if ($LASTEXITCODE) { throw 'dotnet restore failed' }

Write-Host '==> Installing frontend packages' -ForegroundColor Cyan
Push-Location "$root\frontend"
try {
    npm ci
    if ($LASTEXITCODE) { throw 'npm ci failed' }
    Write-Host '==> Installing the Playwright browser (only needed for end-to-end tests)' -ForegroundColor Cyan
    npx playwright install chromium
    # Only the end-to-end tests need the browser, so a failure here must not stop the setup, but it must not be silent either.
    if ($LASTEXITCODE) { Write-Warning 'The Playwright browser could not be installed. The app runs without it; to run the end-to-end tests, retry later with: cd frontend; npx playwright install chromium' }
} finally { Pop-Location }

Write-Host 'Setup complete. Start the app with .\scripts\run.ps1' -ForegroundColor Green
