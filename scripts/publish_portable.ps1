[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [string]$DotnetPath = '',
    [string]$PythonPath = ''
)

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$publishDirectory = Join-Path $projectRoot 'dist\LgcViewer-win-x64'
$archivePath = Join-Path $projectRoot 'dist\LgcViewer-win-x64.zip'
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

$iconScript = Join-Path $projectRoot 'scripts\create_app_icon.py'
if (Test-Path -LiteralPath $iconScript -PathType Leaf) {
    if ([string]::IsNullOrWhiteSpace($PythonPath)) {
        $pythonCommand = Get-Command python -ErrorAction SilentlyContinue
        if ($null -ne $pythonCommand) {
            $PythonPath = $pythonCommand.Source
        }
    }
    if (-not [string]::IsNullOrWhiteSpace($PythonPath)) {
        & $PythonPath $iconScript | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'application icon generation failed' }
    }
}

if (Test-Path -LiteralPath $publishDirectory) {
    $resolvedPublish = (Resolve-Path -LiteralPath $publishDirectory).Path
    $expectedRoot = Join-Path $projectRoot 'dist'
    if (-not $resolvedPublish.StartsWith($expectedRoot, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to remove unexpected publish directory: $resolvedPublish"
    }
    Remove-Item -LiteralPath $resolvedPublish -Recurse -Force
}

& $DotnetPath publish $project --configuration $Configuration --runtime win-x64 --self-contained true --output $publishDirectory -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { throw 'self-contained publish failed' }

# The RID-specific publish is flat; native import libraries are build-time artifacts only.
foreach ($importLibrary in @('onnxruntime.lib', 'onnxruntime_providers_shared.lib')) {
    $importLibraryPath = Join-Path $publishDirectory $importLibrary
    if (Test-Path -LiteralPath $importLibraryPath -PathType Leaf) {
        Remove-Item -LiteralPath $importLibraryPath -Force
    }
}

Copy-Item -LiteralPath (Join-Path $projectRoot 'packaging\register_user_integration.ps1') -Destination $publishDirectory
Copy-Item -LiteralPath (Join-Path $projectRoot 'packaging\unregister_user_integration.ps1') -Destination $publishDirectory
Copy-Item -LiteralPath (Join-Path $projectRoot 'packaging\registration_strings.json') -Destination $publishDirectory
Copy-Item -LiteralPath (Join-Path $projectRoot 'LICENSE') -Destination (Join-Path $publishDirectory 'LICENSE-LGC-Viewer.txt')
Copy-Item -LiteralPath (Join-Path $projectRoot 'THIRD_PARTY_NOTICES.md') -Destination (Join-Path $publishDirectory 'THIRD_PARTY_NOTICES.md')
Copy-Item -LiteralPath (Join-Path $projectRoot 'packaging\THIRD-PARTY-NOTICES.txt') -Destination $publishDirectory
$pdfiumLicense = Join-Path $env:USERPROFILE '.nuget\packages\docnet.core\2.6.0\runtimes\win-x64\native\LICENSE'
Copy-Item -LiteralPath $pdfiumLicense -Destination (Join-Path $publishDirectory 'LICENSE-PDFium.txt')
$magickNotice = Join-Path $env:USERPROFILE '.nuget\packages\magick.net-q8-x64\14.15.0\Notice.txt'
$magickCopyright = Join-Path $env:USERPROFILE '.nuget\packages\magick.net.core\14.15.0\Copyright.txt'
Copy-Item -LiteralPath $magickNotice -Destination (Join-Path $publishDirectory 'LICENSE-Magick.NET.txt')
Copy-Item -LiteralPath $magickCopyright -Destination (Join-Path $publishDirectory 'COPYRIGHT-Magick.NET.txt')

if (Test-Path -LiteralPath $archivePath) {
    Remove-Item -LiteralPath $archivePath -Force
}
Compress-Archive -Path (Join-Path $publishDirectory '*') -DestinationPath $archivePath -CompressionLevel Optimal
Write-Host "Portable package: $publishDirectory"
Write-Host "Archive: $archivePath"
