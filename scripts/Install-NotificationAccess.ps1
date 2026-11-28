<#
.SYNOPSIS
  Включает показ уведомлений Windows на острове Capslight (разовая настройка).

.DESCRIPTION
  Windows отдаёт чужие уведомления только программам с «удостоверением» (package identity).
  Скрипт делает две вещи для текущего пользователя, права администратора не нужны:
    1. добавляет сертификат Capslight в «Доверенные лица» (CurrentUser\TrustedPeople);
    2. регистрирует крошечный пакет Capslight-identity.msix, привязанный к папке, где лежит Capslight.exe.
  После этого перезапустите Capslight и разрешите доступ к уведомлениям:
  Параметры Windows, Конфиденциальность и защита, Уведомления.
  Если вы перенесли папку с Capslight.exe, запустите скрипт заново: пакет привязан к её пути.
  Убрать всё: Remove-NotificationAccess.ps1.
#>
$ErrorActionPreference = 'Stop'

$here = $PSScriptRoot
$msix = Join-Path $here 'Capslight-identity.msix'
$cer = Join-Path $here 'Capslight.cer'
$exe = Join-Path $here 'Capslight.exe'

foreach ($file in $msix, $cer, $exe) {
    if (-not (Test-Path $file)) { throw "Не найден файл: $file. Запускайте скрипт из папки с Capslight.exe." }
}

Write-Host 'Доверяю сертификату Capslight (только для вашей учётной записи)...'
Import-Certificate -FilePath $cer -CertStoreLocation Cert:\CurrentUser\TrustedPeople | Out-Null

# Ту же версию пакета повторно зарегистрировать нельзя: сначала убираем прежнюю регистрацию.
Get-AppxPackage -Name Capslight -ErrorAction SilentlyContinue | Remove-AppxPackage

Write-Host 'Регистрирую пакет...'
Add-AppxPackage -Path $msix -ExternalLocation $here

$running = Get-Process -Name Capslight -ErrorAction SilentlyContinue
if ($running) {
    Write-Host 'Перезапускаю Capslight, чтобы он получил удостоверение...'
    $running | Stop-Process -Force
    Start-Sleep -Seconds 1
    Start-Process $exe
}

Write-Host ''
Write-Host 'Готово. Осталось разрешить доступ к уведомлениям:'
Write-Host '  Параметры Windows > Конфиденциальность и защита > Уведомления'
Write-Host '  (в настройках Capslight есть кнопка, которая открывает это окно).'
