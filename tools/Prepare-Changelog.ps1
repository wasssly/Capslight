<#
.SYNOPSIS
  Проверяет changelog.json и собирает из него CHANGELOG.md и заметки к релизу.

.DESCRIPTION
  changelog.json: единственный источник правды. Записи идут от новой версии к старой, у каждой есть version («1.0.0»),
  date («2026-11-27») и changes, список { type, text }. Пока релизов не было, список может быть пустым. CHANGELOG.md создаётся из него этим же скриптом; руками его
  не правят. Ошибка в структуре останавливает сборку до публикации релиза.

.PARAMETER NotesPath
  Куда записать заметки к релизу (нужен вместе с -Version).

.PARAMETER Version
  Версия или тег (1.0.0 или v1.0.0), для которой собираются заметки.

.PARAMETER Check
  Не писать CHANGELOG.md, а только проверить, что он соответствует changelog.json.

.EXAMPLE
  ./tools/Prepare-Changelog.ps1
  ./tools/Prepare-Changelog.ps1 -Version v1.0.0 -NotesPath release-notes.md
#>
[CmdletBinding()]
param(
    [string] $ChangelogPath = (Join-Path (Split-Path $PSScriptRoot -Parent) 'changelog.json'),
    [string] $MarkdownPath = (Join-Path (Split-Path $PSScriptRoot -Parent) 'CHANGELOG.md'),
    [string] $NotesPath,
    [string] $Version,
    [switch] $Check
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$sections = [ordered]@{
    added       = 'Добавлено'
    changed     = 'Изменено'
    improved    = 'Улучшено'
    performance = 'Производительность'
    fixed       = 'Исправлено'
    removed     = 'Удалено'
    security    = 'Безопасность'
}

# .NET считает относительные пути от папки процесса, а не от текущей папки PowerShell
function Resolve-FullPath([string] $Path) {
    if ([System.IO.Path]::IsPathRooted($Path)) { return $Path }
    return Join-Path $PWD.Path $Path
}

function Test-Field($Object, [string] $Name) {
    return $Object.PSObject.Properties.Name -contains $Name
}

function Get-Entries {
    $raw = Get-Content -LiteralPath $ChangelogPath -Raw -Encoding UTF8
    $parsed = $raw | ConvertFrom-Json
    $entries = if ($null -eq $parsed) { @() } else { @($parsed) }

    $seen = @{}
    $previous = $null
    foreach ($entry in $entries) {
        foreach ($field in 'version', 'date', 'changes') {
            if (-not (Test-Field $entry $field)) { throw "В записи нет поля '$field'." }
        }

        $v = [string] $entry.version
        if ($v -notmatch '^\d+\.\d+\.\d+$') { throw "Версия '$v' должна иметь вид 1.2.3." }
        if ($seen.ContainsKey($v)) { throw "Версия $v встречается дважды." }
        $seen[$v] = $true

        if ([string] $entry.date -notmatch '^\d{4}-\d{2}-\d{2}$') { throw "У версии $v дата должна иметь вид 2026-01-31." }

        $current = [version] $v
        if ($null -ne $previous -and $current -ge $previous) { throw "Версия $v должна идти раньше более новых: записи от новой к старой." }
        $previous = $current

        $changes = @($entry.changes)
        if ($changes.Count -eq 0) { throw "У версии $v нет изменений." }
        foreach ($change in $changes) {
            if (-not (Test-Field $change 'type') -or -not (Test-Field $change 'text')) { throw "Изменение у версии $v должно иметь type и text." }
            if (-not $sections.Contains([string] $change.type)) { throw "У версии $v неизвестный type '$($change.type)'." }
            if ([string]::IsNullOrWhiteSpace([string] $change.text)) { throw "У версии $v пустой text." }
        }
    }

    return $entries
}

function Format-Sections($Entry) {
    $lines = New-Object System.Collections.Generic.List[string]
    foreach ($type in $sections.Keys) {
        $items = @($Entry.changes | Where-Object { $_.type -eq $type })
        if ($items.Count -eq 0) { continue }

        $lines.Add("### $($sections[$type])")
        $lines.Add('')
        foreach ($item in $items) { $lines.Add("- $($item.text)") }
        $lines.Add('')
    }

    return $lines
}

$entries = @(Get-Entries)
$out = New-Object System.Collections.Generic.List[string]
$out.Add('# Журнал изменений')
$out.Add('')
$out.Add('Файл собирается из `changelog.json` скриптом `tools/Prepare-Changelog.ps1`, руками его не правят.')
$out.Add('')
if ($entries.Count -eq 0) {
    $out.Add('Пока записей нет: они появятся вместе с первым релизом.')
    $out.Add('')
}
foreach ($entry in $entries) {
    $out.Add("## $($entry.version) ($($entry.date))")
    $out.Add('')
    foreach ($line in (Format-Sections $entry)) { $out.Add($line) }
}

$markdown = (($out -join "`n").TrimEnd() + "`n")

if ($Check) {
    $current = (Get-Content -LiteralPath $MarkdownPath -Raw -Encoding UTF8) -replace "`r`n", "`n"
    if ($current -ne $markdown) { throw 'CHANGELOG.md не соответствует changelog.json. Запустите ./tools/Prepare-Changelog.ps1.' }
    Write-Host 'CHANGELOG.md соответствует changelog.json.'
}
else {
    [System.IO.File]::WriteAllText((Resolve-FullPath $MarkdownPath), $markdown, (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "Записан $MarkdownPath"
}

if ($NotesPath) {
    if (-not $Version) { throw 'Для -NotesPath нужна -Version.' }
    $wanted = $Version.TrimStart('v')
    $entry = $entries | Where-Object { $_.version -eq $wanted } | Select-Object -First 1
    if ($null -eq $entry) { throw "В changelog.json нет записи для версии $wanted." }

    $notes = (((Format-Sections $entry) -join "`n").TrimEnd() + "`n")
    [System.IO.File]::WriteAllText((Resolve-FullPath $NotesPath), $notes, (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "Заметки к версии $wanted записаны в $NotesPath"
}
