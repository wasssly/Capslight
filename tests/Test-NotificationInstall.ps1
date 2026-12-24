$ErrorActionPreference = 'Stop'
$installer = Join-Path $PSScriptRoot '../scripts/Install-NotificationAccess.ps1'

# Подменяем системные команды в области скрипта, чтобы тест не затронул профиль Windows.
function Test-Path { return $true }
function Get-ChildItem {
    [pscustomobject]@{ Thumbprint = 'OTHER' }
    if ($state.trusted) { [pscustomobject]@{ Thumbprint = 'CURRENT' } }
}
function Import-Certificate {
    $state.trusted = $true
    [pscustomobject]@{ Thumbprint = 'CURRENT' }
}
function New-ItemProperty {
    param($LiteralPath, $Name)
    if ($LiteralPath -ne 'HKCU:\Software\Capslight\NotificationCertificates' -or $Name -ne 'CURRENT') {
        throw 'Неверная запись об установке сертификата'
    }
    $state.recorded = $true
}
function Remove-Item {
    param($LiteralPath)
    if ($LiteralPath -ne 'Cert:\CurrentUser\TrustedPeople\CURRENT') { throw 'Чужой сертификат' }
    $state.removals++
    $state.trusted = $false
}
function Get-Process { }
function Remove-AppxPackage { throw 'Установщик попытался удалить пакет' }
function Get-AppxPackage {
    if ($state.installed) {
        [pscustomobject]@{ Publisher = 'CN=Capslight'; PackageFullName = $state.installed }
    }
}
function Add-AppxPackage {
    $state.attempts++
    if ($state.fail) { throw 'Simulated failure' }
    $state.installed = 'Capslight_1.0.0.4'
}

foreach ($previous in $null, 'Capslight_1.0.0.3') {
    foreach ($failure in $true, $false) {
        foreach ($trusted in $true, $false) {
            $state = @{ fail = $failure; installed = $previous; attempts = 0; trusted = $trusted; removals = 0 }
            $failed = $false
            try { & $installer 3>$null 6>$null }
            catch {
                if ($_.Exception.Message -ne 'Simulated failure') { throw }
                $failed = $true
            }
            $expected = if ($failure) { $previous } else { 'Capslight_1.0.0.4' }
            if ($failed -ne $failure -or $state.attempts -ne 1 -or $state.installed -ne $expected) {
                throw 'Неверное состояние после установки пакета'
            }
            if ($state.trusted -ne ($trusted -or -not $failure) -or $state.removals -ne [int]($failure -and -not $trusted)) {
                throw 'Неверный откат сертификата'
            }
            if ([bool]$state.recorded -ne (-not $failure -and -not $trusted)) {
                throw 'Сохранён неверный список отпечатков'
            }
        }
    }
}
