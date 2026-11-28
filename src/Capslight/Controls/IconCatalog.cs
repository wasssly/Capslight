using System.Windows.Media;

namespace Capslight.Controls;

/// <summary>Стили иконок. Те же пять наборов Phosphor, что и в Lumisense, переключаются на лету.</summary>
internal static class IconPacks
{
    public const string Duotone = "Duotone";

    public static readonly string[] All = { Duotone, "Outline", "Bold", "Fill", "Thin" };

    public static string Current { get; private set; } = Duotone;

    /// <summary>Стиль сменился: все иконки перерисовываются.</summary>
    public static event Action? Changed;

    public static bool IsKnown(string? pack) => pack != null && Array.IndexOf(All, pack) >= 0;

    public static void Initialize(string? pack) => Current = IsKnown(pack) ? pack! : Duotone;

    public static void SetCurrent(string pack)
    {
        if (!IsKnown(pack) || pack == Current)
            return;

        Current = pack;
        Changed?.Invoke();
    }
}

/// <summary>Контуры иконок по стилю и имени. Геометрию разбираем один раз и замораживаем.</summary>
internal static class IconCatalog
{
    private static readonly Dictionary<string, Dictionary<string, (string Back, string Line)>> Packs = new()
    {
        ["Duotone"] = IconData.Duotone,
        ["Outline"] = IconData.Outline,
        ["Bold"] = IconData.Bold,
        ["Fill"] = IconData.Fill,
        ["Thin"] = IconData.Thin
    };

    private static readonly Dictionary<(string Pack, string Name), (Geometry? Back, Geometry? Line)> Cache = new();

    /// <summary>
    /// Back — полупрозрачная подложка стиля Duotone (рисуется с прозрачностью 20%), Line — основной контур.
    /// Для неизвестной иконки оба значения null.
    /// </summary>
    public static (Geometry? Back, Geometry? Line) Get(string pack, string name)
    {
        var key = (pack, name);
        if (Cache.TryGetValue(key, out var cached))
            return cached;

        (Geometry? Back, Geometry? Line) result = (null, null);

        if (Packs.TryGetValue(pack, out var icons) && icons.TryGetValue(name, out var data))
            result = (Parse(data.Back), Parse(data.Line));

        Cache[key] = result;
        return result;
    }

    private static Geometry? Parse(string data)
    {
        if (string.IsNullOrEmpty(data))
            return null;

        // F1 — правило заливки «ненулевое», как в SVG: иначе пересечения контуров дают дыры.
        var geometry = Geometry.Parse("F1 " + data);
        geometry.Freeze();
        return geometry;
    }
}
