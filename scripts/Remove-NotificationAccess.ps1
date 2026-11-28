<#
.SYNOPSIS
  Убирает регистрацию пакета Capslight и сертификат из «Доверенных лиц». Сам Capslight.exe не удаляется.
#>
$ErrorActionPreference = 'Stop'

Get-AppxPackage -Name Capslight -ErrorAction SilentlyContinue | Remove-AppxPackage

Get-ChildItem Cert:\CurrentUser\TrustedPeople |
    Where-Object { $_.Subject -eq 'CN=Capslight' } |
    Remove-Item

Write-Host 'Готово. Перезапустите Capslight: уведомления Windows на острове больше показываться не будут.'
