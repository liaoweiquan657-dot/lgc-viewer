[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'Medium')]
param(
    [string]$StateFilePath
)

$ErrorActionPreference = 'Stop'
$stringsPath = Join-Path $PSScriptRoot 'registration_strings.json'
$stringsJson = [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($stringsPath))
$strings = $stringsJson | ConvertFrom-Json
$applicationName = $strings.application_name
$imageProgId = 'LgcViewer.Image'
$pdfProgId = 'LgcViewer.Pdf'
$classesRoot = 'HKCU:\Software\Classes'
$StateFilePath = if ([string]::IsNullOrWhiteSpace($StateFilePath)) {
    Join-Path $PSScriptRoot 'integration_state.json'
}
else {
    [IO.Path]::GetFullPath($StateFilePath)
}

function Remove-RegistryTree {
    param([Parameter(Mandatory)] [string]$Path)
    if (Test-Path -LiteralPath $Path) {
        if ($PSCmdlet.ShouldProcess($Path, 'Remove registry tree')) {
            Remove-Item -LiteralPath $Path -Recurse -Force
        }
    }
}

function Remove-RegistryValue {
    param(
        [Parameter(Mandatory)] [string]$Path,
        [Parameter(Mandatory)] [string]$Name
    )
    if (Test-Path -LiteralPath $Path) {
        if ($PSCmdlet.ShouldProcess("$Path [$Name]", 'Remove registry value')) {
            Remove-ItemProperty -LiteralPath $Path -Name $Name -ErrorAction SilentlyContinue
        }
    }
}

function Remove-NewEmptyOpenWithKey {
    param(
        [Parameter(Mandatory)] [string]$Extension,
        [Parameter(Mandatory)] $State
    )
    $property = $State.open_with_key_existed.PSObject.Properties[$Extension]
    if ($null -eq $property -or [bool]$property.Value) {
        return
    }
    $path = "$classesRoot\$Extension\OpenWithProgids"
    if (-not (Test-Path -LiteralPath $path)) {
        return
    }
    $properties = @((Get-ItemProperty -LiteralPath $path).PSObject.Properties |
        Where-Object { $_.Name -notmatch '^PS(Path|ParentPath|ChildName|Drive|Provider)$' })
    $children = @(Get-ChildItem -LiteralPath $path -ErrorAction SilentlyContinue)
    if ($properties.Count -eq 0 -and $children.Count -eq 0) {
        Remove-Item -LiteralPath $path -Force
    }
}

$imageExtensions = @('.jpg', '.jpeg', '.jpe', '.jfif', '.png', '.bmp', '.dib', '.gif', '.webp', '.tif', '.tiff', '.psd', '.psb', '.ai')
foreach ($extension in $imageExtensions) {
    Remove-RegistryValue -Path "$classesRoot\$extension\OpenWithProgids" -Name $imageProgId
}
Remove-RegistryValue -Path "$classesRoot\.pdf\OpenWithProgids" -Name $pdfProgId
Remove-RegistryValue -Path 'HKCU:\Software\RegisteredApplications' -Name $applicationName

$integrationState = $null
if (-not $WhatIfPreference -and (Test-Path -LiteralPath $StateFilePath)) {
    $integrationState = [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($StateFilePath)) | ConvertFrom-Json
    foreach ($extension in @($imageExtensions + '.pdf')) {
        Remove-NewEmptyOpenWithKey -Extension $extension -State $integrationState
    }
}

Remove-RegistryTree -Path "$classesRoot\$imageProgId"
Remove-RegistryTree -Path "$classesRoot\$pdfProgId"
Remove-RegistryTree -Path "$classesRoot\Applications\LgcViewer.exe"
Remove-RegistryTree -Path "$classesRoot\SystemFileAssociations\image\shell\LgcViewer.Open"
Remove-RegistryTree -Path "$classesRoot\SystemFileAssociations\image\shell\LgcViewer.Edit"
Remove-RegistryTree -Path "$classesRoot\SystemFileAssociations\.pdf\shell\LgcViewer.Impose"
Remove-RegistryTree -Path "$classesRoot\SystemFileAssociations\.pdf\shell\LgcViewer.Manage"
Remove-RegistryTree -Path "$classesRoot\SystemFileAssociations\.pdf\shell\LgcViewer.Annotate"
Remove-RegistryTree -Path 'HKCU:\Software\LgcViewer'

if (-not $WhatIfPreference -and (Test-Path -LiteralPath $StateFilePath)) {
    Remove-Item -LiteralPath $StateFilePath -Force
}

if (-not $WhatIfPreference) {
    Write-Host 'LGC Viewer per-user file associations and context menus were removed.'
}
