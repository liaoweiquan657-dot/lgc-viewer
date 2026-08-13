[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'Medium')]
param(
    [string]$InstallDirectory,
    [string]$StateFilePath
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($InstallDirectory)) {
    $InstallDirectory = $PSScriptRoot
}
$resolvedDirectory = (Resolve-Path -LiteralPath $InstallDirectory).Path
$StateFilePath = if ([string]::IsNullOrWhiteSpace($StateFilePath)) {
    Join-Path $resolvedDirectory 'integration_state.json'
}
else {
    [IO.Path]::GetFullPath($StateFilePath)
}
$executable = Join-Path $resolvedDirectory 'LgcViewer.exe'
if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) {
    throw "LgcViewer.exe was not found: $executable"
}

$stringsPath = Join-Path $PSScriptRoot 'registration_strings.json'
$stringsJson = [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($stringsPath))
$strings = $stringsJson | ConvertFrom-Json
$applicationName = $strings.application_name
$imageProgId = 'LgcViewer.Image'
$pdfProgId = 'LgcViewer.Pdf'
$classesRoot = 'HKCU:\Software\Classes'
$capabilitiesRoot = 'HKCU:\Software\LgcViewer\Capabilities'
$openCommand = '"' + $executable + '" "%1"'
$editCommand = '"' + $executable + '" "%1" --image-editor'
$impositionCommand = '"' + $executable + '" "%1" --pdf-imposition'
$pageManagerCommand = '"' + $executable + '" "%1" --pdf-page-manager'
$documentToolsCommand = '"' + $executable + '" "%1" --pdf-tools'

function Set-RegistryString {
    param(
        [Parameter(Mandatory)] [string]$Path,
        [Parameter(Mandatory)] [AllowEmptyString()] [string]$Name,
        [Parameter(Mandatory)] [AllowEmptyString()] [string]$Value
    )

    $target = if ($Name.Length -eq 0) { "$Path (Default)" } else { "$Path [$Name]" }
    if ($PSCmdlet.ShouldProcess($target, "Set registry value to $Value")) {
        $null = New-Item -Path $Path -Force
        if ($Name.Length -eq 0) {
            Set-Item -LiteralPath $Path -Value $Value
        }
        else {
            $null = New-ItemProperty -Path $Path -Name $Name -Value $Value -PropertyType String -Force
            $writtenItem = Get-ItemProperty -LiteralPath $Path -Name $Name -ErrorAction Stop
            $writtenValue = $writtenItem.PSObject.Properties[$Name].Value
            if ([string]$writtenValue -ne [string]$Value) {
                throw "Registry verification failed for $Path [$Name]: expected '$Value', found '$writtenValue'"
            }
        }
    }
}

Set-RegistryString -Path "$classesRoot\$imageProgId" -Name '' -Value $strings.image_type_name
Set-RegistryString -Path "$classesRoot\$imageProgId\DefaultIcon" -Name '' -Value "$executable,0"
Set-RegistryString -Path "$classesRoot\$imageProgId\shell\open\command" -Name '' -Value $openCommand
Set-RegistryString -Path "$classesRoot\$pdfProgId" -Name '' -Value $strings.pdf_type_name
Set-RegistryString -Path "$classesRoot\$pdfProgId\DefaultIcon" -Name '' -Value "$executable,0"
Set-RegistryString -Path "$classesRoot\$pdfProgId\shell\open\command" -Name '' -Value $openCommand
Set-RegistryString -Path "$capabilitiesRoot" -Name 'ApplicationName' -Value $applicationName
Set-RegistryString -Path "$capabilitiesRoot" -Name 'ApplicationDescription' -Value $strings.application_description

