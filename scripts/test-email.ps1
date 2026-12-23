<#
.SYNOPSIS  Sends one test email with the HANDLERGUARD_Email__* variables of this PowerShell window. Never shows the password.
.EXAMPLE   .\scripts\test-email.ps1
#>
$ErrorActionPreference = 'Stop'
$api = Join-Path (Split-Path -Parent $PSScriptRoot) 'backend\HandlerGuard.Api'
dotnet build $api --nologo -v q
if ($LASTEXITCODE) { throw 'Build failed' }
dotnet run --project $api --no-build --no-launch-profile -- --test-email
exit $LASTEXITCODE
