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
if ([int](node -p "process.versions.node.split('.')[0]") -lt 20) { throw 'Node.js 20 or newer is required.' }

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
} finally { Pop-Location }

Write-Host 'Setup complete. Start the app with .\scripts\run.ps1' -ForegroundColor Green
