<#
.SYNOPSIS
  Убирает регистрацию пакета Capslight и сертификат из «Доверенных лиц». Сам Capslight.exe не удаляется.
#>
$ErrorActionPreference = 'Stop'

Get-AppxPackage -Name Capslight -ErrorAction Stop |
    Where-Object Publisher -eq 'CN=Capslight' | Remove-AppxPackage -ErrorAction Stop

$history = 'HKCU:\Software\Capslight\NotificationCertificates'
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
