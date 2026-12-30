#nullable enable
using System;
using System.Globalization;
using System.Linq;

namespace Capslight.Services.Updates;

// Эту же реализацию загружает tools/Prepare-Changelog.ps1 при подготовке релиза.
public sealed class ReleaseSequence
{
    private Version? _stable;
    private int _level;
    private int _beta;

    public static DateTime SortDate(string date)
    {
        if (string.IsNullOrWhiteSpace(date))
            return DateTime.MaxValue;

        return DateTime.TryParse(date, CultureInfo.GetCultureInfo("ru-RU"), DateTimeStyles.None, out var value)
            ? value : DateTime.MinValue;
    }

    public string Next(string declared, bool preview, string[] changes)
    {
        Version version;
        if (!string.IsNullOrWhiteSpace(declared))
            version = Version.Parse(declared);
        else if (_stable == null)
            version = new Version(1, 0, 0);
        else
        {
            // До стабильного релиза учитываем самый значимый пункт всех предварительных выпусков.
            foreach (var text in changes)
                _level = Math.Max(_level, ChangeLevel(text));

            version = _level switch
            {
                2 => new Version(_stable.Major + 1, 0, 0),
                1 => new Version(_stable.Major, _stable.Minor + 1, 0),
                _ => new Version(_stable.Major, _stable.Minor, _stable.Build + 1)
            };
        }

        if (preview)
            return $"{version}-beta.{++_beta}";

        _stable = version;
        _level = _beta = 0;
        return version.ToString();
    }

    private static int ChangeLevel(string text)
    {
        var lower = text.ToLowerInvariant();
        bool Has(string[] markers) => markers.Any(marker => lower.Contains(marker));
        if (Has(majorMarkers) || Has(removalWordMarkers) && Has(breakingRemovalNouns))
            return 2;
        if (Has(minorFeatureMarkers) || lower.Contains("поддержк") && Has(technologySupportContext)
            || Has(newWordMarkers) && Has(bigEntityNouns))
            return 1;

        return 0;
    }

    private static readonly string[] majorMarkers =
    {
        "смена архитектур", "переход на новую архитектур", "несовместим", "потеря совместимост",
        "старый формат данных", "прежний формат данных", "формат данных изменил", "формат данных изменен",
        "формат данных изменён", "старые данные", "больше не работ", "перестанут работать", "перестал работать",
        "удалена старая систем", "удалена старая архитектур", "полностью удалена систем", "breaking change"
    };

    private static readonly string[] minorFeatureMarkers =
    {
        "окно настроек", "мини-плеер", "миниплеер", "полноэкранн", "система патчноутов", "патчноут", "автосохранени",
        "система поиска", "новая архитектурная возможност", "архитектурная возможност", "раздел настроек",
        "функционал плейлист", "новую подсистем", "новая подсистем", "новое окно", "новый экран", "новый режим",
        "очередь «играть следующим»", "обработка недоступных файлов", "фактическое устройство", "новая систем",
        "новую систем", "нового режима работы", "режим работы"
    };

    private static readonly string[] technologySupportContext =
    {
        "smtc", "технологи", "формата", "протокол", "устройств", "windows"
    };

    private static readonly string[] bigEntityNouns =
    {
        "режим", "окно", "экран", "систем", "подсистем", "раздел настроек", "архитектур"
    };

    private static readonly string[] newWordMarkers =
    {
        "новый", "новая", "новое", "новую", "новых"
    };

    private static readonly string[] removalWordMarkers =
    {
        "удал", "убра", "снят"
    };

    private static readonly string[] breakingRemovalNouns =
    {
        "систем", "подсистем", "архитектур", "формат данных"
    };
}
