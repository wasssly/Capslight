$ErrorActionPreference = 'Stop'
$remover = Join-Path $PSScriptRoot '../scripts/Remove-NotificationAccess.ps1'
$history = 'HKCU:\Software\Capslight\NotificationCertificates'
$store = 'Cert:\CurrentUser\TrustedPeople'
$known = 'A' * 40
$foreign = 'B' * 40
$other = 'C' * 40
$removed = [System.Collections.Generic.List[string]]::new()
$forgotten = [System.Collections.Generic.List[string]]::new()

function Get-AppxPackage {
    param([switch] $AllUsers)
    if ([bool]$AllUsers -ne [bool]$machineTest) { throw 'Неверная область проверки пакета' }
    if ($installed) { [pscustomobject]@{ Publisher = 'CN=Capslight' } }
}
function Remove-AppxPackage { if ($machineTest) { throw 'Удаление чужого пакета' } }
function Test-Path {
    param($LiteralPath)
    if ($LiteralPath -like '*Capslight.cer') { return $false }
    return ($LiteralPath -ne $history -or $hasHistory)
}
function Get-Item {
    param($LiteralPath)
    if ($LiteralPath -eq $history) {
        return [pscustomobject]@{ Property = @($known, $foreign, '*') }
    }
    if ($LiteralPath -eq "$store\$foreign") {
        return [pscustomobject]@{ Subject = 'CN=Other'; Thumbprint = $foreign }
    }
    if ($LiteralPath -ne "$store\$known") { throw 'Неизвестный отпечаток' }
    return [pscustomobject]@{ Subject = 'CN=Capslight'; Thumbprint = $known }
}
function Get-ChildItem {
    foreach ($id in @($known, $other, '*')) {
        [pscustomobject]@{ Subject = 'CN=Capslight'; Issuer = 'CN=Capslight'; Thumbprint = $id; RawData = @(1,2,3)
            EnhancedKeyUsageList = @([pscustomobject]@{ ObjectId = $usage }); HasPrivateKey = $privateKey }
    }
}
function Read-Host { $prompts.Add('confirm'); return $answer }
function Remove-Item {
    param($LiteralPath)
    $removed.Add($LiteralPath)
}
function Remove-ItemProperty {
    param($LiteralPath, $Name)
    if ($LiteralPath -ne $history) { throw 'Чужой раздел реестра' }
    $forgotten.Add($Name)
}

$installed = $false
$hasHistory = $false
& $remover 6>$null
if ($removed.Count -or $forgotten.Count) { throw 'Удаление без списка отпечатков' }
$hasHistory = $true
& $remover 6>$null
if ($removed.Count -ne 1 -or $removed[0] -ne "$store\$known" -or
    $forgotten.Count -ne 1 -or $forgotten[0] -ne $known) { throw 'Неверный список удалённых сертификатов' }

$prompts = [System.Collections.Generic.List[string]]::new()
$removed.Clear()
$installed = $true
try {
    & $remover -ReviewLegacyCertificates 6>$null
    throw 'Проверка разрешена при установленном пакете'
} catch {
    if ($_.Exception.Message -notlike 'Сначала удалите пакет*') { throw }
}
$installed = $false
$answer = $other
$usage = '1.3.6.1.5.5.7.3.1'
$privateKey = $false
& $remover -ReviewLegacyCertificates 6>$null
$usage = '1.3.6.1.5.5.7.3.3'
$privateKey = $true
& $remover -ReviewLegacyCertificates 6>$null
if ($prompts.Count -or $removed.Count) { throw 'Посторонний сертификат предложен к удалению' }
$privateKey = $false
foreach ($answer in @('', $known, $other)) { & $remover -ReviewLegacyCertificates 6>$null }
if ($prompts.Count -ne 3 -or $removed.Count -ne 1 -or $removed[0] -ne "$store\$other") {
    throw 'Нарушена проверка подтверждения удаления'
}

$machineTest = $true
$installed = $true
$history = 'HKLM:\SOFTWARE\Capslight\NotificationCertificates'
$store = 'Cert:\LocalMachine\TrustedPeople'
$removed.Clear()
$forgotten.Clear()
$prompts.Clear()
$review = (& $remover -ReviewMachineCertificates 6>&1) -join ' '
if ($review -notmatch $other -or $review -match $known -or $review -notmatch 'SHA-256' -or
    $removed.Count -or $forgotten.Count -or $prompts.Count) { throw 'Ошибка проверки общих сертификатов' }
try {
    & $remover -RemoveMachineCertificates 6>$null
    throw 'Удаление разрешено при наличии пакета у другого пользователя'
} catch {
    if ($_.Exception.Message -notlike 'Сначала удалите пакет*') { throw }
}
if ($removed.Count -or $forgotten.Count) { throw 'Нарушена защита общего сертификата' }
$installed = $false
& $remover -RemoveMachineCertificates 6>$null
if ($removed.Count -ne 1 -or $removed[0] -ne "$store\$known" -or
    $forgotten.Count -ne 1 -or $forgotten[0] -ne $known) { throw 'Ошибка удаления сертификатов компьютера' }
