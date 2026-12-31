<#
.SYNOPSIS
  Включает показ уведомлений Windows на острове Capslight (разовая настройка).

.DESCRIPTION
  Windows проверяет подпись MSIX по хранилищу компьютера. Пакет привязывается к папке Capslight.exe.
  Если администратор использует другую учётную запись, ему нужен только параметр -TrustCertificateOnly.
  После этого перезапустите Capslight и разрешите доступ к уведомлениям:
  Параметры Windows, Конфиденциальность и защита, Уведомления.
  Перед переносом той же версии в другую папку снимите старую регистрацию через Remove-NotificationAccess.ps1.
  Для удаления пакета используйте Remove-NotificationAccess.ps1.
#>
param([switch] $TrustCertificateOnly)
$ErrorActionPreference = 'Stop'

$here = $PSScriptRoot
$msix = Join-Path $here 'Capslight-identity.msix'
$cer = Join-Path $here 'Capslight.cer'
$exe = Join-Path $here 'Capslight.exe'

foreach ($file in $msix, $cer, $exe) {
    if (-not (Test-Path $file)) { throw "Не найден файл: $file. Запускайте скрипт из папки с Capslight.exe." }
}

$signature = Get-AuthenticodeSignature -LiteralPath $msix
$signer = $signature.SignerCertificate
if (!$signer -or $signer.Subject -ne 'CN=Capslight' -or $signer.Issuer -ne 'CN=Capslight' -or
    '1.3.6.1.5.5.7.3.3' -notin $signer.EnhancedKeyUsageList.ObjectId -or
    $signature.Status -notin 'Valid', 'NotTrusted', 'UnknownError') {
    throw 'Не удалось проверить подпись пакета Capslight.'
}
$stream = [IO.MemoryStream]::new([byte[]]$signer.RawData)
try {
    if ((Get-FileHash -LiteralPath $cer).Hash -ne (Get-FileHash -InputStream $stream).Hash) {
        throw 'Capslight.cer не соответствует подписи пакета.'
    }
}
finally { $stream.Dispose() }

$store = 'Cert:\LocalMachine\TrustedPeople'
$history = 'HKLM:\SOFTWARE\Capslight\NotificationCertificates'
$id = $signer.Thumbprint
$before = if (!$TrustCertificateOnly) {
    Get-AppxPackage -Name Capslight -ErrorAction Stop |
        Where-Object Publisher -eq 'CN=Capslight' | Select-Object -ExpandProperty PackageFullName
}
$added = $false
try {
    if (!(Test-Path -LiteralPath "$store\$id")) {
        Write-Host 'Для добавления нового сертификата запустите установщик с правами администратора.'
        $people = New-Object System.Security.Cryptography.X509Certificates.X509Store -ArgumentList 'TrustedPeople', 'LocalMachine'
        try {
            $people.Open('ReadWrite')
            Write-Host "Сертификат Capslight для всех пользователей компьютера: $id"
            if ((Read-Host 'Сверьте отпечаток с проверенным выпуском. Введите ДА для доверия сертификату') -ne 'ДА') {
                throw 'Установка отменена.'
            }
            # Файл на диске мог измениться, пока пользователь проверял отпечаток.
            $people.Add($signer)
        }
        catch [System.Security.Cryptography.CryptographicException], [UnauthorizedAccessException] {
            throw "Запустите Install-NotificationAccess.cmd от имени администратора своей учётной записи. Для другой учётной записи используйте Install-NotificationAccess.ps1 -TrustCertificateOnly. $_"
        }
        finally { $people.Close() }
        $added = $true
        if (!(Test-Path -LiteralPath $history)) {
            New-Item -Path $history -ErrorAction Stop | Out-Null
        }
        New-ItemProperty -LiteralPath $history -Name $id -Value 1 -PropertyType DWord -Force -ErrorAction Stop | Out-Null
    }
    $verified = Get-AuthenticodeSignature -LiteralPath $msix
    if ($verified.Status -ne 'Valid' -or $verified.SignerCertificate.Thumbprint -ne $id) {
        throw 'Windows не подтвердила подпись пакета.'
    }
    if ($TrustCertificateOnly) {
        Write-Host 'Теперь запустите Install-NotificationAccess.cmd под нужной учётной записью.'
        return
    }

    Write-Host 'Регистрирую пакет для текущей учётной записи...'
    Add-AppxPackage -Path $msix -ExternalLocation $here -ErrorAction Stop
}
catch {
    $failure = $_
    if ($added) {
        try {
            Remove-Item -LiteralPath "$store\$id" -ErrorAction Stop
            Remove-ItemProperty -LiteralPath $history -Name $id -ErrorAction SilentlyContinue
        }
        catch {
            Write-Warning "Проверьте доверие к сертификату Capslight ($id)."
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

if (Get-Process -Name Capslight -ErrorAction SilentlyContinue) {
    Write-Host 'Для применения изменений закройте Capslight через трей и запустите его снова.'
}

Write-Host ''
Write-Host 'Готово. Осталось разрешить доступ к уведомлениям:'
Write-Host '  Параметры Windows > Конфиденциальность и защита > Уведомления'
Write-Host '  (в настройках Capslight есть кнопка, которая открывает это окно).'
