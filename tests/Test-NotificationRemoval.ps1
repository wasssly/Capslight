$ErrorActionPreference = 'Stop'
$remover = Join-Path $PSScriptRoot '../scripts/Remove-NotificationAccess.ps1'
$history = 'HKCU:\Software\Capslight\NotificationCertificates'
$store = 'Cert:\CurrentUser\TrustedPeople'
$known = 'A' * 40
$foreign = 'B' * 40
$other = 'C' * 40
$removed = [System.Collections.Generic.List[string]]::new()
$forgotten = [System.Collections.Generic.List[string]]::new()

function Get-AppxPackage { }
function Remove-AppxPackage { }
function Test-Path {
    param($LiteralPath)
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
    [pscustomobject]@{ Subject = 'CN=Capslight'; Thumbprint = $other }
}
function Remove-Item {
    param($LiteralPath)
    $removed.Add($LiteralPath)
}
function Remove-ItemProperty {
    param($LiteralPath, $Name)
    if ($LiteralPath -ne $history) { throw 'Чужой раздел реестра' }
    $forgotten.Add($Name)
}

$hasHistory = $false
& $remover 6>$null
if ($removed.Count -or $forgotten.Count) { throw 'Удаление без списка отпечатков' }
$hasHistory = $true
& $remover 6>$null
if ($removed.Count -ne 1 -or $removed[0] -ne "$store\$known" -or
    $forgotten.Count -ne 1 -or $forgotten[0] -ne $known) { throw 'Неверный список удалённых сертификатов' }