$imageExtensions = @('.jpg', '.jpeg', '.jpe', '.jfif', '.png', '.bmp', '.dib', '.gif', '.webp', '.tif', '.tiff', '.psd', '.psb', '.ai')
$allExtensions = @($imageExtensions + '.pdf')
if (-not $WhatIfPreference -and -not (Test-Path -LiteralPath $StateFilePath)) {
    $openWithKeyExisted = [ordered]@{}
    foreach ($extension in $allExtensions) {
        $openWithKeyExisted[$extension] = Test-Path -LiteralPath "$classesRoot\$extension\OpenWithProgids"
    }
    $state = [ordered]@{
        version = 1
        install_directory = $resolvedDirectory
        open_with_key_existed = $openWithKeyExisted
    }
    [IO.File]::WriteAllText(
        $StateFilePath,
        ($state | ConvertTo-Json -Depth 4),
        [Text.UTF8Encoding]::new($false))
}
foreach ($extension in $imageExtensions) {
    Set-RegistryString -Path "$classesRoot\$extension\OpenWithProgids" -Name $imageProgId -Value ''
}
Set-RegistryString -Path "$classesRoot\.pdf\OpenWithProgids" -Name $pdfProgId -Value ''

$fileAssociationsPath = "$capabilitiesRoot\FileAssociations"
if ($PSCmdlet.ShouldProcess($fileAssociationsPath, 'Register image and PDF file associations')) {
    $null = New-Item -Path $fileAssociationsPath -Force
    foreach ($extension in $imageExtensions) {
        $null = New-ItemProperty -Path $fileAssociationsPath -Name $extension -Value $imageProgId -PropertyType String -Force
    }
    $null = New-ItemProperty -Path $fileAssociationsPath -Name '.pdf' -Value $pdfProgId -PropertyType String -Force

    foreach ($extension in $imageExtensions) {
        $written = (Get-ItemProperty -LiteralPath $fileAssociationsPath -Name $extension -ErrorAction Stop).PSObject.Properties[$extension].Value
        if ($written -ne $imageProgId) {
            throw "Capabilities verification failed for $extension"
        }
    }
    $writtenPdf = (Get-ItemProperty -LiteralPath $fileAssociationsPath -Name '.pdf' -ErrorAction Stop).PSObject.Properties['.pdf'].Value
    if ($writtenPdf -ne $pdfProgId) {
        throw 'Capabilities verification failed for .pdf'
    }
}

Set-RegistryString -Path 'HKCU:\Software\RegisteredApplications' -Name $applicationName -Value 'Software\LgcViewer\Capabilities'

Set-RegistryString -Path "$classesRoot\Applications\LgcViewer.exe\shell\open\command" -Name '' -Value $openCommand
Set-RegistryString -Path "$classesRoot\SystemFileAssociations\image\shell\LgcViewer.Open" -Name 'MUIVerb' -Value $strings.image_context_menu
Set-RegistryString -Path "$classesRoot\SystemFileAssociations\image\shell\LgcViewer.Open\command" -Name '' -Value $openCommand
Set-RegistryString -Path "$classesRoot\SystemFileAssociations\image\shell\LgcViewer.Edit" -Name 'MUIVerb' -Value $strings.image_edit_context_menu
Set-RegistryString -Path "$classesRoot\SystemFileAssociations\image\shell\LgcViewer.Edit\command" -Name '' -Value $editCommand
Set-RegistryString -Path "$classesRoot\SystemFileAssociations\.pdf\shell\LgcViewer.Impose" -Name 'MUIVerb' -Value $strings.pdf_context_menu
Set-RegistryString -Path "$classesRoot\SystemFileAssociations\.pdf\shell\LgcViewer.Impose\command" -Name '' -Value $impositionCommand
Set-RegistryString -Path "$classesRoot\SystemFileAssociations\.pdf\shell\LgcViewer.Manage" -Name 'MUIVerb' -Value $strings.pdf_manage_context_menu
Set-RegistryString -Path "$classesRoot\SystemFileAssociations\.pdf\shell\LgcViewer.Manage\command" -Name '' -Value $pageManagerCommand
Set-RegistryString -Path "$classesRoot\SystemFileAssociations\.pdf\shell\LgcViewer.Annotate" -Name 'MUIVerb' -Value $strings.pdf_tools_context_menu
Set-RegistryString -Path "$classesRoot\SystemFileAssociations\.pdf\shell\LgcViewer.Annotate\command" -Name '' -Value $documentToolsCommand

if (-not $WhatIfPreference) {
    Write-Host 'Per-user registration completed. Choose LGC Viewer in Windows Default Apps if desired.'
}
