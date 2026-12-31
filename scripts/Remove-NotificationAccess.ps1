<#
.SYNOPSIS
  Убирает регистрацию пакета Capslight и сертификат из «Доверенных лиц». Сам Capslight.exe не удаляется.
.PARAMETER ReviewLegacyCertificates
  После удаления пакета позволяет отдельно проверить старые сертификаты без записи об установке.
.PARAMETER ReviewMachineCertificates
  Показывает добавленные вручную сертификаты компьютера без удаления пакетов и изменения доверия.
.PARAMETER RemoveMachineCertificates
  Удаляет сертификаты компьютера, добавленные установщиком, если пакета больше нет ни у одного пользователя.
#>
[CmdletBinding(DefaultParameterSetName = 'User')]
param(
    [Parameter(ParameterSetName = 'Legacy')][switch] $ReviewLegacyCertificates,
    [Parameter(ParameterSetName = 'ReviewMachine')][switch] $ReviewMachineCertificates,
    [Parameter(ParameterSetName = 'Machine')][switch] $RemoveMachineCertificates
)
$ErrorActionPreference = 'Stop'

if ($RemoveMachineCertificates -or $ReviewMachineCertificates) {
    # Доверие компьютера может требоваться другим пользователям даже после удаления нашего пакета.
    if ($RemoveMachineCertificates -and
        (Get-AppxPackage -AllUsers -Name Capslight -ErrorAction Stop | Where-Object Publisher -eq 'CN=Capslight')) {
        throw 'Сначала удалите пакет Capslight у всех пользователей компьютера.'
    }
    $history = 'HKLM:\SOFTWARE\Capslight\NotificationCertificates'
    $store = 'Cert:\LocalMachine\TrustedPeople'
}
else {
    $store = 'Cert:\CurrentUser\TrustedPeople'
    $packages = Get-AppxPackage -Name Capslight -ErrorAction Stop | Where-Object Publisher -eq 'CN=Capslight'
    $history = 'HKCU:\Software\Capslight\NotificationCertificates'
    if ($packages -and !$ReviewLegacyCertificates) { $packages | Remove-AppxPackage -ErrorAction Stop }
}

if ($ReviewLegacyCertificates -or $ReviewMachineCertificates) {
    if ($ReviewLegacyCertificates -and $packages) { throw 'Сначала удалите пакет командой .\Remove-NotificationAccess.ps1 без параметров.' }
    $tracked = if (Test-Path -LiteralPath $history) { (Get-Item -LiteralPath $history).Property }
    $cer = Join-Path $PSScriptRoot 'Capslight.cer'
    $expected = if ($ReviewMachineCertificates -and (Test-Path -LiteralPath $cer -PathType Leaf)) {
        (Get-FileHash -LiteralPath $cer -Algorithm SHA256).Hash
    }
    $found = 0
    foreach ($cert in Get-ChildItem -LiteralPath $store) {
        $id = $cert.Thumbprint
        if ($id -notmatch '^[0-9A-Fa-f]{40}$' -or $id -in $tracked -or $cert.HasPrivateKey -or
            $cert.Subject -ne 'CN=Capslight' -or $cert.Issuer -ne 'CN=Capslight' -or
            '1.3.6.1.5.5.7.3.3' -notin $cert.EnhancedKeyUsageList.ObjectId) { continue }
        $found++
        Write-Host "CN=Capslight  $($cert.NotBefore) — $($cert.NotAfter)  $id"
        if ($ReviewMachineCertificates) {
            $stream = [IO.MemoryStream]::new([byte[]]$cert.RawData)
            try { $hash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash }
            finally { $stream.Dispose() }
            Write-Host "SHA-256: $hash"
            if (!$expected) { Write-Host 'Нет Capslight.cer для сравнения.' }
            elseif ($hash -eq $expected) { Write-Host 'Совпадает с Capslight.cer из этой папки.' }
            else { Write-Host 'Отличается от Capslight.cer из этой папки.' }
            continue
        }
        $answer = Read-Host 'Сверьте с Capslight.cer старого выпуска. Для удаления введите полный отпечаток, Enter — пропустить'
        if ($answer -eq $id) {
            Remove-Item -LiteralPath "$store\$id" -ErrorAction Stop
            Write-Host "Удалено из доверенных лиц: $id"
        }
    }
    if (!$found) { Write-Host 'Старые сертификаты для проверки не найдены.' }
    return
}

if (Test-Path -LiteralPath $history) {
    foreach ($thumbprint in (Get-Item -LiteralPath $history).Property) {
        if ($thumbprint -notmatch '^[0-9A-Fa-f]{40}$') { continue }
        $path = "$store\$thumbprint"
        if (Test-Path -LiteralPath $path) {
            $cert = Get-Item -LiteralPath $path
            if ($cert.Thumbprint -ne $thumbprint -or $cert.Subject -ne 'CN=Capslight' -or $cert.HasPrivateKey) { continue }
            Remove-Item -LiteralPath $path -ErrorAction Stop
        }
        Remove-ItemProperty -LiteralPath $history -Name $thumbprint -ErrorAction Stop
    }
}

if ($RemoveMachineCertificates) {
    Write-Host 'Проверка сертификатов компьютера завершена.'
    return
}
Write-Host 'Если Capslight больше никто не использует, администратор может запустить Remove-NotificationAccess.ps1 -RemoveMachineCertificates.'
Write-Host 'Готово. Перезапустите Capslight: уведомления Windows на острове больше показываться не будут.'
