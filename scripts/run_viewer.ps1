[CmdletBinding()]
param(
    [string]$ImagePath = '',
    [string]$DotnetPath = ''
)

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$project = Join-Path $projectRoot 'src\LgcViewer.App\LgcViewer.App.csproj'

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
if ([string]::IsNullOrWhiteSpace($ImagePath)) {
    & $DotnetPath run --project $project --configuration Release --no-build
}
else {
    $resolvedImage = (Resolve-Path -LiteralPath $ImagePath).Path
    & $DotnetPath run --project $project --configuration Release --no-build -- $resolvedImage
}
