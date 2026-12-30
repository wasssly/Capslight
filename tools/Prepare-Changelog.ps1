<#
.SYNOPSIS
  Проверяет changelog.json и собирает из него заметки к релизу.

.DESCRIPTION
  changelog.json содержит список записей с массивом changes. Каждый элемент массива имеет вид
  { type, text }. По умолчанию версия рассчитывается по тексту изменений (см. ReleaseSequence.ChangeLevel).
  Записи с prerelease: true относятся к следующему стабильному выпуску и не повышают версию по отдельности.
  Необязательное поле version задаёт номер записи явно, необязательное date имеет вид dd.MM.yyyy, dd.MM.yy, yyyy-MM-dd
  или «12 июля 2026». Порядок записей: сначала записи с датой по возрастанию, затем без даты в порядке файла; последняя
  запись в этом порядке самая новая. Самая старая запись получает версию 1.0.0.
  Пока релизов не было, список может быть пустым. Ошибка в структуре останавливает сборку до публикации релиза.

.PARAMETER NotesPath
  Куда записать заметки к релизу (нужен вместе с -Version). Заметки берутся из самой новой записи.

.PARAMETER Version
  Версия или тег (1.0.0, v1.0.0 или v1.1.0-beta.1), под которой выходит релиз. Для предварительной версии проверяется и номер beta.

.EXAMPLE
  ./tools/Prepare-Changelog.ps1
  ./tools/Prepare-Changelog.ps1 -Version v1.0.0 -NotesPath release-notes.md
#>
[CmdletBinding()]
param(
    [string] $ChangelogPath = (Join-Path (Split-Path $PSScriptRoot -Parent) 'changelog.json'),
    [string] $NotesPath,
    [string] $Version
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

if (-not ('Capslight.Services.Updates.ReleaseSequence' -as [type])) {
    Add-Type -Path (Join-Path $PSScriptRoot '../src/Capslight/Services/Updates/ReleaseSequence.cs')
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

    $number = 0
    foreach ($entry in $entries) {
        $number++
        if (-not (Test-Field $entry 'changes')) { throw "В записи №$number нет массива changes." }

        $changes = @($entry.changes)
        if ($changes.Count -eq 0) { throw "Запись №$number содержит пустой массив changes." }

        $changeNumber = 0
        foreach ($change in $changes) {
            $changeNumber++
            if (-not (Test-Field $change 'type')) { throw "В записи №$number, изменении №$changeNumber нет поля type." }
            if (-not (Test-Field $change 'text')) { throw "В записи №$number, изменении №$changeNumber нет поля text." }
            if (-not $sections.Contains(([string] $change.type).Trim())) { throw "В записи №$number, изменении №$changeNumber недопустимый type '$($change.type)'. Разрешены: $($sections.Keys -join ', ')." }
            if ([string]::IsNullOrWhiteSpace([string] $change.text)) { throw "В записи №$number, изменении №$changeNumber поле text не может быть пустым." }
        }

        if ((Test-Field $entry 'prerelease') -and $entry.prerelease -isnot [bool]) {
            throw "В записи №$number поле prerelease должно быть true или false."
        }
        if ((Test-Field $entry 'version') -and -not [string]::IsNullOrWhiteSpace([string] $entry.version) -and ([string] $entry.version).Trim() -notmatch '^\d+\.\d+\.\d+$') {
            throw "В записи №$number поле version '$($entry.version)' должно иметь вид X.Y.Z либо быть пустым."
        }
    }

    return $entries
}

# Даты и номера выпусков вычисляются тем же кодом, что и в истории острова.
function Get-OrderedEntries($Entries) {
    $indexed = @()
    $index = 0
    foreach ($entry in $Entries) {
        $dateText = if (Test-Field $entry 'date') { ([string] $entry.date).Trim() } else { '' }
        $declared = if (Test-Field $entry 'version') { ([string] $entry.version).Trim() } else { '' }
        $indexed += [pscustomobject] @{
            Index    = $index
            Entry    = $entry
            DateText = $dateText
            SortDate = [Capslight.Services.Updates.ReleaseSequence]::SortDate($dateText)
            Prerelease = (Test-Field $entry 'prerelease') -and $entry.prerelease
            Declared = $declared
            Version  = ''
        }
        $index++
    }

    $dated = @($indexed | Where-Object { $_.DateText -ne '' } | Sort-Object -Property SortDate, Index)
    $undated = @($indexed | Where-Object { $_.DateText -eq '' })
    $ordered = @($dated) + @($undated)

    $sequence = [Capslight.Services.Updates.ReleaseSequence]::new()
    foreach ($item in $ordered) {
        $texts = [string[]]@($item.Entry.changes | ForEach-Object { $_.text })
        $item.Version = $sequence.Next($item.Declared, $item.Prerelease, $texts)
    }

    return $ordered
}

function Format-Sections($Entry) {
    $lines = New-Object System.Collections.Generic.List[string]
    foreach ($type in $sections.Keys) {
        $items = @($Entry.changes | Where-Object { ([string] $_.type).Trim() -eq $type })
        if ($items.Count -eq 0) { continue }

        $lines.Add("### $($sections[$type])")
        $lines.Add('')
        foreach ($item in $items) { $lines.Add("- $(([string] $item.text).Trim())") }
        $lines.Add('')
    }

    return $lines
}

if (-not (Test-Path -LiteralPath $ChangelogPath -PathType Leaf)) { throw "Файл changelog не найден: $ChangelogPath" }

$entries = @(Get-Entries)
$ordered = @(Get-OrderedEntries $entries)

if ($entries.Count -eq 0) {
    Write-Host 'changelog.json корректен, записей пока нет.'
}
else {
    $latest = $ordered[-1]
    Write-Host "changelog.json корректен: записей $($entries.Count), самая новая получает версию $($latest.Version)."
}

if ($NotesPath) {
    if (-not $Version) { throw 'Для -NotesPath нужна -Version.' }
    if ($entries.Count -eq 0) { throw 'changelog.json не содержит ни одной записи: для релиза нужна запись.' }

    $wanted = $Version.TrimStart('v')
    if ($wanted -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z][0-9A-Za-z.-]*)?$') { throw "Версия '$Version' должна иметь вид X.Y.Z, X.Y.Z-beta.1 или с префиксом v." }
    $core = ($wanted -split '-')[0]
    if ($latest.Prerelease -ne ($wanted -ne $core)) {
        throw "Тип выпуска в теге $wanted не соответствует полю prerelease последней записи changelog.json."
    }
    if ($latest.Version -ne $wanted) {
        Write-Host "::warning::Версия релиза $wanted не совпадает с расчётной версией самой новой записи changelog.json ($($latest.Version))."
    }

    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add("## Что нового в Capslight $wanted")
    $lines.Add('')
    foreach ($line in (Format-Sections $latest.Entry)) { $lines.Add($line) }

    $notes = (($lines -join "`n").TrimEnd() + "`n")
    [System.IO.File]::WriteAllText((Resolve-FullPath $NotesPath), $notes, (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "Заметки к версии $wanted записаны в $NotesPath"
}
