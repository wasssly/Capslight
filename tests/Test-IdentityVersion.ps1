$ErrorActionPreference = 'Stop'
$builder = Join-Path $PSScriptRoot '../scripts/Build-IdentityPackage.ps1'
$previous = [version]'1.0.0.0'
foreach ($tag in 'v1.0.0-beta.3', 'v1.0.0-beta.4', 'v1.0.0', 'v1.0.1-beta.1') {
    $version = [version](& $builder -Version $tag -VersionOnly)
    if ($version -le $previous) { throw "Неверный порядок версий MSIX: $previous, $version" }
    $previous = $version
}

& (Join-Path $PSScriptRoot 'Test-NotificationInstall.ps1')
& (Join-Path $PSScriptRoot 'Test-NotificationRemoval.ps1')
