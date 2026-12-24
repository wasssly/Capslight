<#
.SYNOPSIS
  Убирает регистрацию пакета Capslight и сертификат из «Доверенных лиц». Сам Capslight.exe не удаляется.
.PARAMETER ReviewLegacyCertificates
  После удаления пакета позволяет отдельно проверить старые сертификаты без записи об установке.
#>
param([switch] $ReviewLegacyCertificates)
$ErrorActionPreference = 'Stop'

$packages = Get-AppxPackage -Name Capslight -ErrorAction Stop | Where-Object Publisher -eq 'CN=Capslight'
$history = 'HKCU:\Software\Capslight\NotificationCertificates'
if ($ReviewLegacyCertificates) {
    if ($packages) { throw 'Сначала удалите пакет командой .\Remove-NotificationAccess.ps1 без параметров.' }
    $tracked = if (Test-Path -LiteralPath $history) { (Get-Item -LiteralPath $history).Property }
    $store = 'Cert:\CurrentUser\TrustedPeople'
    $found = 0
    foreach ($cert in Get-ChildItem -LiteralPath $store) {
        $id = $cert.Thumbprint
        if ($id -notmatch '^[0-9A-Fa-f]{40}$' -or $id -in $tracked -or $cert.HasPrivateKey -or
            $cert.Subject -ne 'CN=Capslight' -or $cert.Issuer -ne 'CN=Capslight' -or
            '1.3.6.1.5.5.7.3.3' -notin $cert.EnhancedKeyUsageList.ObjectId) { continue }
        $found++
        Write-Host "CN=Capslight  $($cert.NotBefore) — $($cert.NotAfter)  $id"
        $answer = Read-Host 'Сверьте с Capslight.cer старого выпуска. Для удаления введите полный отпечаток, Enter — пропустить'
        if ($answer -eq $id) {
            Remove-Item -LiteralPath "$store\$id" -ErrorAction Stop
            Write-Host "Удалено из доверенных лиц: $id"
        }
    }
    if (!$found) { Write-Host 'Старые сертификаты для проверки не найдены.' }
    return
}

if ($packages) { $packages | Remove-AppxPackage -ErrorAction Stop }
if (Test-Path -LiteralPath $history) {
    foreach ($thumbprint in (Get-Item -LiteralPath $history).Property) {
        if ($thumbprint -notmatch '^[0-9A-Fa-f]{40}$') { continue }
        $path = "Cert:\CurrentUser\TrustedPeople\$thumbprint"
        if (Test-Path -LiteralPath $path) {
            $cert = Get-Item -LiteralPath $path
            if ($cert.Thumbprint -ne $thumbprint -or $cert.Subject -ne 'CN=Capslight') { continue }
            Remove-Item -LiteralPath $path -ErrorAction Stop
        }
        Remove-ItemProperty -LiteralPath $history -Name $thumbprint -ErrorAction Stop
    }
}

Write-Host 'Готово. Перезапустите Capslight: уведомления Windows на острове больше показываться не будут.'
