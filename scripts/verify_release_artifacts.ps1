[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$portableReportPath = Join-Path $projectRoot 'output\integration\portable_verification.json'
$installerBuildReportPath = Join-Path $projectRoot 'output\installer\build_report.json'
$installerRoundtripReportPath = Join-Path $projectRoot 'output\installer_roundtrip\verification_report.json'
$visualQaReportPath = Join-Path $projectRoot 'output\installer\visual_qa.json'
$archivePath = Join-Path $projectRoot 'dist\LgcViewer-win-x64.zip'
$installerPath = Join-Path $projectRoot 'dist\installer\LgcViewer-Setup-win-x64.exe'
$outputPath = Join-Path $projectRoot 'output\release_verification.json'

foreach ($path in @(
    $portableReportPath,
    $installerBuildReportPath,
    $installerRoundtripReportPath,
    $visualQaReportPath,
    $archivePath,
    $installerPath
)) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "required release artifact is missing: $path"
    }
}

$portable = Get-Content -LiteralPath $portableReportPath -Raw -Encoding UTF8 | ConvertFrom-Json
$installerBuild = Get-Content -LiteralPath $installerBuildReportPath -Raw -Encoding UTF8 | ConvertFrom-Json
$installerRoundtrip = Get-Content -LiteralPath $installerRoundtripReportPath -Raw -Encoding UTF8 | ConvertFrom-Json
$visualQa = Get-Content -LiteralPath $visualQaReportPath -Raw -Encoding UTF8 | ConvertFrom-Json
$archive = Get-Item -LiteralPath $archivePath
$installer = Get-Item -LiteralPath $installerPath
$archiveHash = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash.ToLowerInvariant()
$installerHash = (Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash.ToLowerInvariant()

$productName = 'LGC ' + [char]0x770B + [char]0x56FE
$uninstallLabel = [string]([char]0x5378) + [char]0x8F7D + ' ' + $productName
$startMenuRoot = [Environment]::GetFolderPath('Programs')
$desktopRoot = [Environment]::GetFolderPath('DesktopDirectory')
$shortcutPaths = @(
    (Join-Path $startMenuRoot ($productName + '.lnk')),
    (Join-Path $startMenuRoot ($uninstallLabel + '.lnk')),
    (Join-Path $desktopRoot ($productName + '.lnk'))
)
$registryPaths = @(
    'HKCU:\Software\Classes\LgcViewer.Image',
    'HKCU:\Software\Classes\LgcViewer.Pdf',
    'HKCU:\Software\Classes\Applications\LgcViewer.exe',
    'HKCU:\Software\LgcViewer\Capabilities',
    'HKCU:\Software\Classes\SystemFileAssociations\image\shell\LgcViewer.Open',
    'HKCU:\Software\Classes\SystemFileAssociations\image\shell\LgcViewer.Edit',
    'HKCU:\Software\Classes\SystemFileAssociations\.pdf\shell\LgcViewer.Impose',
    'HKCU:\Software\Classes\SystemFileAssociations\.pdf\shell\LgcViewer.Manage',
    'HKCU:\Software\Classes\SystemFileAssociations\.pdf\shell\LgcViewer.Annotate'
)

$checks = [ordered]@{
    portableReportPassed = $portable.status -eq 'passed'
    portableArchiveBytesMatch = [long]$portable.archive_bytes -eq $archive.Length
    portableArchiveHashMatch = [string]$portable.archive_sha256 -eq $archiveHash
    installerBuildPassed = $installerBuild.status -eq 'passed'
    installerBuildBytesMatch = [long]$installerBuild.installerBytes -eq $installer.Length
    installerBuildHashMatch = [string]$installerBuild.installerSha256 -eq $installerHash
    installerRoundtripPassed = $installerRoundtrip.status -eq 'passed'
    installerRoundtripBytesMatch = [long]$installerRoundtrip.installerBytes -eq $installer.Length
    installerRoundtripHashMatch = [string]$installerRoundtrip.installerSha256 -eq $installerHash
    installerUninstallRollbackPassed = [bool]$installerRoundtrip.registryRollbackComplete -and [bool]$installerRoundtrip.openWithKeyExistenceRestored
    installerImageInformationPassed = [bool]$installerRoundtrip.installedImageInformationVerified -and (Test-Path -LiteralPath $installerRoundtrip.installedImageInformationReport -PathType Leaf)
    installerIccColorManagementPassed = [bool]$installerRoundtrip.installedIccColorManagementVerified -and (Test-Path -LiteralPath $installerRoundtrip.installedIccColorManagementReport -PathType Leaf)
    installerVisualQaPassed = $visualQa.status -eq 'passed'
    noProductProcess = @((Get-Process -Name 'LgcViewer.App', 'LgcViewer' -ErrorAction SilentlyContinue)).Count -eq 0
    qaInstallDirectoryRemoved = !(Test-Path -LiteralPath (Join-Path $projectRoot 'output\installer_roundtrip\installed'))
    productShortcutsRemoved = @($shortcutPaths | Where-Object { Test-Path -LiteralPath $_ }).Count -eq 0
    productRegistryRemoved = @($registryPaths | Where-Object { Test-Path -LiteralPath $_ }).Count -eq 0
    uninstallEntryRemoved = @(
        Get-ChildItem -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall' -ErrorAction SilentlyContinue |
            Where-Object { (Get-ItemProperty -LiteralPath $_.PSPath -ErrorAction SilentlyContinue).DisplayName -eq $productName }
    ).Count -eq 0
}

$failedChecks = @($checks.GetEnumerator() | Where-Object { ![bool]$_.Value } | ForEach-Object Key)
$signature = Get-AuthenticodeSignature -LiteralPath $installerPath
$report = [ordered]@{
    status = if ($failedChecks.Count -eq 0) { 'passed' } else { 'failed' }
    generatedAt = (Get-Date).ToString('o')
    portable = [ordered]@{
        path = $archivePath
        fileCount = [int]$portable.file_count
        bytes = $archive.Length
        sha256 = $archiveHash
    }
    installer = [ordered]@{
        path = $installerPath
        bytes = $installer.Length
        sha256 = $installerHash
        signatureStatus = [string]$signature.Status
        offline = [bool]$installerBuild.offlineInstaller
        perUser = [bool]$installerBuild.perUserInstall
    }
    checks = $checks
    failedChecks = $failedChecks
}

$report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $outputPath -Encoding UTF8
$report | ConvertTo-Json -Depth 8
if ($failedChecks.Count -ne 0) {
    throw "release verification failed: $($failedChecks -join ', ')"
}
