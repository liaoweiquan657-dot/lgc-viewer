[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [string]$DotnetPath = ''
)

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$solution = Join-Path $projectRoot 'LgcViewer.sln'

if ([string]::IsNullOrWhiteSpace($DotnetPath)) {
    $dotnetCommand = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($null -eq $dotnetCommand) {
        throw 'dotnet was not found on PATH. Install the .NET 8 SDK or pass -DotnetPath.'
    }
    $DotnetPath = $dotnetCommand.Source
}

if (-not (Test-Path -LiteralPath $DotnetPath -PathType Leaf)) {
    throw "dotnet executable was not found: $DotnetPath"
}

$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
& $DotnetPath restore $solution
if ($LASTEXITCODE -ne 0) { throw 'dotnet restore failed' }

& $DotnetPath build $solution --configuration $Configuration --no-restore
if ($LASTEXITCODE -ne 0) { throw 'dotnet build failed' }

& $DotnetPath run --project (Join-Path $projectRoot 'tests\LgcViewer.Core.Tests\LgcViewer.Core.Tests.csproj') --configuration $Configuration --no-build
if ($LASTEXITCODE -ne 0) { throw 'core test harness failed' }
