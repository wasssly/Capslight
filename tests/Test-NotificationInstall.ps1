$ErrorActionPreference = 'Stop'
# Windows PowerShell при автозагрузке модуля заменяет подменённый Get-FileHash.
Import-Module Microsoft.PowerShell.Utility
$installer = Join-Path $PSScriptRoot '../scripts/Install-NotificationAccess.ps1'

# Подменяем системные команды в области скрипта, чтобы тест не затронул профиль Windows.
function Test-Path {
    param($LiteralPath)
    if ($LiteralPath -eq 'Cert:\LocalMachine\TrustedPeople\CURRENT') { return $state.trusted }
    return $true
}
function Get-AuthenticodeSignature {
    $status = if ($state.trusted -and !$state.invalid) { 'Valid' } else { 'NotTrusted' }
    [pscustomobject]@{ Status = $status; SignerCertificate = [pscustomobject]@{
        Thumbprint = 'CURRENT'; Subject = 'CN=Capslight'; Issuer = 'CN=Capslight'; RawData = @(1,2)
        EnhancedKeyUsageList = @([pscustomobject]@{ ObjectId = '1.3.6.1.5.5.7.3.3' })
    }}
}
function Get-FileHash {
    param($LiteralPath, $InputStream)
    [pscustomobject]@{ Hash = if ($LiteralPath -and $state.mismatch) { 'OTHER' } else { 'CURRENT' } }
}
function Read-Host { if (!$state.cancel) { 'ДА' } }
function Remove-ItemProperty { $state.recorded = $false }
function New-Object {
    param($TypeName, $ArgumentList)
    if ($TypeName -ne 'System.Security.Cryptography.X509Certificates.X509Store' -or
        ($ArgumentList -join ',') -ne 'TrustedPeople,LocalMachine') { throw 'Неверное хранилище' }
    $mock = [pscustomobject]@{}
    $mock | Add-Member ScriptMethod Open { param($mode) if ($mode -ne 'ReadWrite') { throw 'Режим' } }
    $mock | Add-Member ScriptMethod Add {
        param($cert)
        if ($cert.Thumbprint -ne 'CURRENT') { throw 'Чужой сертификат' }
        $state.trusted = $true
    }
    $mock | Add-Member ScriptMethod Close {}
    return $mock
}
function New-ItemProperty {
    param($LiteralPath, $Name)
    if ($LiteralPath -ne 'HKLM:\SOFTWARE\Capslight\NotificationCertificates' -or $Name -ne 'CURRENT') {
        throw 'Неверная запись об установке сертификата'
    }
    $state.recorded = $true
}
function Remove-Item {
    param($LiteralPath)
    if ($LiteralPath -ne 'Cert:\LocalMachine\TrustedPeople\CURRENT') { throw 'Чужой сертификат' }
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

foreach ($reason in 'mismatch', 'invalid', 'cancel') {
    $state = @{ trusted = $false; attempts = 0 }
    $state[$reason] = $true
    $failed = $false
    try { & $installer 3>$null 6>$null }
    catch { $failed = $true }
    if (!$failed -or $state.trusted -or $state.recorded -or $state.attempts) {
        throw "Установка продолжилась после отказа проверки ($reason)"
    }
}

$state = @{ trusted = $false; attempts = 0 }
& $installer -TrustCertificateOnly 6>$null
if (!$state.trusted -or !$state.recorded -or $state.attempts) { throw 'Регистрация под чужой учётной записью' }
