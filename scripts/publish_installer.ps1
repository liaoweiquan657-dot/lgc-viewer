[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$SkipPortablePublish
)

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$compilerCandidates = @(
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
    'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
    'C:\Program Files\Inno Setup 6\ISCC.exe'
)
$compiler = $compilerCandidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if ([string]::IsNullOrWhiteSpace($compiler)) {
    throw 'Inno Setup 6 compiler was not found.'
}
$compilerSignature = Get-AuthenticodeSignature -LiteralPath $compiler
if ($compilerSignature.Status -ne [System.Management.Automation.SignatureStatus]::Valid) {
    throw "Inno Setup compiler signature is not valid: $($compilerSignature.Status)"
}

if (!$SkipPortablePublish) {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $projectRoot 'scripts\publish_portable.ps1') -Configuration $Configuration
    if ($LASTEXITCODE -ne 0) { throw 'portable publish failed before installer compilation' }
}

$portableExecutable = Join-Path $projectRoot 'dist\LgcViewer-win-x64\LgcViewer.exe'
if (!(Test-Path -LiteralPath $portableExecutable -PathType Leaf)) {
    throw 'portable application payload is missing'
}
$languageFile = Join-Path $projectRoot 'packaging\languages\ChineseSimplified.isl'
$expectedLanguageSha256 = '3c2c27db8e346ee824f058abdb56c4ac2f599d8315b4c7089d5d5615c8d2cf54'
if (!(Test-Path -LiteralPath $languageFile -PathType Leaf) -or
    (Get-FileHash -LiteralPath $languageFile -Algorithm SHA256).Hash.ToLowerInvariant() -ne $expectedLanguageSha256) {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $projectRoot 'scripts\fetch_inno_chinese_language.ps1') | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Simplified Chinese installer language file acquisition failed' }
}
$installerScript = Join-Path $projectRoot 'packaging\LgcViewer.iss'
& $compiler /Qp $installerScript
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compilation failed' }

$installer = Join-Path $projectRoot 'dist\installer\LgcViewer-Setup-win-x64.exe'
if (!(Test-Path -LiteralPath $installer -PathType Leaf)) { throw 'compiled installer is missing' }
$installerSignature = Get-AuthenticodeSignature -LiteralPath $installer
$report = [ordered]@{
    status = 'passed'
    installer = $installer
    installerBytes = (Get-Item -LiteralPath $installer).Length
    installerSha256 = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
    installerSignatureStatus = [string]$installerSignature.Status
    signedInstaller = $installerSignature.Status -eq [System.Management.Automation.SignatureStatus]::Valid
    compiler = $compiler
    compilerSha256 = (Get-FileHash -LiteralPath $compiler -Algorithm SHA256).Hash.ToLowerInvariant()
    compilerSignatureStatus = [string]$compilerSignature.Status
    compilerSigner = $compilerSignature.SignerCertificate.Subject
    languageFile = $languageFile
    languageFileSha256 = (Get-FileHash -LiteralPath $languageFile -Algorithm SHA256).Hash.ToLowerInvariant()
    portableExecutable = $portableExecutable
    portableExecutableSha256 = (Get-FileHash -LiteralPath $portableExecutable -Algorithm SHA256).Hash.ToLowerInvariant()
    offlineInstaller = $true
    perUserInstall = $true
}
$reportDirectory = Join-Path $projectRoot 'output\installer'
New-Item -ItemType Directory -Path $reportDirectory -Force | Out-Null
[IO.File]::WriteAllText(
    (Join-Path $reportDirectory 'build_report.json'),
    ($report | ConvertTo-Json -Depth 5),
    [Text.UTF8Encoding]::new($false))
$report | ConvertTo-Json -Depth 5
