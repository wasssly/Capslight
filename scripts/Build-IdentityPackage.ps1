<#
.SYNOPSIS
  Собирает пакет идентичности Capslight (Capslight-identity.msix) и сертификат Capslight.cer.

.DESCRIPTION
  Нужен Windows SDK (MakeAppx.exe и SignTool.exe): на windows-latest в GitHub Actions он уже есть.
  Сертификат самоподписанный и одноразовый: закрытый ключ после подписи удаляется, а публичную часть
  (Capslight.cer) пользователь доверяет скриптом Install-NotificationAccess.ps1.

.EXAMPLE
  ./scripts/Build-IdentityPackage.ps1 -OutDir publish -Version v0.10.0
#>
param(
    [Parameter(Mandatory, ParameterSetName = 'Build')] [string] $OutDir,
    [string] $Version = '0.0.0',
    [Parameter(Mandatory, ParameterSetName = 'Check')] [switch] $VersionOnly
)

$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
$subject = 'CN=Capslight'

# Нулевая ревизия осталась у прежних пакетов. Стабильный выпуск старше любой беты той же версии.
if ($Version -notmatch '^v?(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z][0-9A-Za-z.-]*))?(?:\+[0-9A-Za-z.-]+)?$') {
    throw "Неверная версия пакета: $Version"
}
$major = [uint16]$Matches[1]
$minor = [uint16]$Matches[2]
$patch = [uint16]$Matches[3]
$label = $Matches[4]
$revision = if (!$label) { 65535 } elseif ($label -match '^beta\.(\d+)$') {
    $number = [uint16]$Matches[1]
    if ($number -eq 0 -or $number -eq 65535) { throw 'Номер беты должен быть от 1 до 65534.' }
    $number
} else { 0 }
$packageVersion = "$major.$minor.$patch.$revision"
if ($VersionOnly) { return $packageVersion }

$kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
function Find-SdkTool([string] $name) {
    Get-ChildItem $kits -Recurse -Filter $name -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match '\\x64\\' } |
        Sort-Object FullName -Descending |
        Select-Object -First 1 -ExpandProperty FullName
}

$makeappx = Find-SdkTool 'makeappx.exe'
$signtool = Find-SdkTool 'signtool.exe'
if (-not $makeappx -or -not $signtool) {
    throw 'Не найден Windows SDK (MakeAppx.exe, SignTool.exe). Установите его: winget install Microsoft.WindowsSDK.10.0.26100'
}

New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path

$stage = Join-Path ([IO.Path]::GetTempPath()) ('capslight-identity-' + [Guid]::NewGuid())
New-Item -ItemType Directory $stage | Out-Null

try {
    Copy-Item (Join-Path $root 'packaging\*') $stage -Recurse
    $manifest = Join-Path $stage 'AppxManifest.xml'
    (Get-Content $manifest -Raw -Encoding UTF8).Replace('@VERSION@', $packageVersion) |
        Set-Content $manifest -Encoding UTF8

    $cert = New-SelfSignedCertificate -Type Custom -Subject $subject -KeyUsage DigitalSignature `
        -FriendlyName 'Capslight identity package' -CertStoreLocation 'Cert:\CurrentUser\My' `
        -NotAfter (Get-Date).AddYears(10) `
        -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')

    try {
        Export-Certificate -Cert $cert -FilePath (Join-Path $OutDir 'Capslight.cer') | Out-Null

        $msix = Join-Path $OutDir 'Capslight-identity.msix'
        & $makeappx pack /o /d $stage /nv /p $msix
        if ($LASTEXITCODE -ne 0) { throw "MakeAppx завершился с кодом $LASTEXITCODE" }

        & $signtool sign /fd SHA256 /sha1 $cert.Thumbprint $msix
        if ($LASTEXITCODE -ne 0) { throw "SignTool завершился с кодом $LASTEXITCODE" }
    }
    finally {
        # Закрытый ключ больше не нужен: пакет подписан, а доверять будут публичной части.
        Remove-Item "Cert:\CurrentUser\My\$($cert.Thumbprint)" -ErrorAction SilentlyContinue
    }
}
finally {
    Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "Готово: $OutDir\Capslight-identity.msix (версия $packageVersion), $OutDir\Capslight.cer"
