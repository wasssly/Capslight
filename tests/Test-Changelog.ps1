$ErrorActionPreference = 'Stop'
$scriptPath = Join-Path $PSScriptRoot '../tools/Prepare-Changelog.ps1'
$folder = [System.IO.Directory]::CreateTempSubdirectory('Capslight-')
$source = Join-Path $folder.FullName 'changes.json'
$notes = Join-Path $folder.FullName 'notes.md'

function Test-Release([string] $Tag, [bool] $ExpectMismatch = $false) {
    try {
        $output = & $scriptPath -ChangelogPath $source -Version $Tag -NotesPath $notes 6>&1
    } catch {
        if ($ExpectMismatch -and $_.Exception.Message -like '*prerelease*') { return }
        throw
    }
    if ($ExpectMismatch) { throw "Скрипт принял несовместимый тег $Tag." }
    if ($output -match '::warning::') { throw "Расчёт версии не совпал с тегом $Tag." }
}

try {
    $fix = @{ changes = @(@{ type = 'fixed'; text = 'Исправлена ошибка' }) }
    $beta = @{ prerelease = $true; changes = $fix.changes }
    $feature = @{ prerelease = $true; changes = @(@{ type = 'added'; text = 'Добавлен новый режим' }) }
    $history = @($beta, $feature, $beta)
    ConvertTo-Json -InputObject $history -Depth 5 | Set-Content $source
    Test-Release 'v1.0.0-beta.3'
    Test-Release 'v1.0.0' $true

    $history += $fix
    ConvertTo-Json -InputObject $history -Depth 5 | Set-Content $source
    Test-Release 'v1.0.0'
    Test-Release 'v1.0.0-beta.4' $true

    $history += @($feature, $beta)
    ConvertTo-Json -InputObject $history -Depth 5 | Set-Content $source
    Test-Release 'v1.1.0-beta.2'
    $history += $fix
    ConvertTo-Json -InputObject $history -Depth 5 | Set-Content $source
    Test-Release 'v1.1.0'
    $history += $fix
    ConvertTo-Json -InputObject $history -Depth 5 | Set-Content $source
    Test-Release 'v1.1.1'
} finally {
    $folder.Delete($true)
}
