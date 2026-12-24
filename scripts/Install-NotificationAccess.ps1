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
  Перед переносом той же версии в другую папку снимите старую регистрацию через Remove-NotificationAccess.ps1.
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

# Обновление поручаем Windows. При ошибке не снимаем действующую регистрацию.
$before = Get-AppxPackage -Name Capslight -ErrorAction Stop |
    Where-Object Publisher -eq 'CN=Capslight' | Select-Object -ExpandProperty PackageFullName

$store = 'Cert:\CurrentUser\TrustedPeople'
$trusted = @()
if (Test-Path -LiteralPath $store) {
    $trusted = @(Get-ChildItem -LiteralPath $store -ErrorAction Stop | Select-Object -ExpandProperty Thumbprint)
}
$added = @()
try {
    Write-Host 'Доверяю сертификату Capslight (только для вашей учётной записи)...'
    $added = @(Import-Certificate -FilePath $cer -CertStoreLocation $store -ErrorAction Stop |
        Where-Object { $_.Thumbprint -and $_.Thumbprint -notin $trusted } |
        Select-Object -ExpandProperty Thumbprint -Unique)
    Write-Host 'Регистрирую пакет...'
    Add-AppxPackage -Path $msix -ExternalLocation $here -ErrorAction Stop
}
catch {
    $failure = $_
    foreach ($thumbprint in $added) {
        try {
            Remove-Item -LiteralPath "$store\$thumbprint" -ErrorAction Stop
        }
        catch {
            Write-Warning "Не удалось отменить доверие к новому сертификату Capslight ($thumbprint)."
        }
    }
    if ($before) {
        $after = Get-AppxPackage -Name Capslight -ErrorAction Continue | Select-Object -ExpandProperty PackageFullName
        if ($after -contains $before) {
            Write-Warning 'Прежний пакет остался зарегистрирован. Закройте Capslight и проверьте версию пакета.'
        }
        else {
            Write-Warning 'Прежняя регистрация не найдена. Повторите установку из папки предыдущего выпуска.'
        }
    }
    throw $failure
}

if ($added.Count) {
    # У каждого релиза свой сертификат. Удалять можно только добавленные этим установщиком.
    $history = 'HKCU:\Software\Capslight\NotificationCertificates'
    try {
        if (-not (Test-Path -LiteralPath $history)) {
            New-Item -Path $history -ErrorAction Stop | Out-Null
        }
        foreach ($thumbprint in $added) {
            New-ItemProperty -LiteralPath $history -Name $thumbprint -Value 1 -PropertyType DWord -Force -ErrorAction Stop | Out-Null
        }
    }
    catch {
        Write-Warning 'Не удалось сохранить отпечатки сертификатов. При удалении их потребуется проверить вручную.'
    }
}

if (Get-Process -Name Capslight -ErrorAction SilentlyContinue) {
    Write-Host 'Для применения изменений закройте Capslight через трей и запустите его снова.'
}

Write-Host ''
Write-Host 'Готово. Осталось разрешить доступ к уведомлениям:'
Write-Host '  Параметры Windows > Конфиденциальность и защита > Уведомления'
Write-Host '  (в настройках Capslight есть кнопка, которая открывает это окно).'
