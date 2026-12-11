using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Capslight.Controls;

namespace Capslight.Core;

/// <summary>Фон острова: чёрный (как у iPhone), белый, цвет обоев или цвет обложки трека.</summary>
public enum IslandLook
{
    Black,
    White,
    Wallpaper,
    Cover
}

/// <summary>
/// Тема острова. Цвета «чернил» (текст, иконки, полупрозрачные подложки) и тело острова в коде это общие кисти, которые
/// меняют цвет на месте (Theme.Ink, Theme.Body); разметка берёт замороженные копии через DynamicResource, и их заменяют
/// при каждой смене. Поэтому смена фона в настройках или смена обоев перекрашивает остров сразу, без перезапуска.
/// В тёмных режимах чернила белые, в белом режиме почти чёрные.
/// </summary>
public static class Theme
{
    private static readonly Color DarkInk = Colors.White;
    private static readonly Color LightInk = Color.FromRgb(0x1C, 0x1C, 0x1E);
    private static readonly Color LightBody = Color.FromRgb(0xF5, 0xF5, 0xF7);

    private static readonly Dictionary<byte, SolidColorBrush> InkBrushes = new();
    private static readonly SolidColorBrush BodyBrush = new(Colors.Black);
    private static readonly SolidColorBrush InverseBrush = new(Colors.Black);

    // Прозрачности, на которые ссылается разметка (ключи Ink14, Ink1F и так далее).
    private static readonly byte[] XamlAlphas = { 0x14, 0x17, 0x1A, 0x1F, 0x26, 0x2A, 0x2E, 0x33, 0x40, 0x44, 0x55, 0x66, 0x80, 0xCC, 0xE6 };

    private static IslandLook _look = IslandLook.Black;
    private static ResourceDictionary? _resources;
    private static Color _wallpaperBody = Colors.Black;
    private static bool _wallpaperDarkInk;
    private static Color? _coverBody;
    private static bool _coverDarkInk;
    private static bool _appliedLight;

    public static event Action? Changed;

    /// <summary>
    /// Тело острова (чёрное, белое, цвет обоев или обложки). Задаётся из кода, не из ресурсов: кисть должна плавно менять цвет.
    /// </summary>
    public static Brush Body => BodyBrush;

    /// <summary>Цвет поверх чернил: чёрный на белых плашках в тёмной теме, белый в светлой.</summary>
    public static Brush InkInverse => InverseBrush;

    /// <summary>Тёмный текст на светлом теле: белый фон острова, светлые обои или светлая обложка.</summary>
    public static bool IsLight => _look switch
    {
        IslandLook.White => true,
        IslandLook.Wallpaper => _wallpaperDarkInk,
        IslandLook.Cover => _coverBody != null && _coverDarkInk,
        _ => false
    };

    /// <summary>Цвет чернил без прозрачности.</summary>
    public static Color InkRgb => IsLight ? LightInk : DarkInk;

    /// <summary>Чернила с прозрачностью alpha (0..255): общая кисть, которая меняет цвет вместе с темой.</summary>
    public static Brush Ink(byte alpha = 0xFF) => InkBrush(alpha);

    /// <summary>Цвет чернил с прозрачностью (моментальный снимок, для случаев, когда нужен именно Color).</summary>
    public static Color InkColor(byte alpha = 0xFF)
    {
        var ink = InkRgb;
        return Color.FromArgb(alpha, ink.R, ink.G, ink.B);
    }

    /// <summary>
    /// Подключает ресурсы приложения. Вызывается один раз в начале запуска, до создания видов: разметка берёт цвета через
    /// DynamicResource по ключам Ink, InkInverse, Dim и Ink + две шестнадцатеричные цифры прозрачности (например, Ink1F).
    /// </summary>
    public static void Install(ResourceDictionary resources, AppSettings settings)
    {
        _resources = resources;
        Configure(settings, animate: false);
    }

    /// <summary>Применяет режим из настроек (вызывается при запуске и при выборе режима).</summary>
    public static void Configure(AppSettings settings, bool animate = true)
    {
        _look = settings.IslandLook switch
        {
            nameof(IslandLook.White) => IslandLook.White,
            nameof(IslandLook.Wallpaper) => IslandLook.Wallpaper,
            nameof(IslandLook.Cover) => IslandLook.Cover,
            _ => IslandLook.Black
        };

        Apply(animate);
    }

    /// <summary>Цвет тела острова по обоям и нужен ли тёмный текст; применяется, только когда выбран режим «Обои».</summary>
    public static void SetWallpaper(Color body, bool darkInk)
    {
        _wallpaperBody = body;
        _wallpaperDarkInk = darkInk;
        if (_look == IslandLook.Wallpaper)
            Apply(animate: true);
    }

    /// <summary>
    /// Цвет тела острова по обложке трека; null, когда трека нет (тогда остров чёрный).
    /// Применяется только в режиме «Обложка».
    /// </summary>
    public static void SetCover(Color? body, bool darkInk)
    {
        if (_coverBody == body && _coverDarkInk == darkInk)
            return;

        _coverBody = body;
        _coverDarkInk = darkInk;
        if (_look == IslandLook.Cover)
            Apply(animate: true);
    }

    private static void Apply(bool animate)
    {
        // Когда цвет текста меняется с белого на тёмный (светлые обои или обложка),
        // он плавно перетекает вместе с телом острова.
        var flip = _appliedLight != IsLight;
        _appliedLight = IsLight;

        var ink = InkRgb;
        foreach (var (alpha, brush) in InkBrushes)
            Set(brush, Color.FromArgb(alpha, ink.R, ink.G, ink.B), animate && flip);

        Set(InverseBrush, IsLight ? Colors.White : Colors.Black, animate && flip);

        var body = _look switch
        {
            IslandLook.White => LightBody,
            IslandLook.Wallpaper => _wallpaperBody,
            IslandLook.Cover => _coverBody ?? Colors.Black,
            _ => Colors.Black
        };
        Set(BodyBrush, body, animate);

        Publish();
        Changed?.Invoke();
    }

    // Словарь ресурсов приложения замораживает кисти, которые в него кладут, и менять их цвет на месте нельзя.
    // Поэтому разметке отдаются замороженные копии, а при каждой смене цветов ключи заменяются новыми копиями:
    // DynamicResource подхватывает замену. Изменяемые кисти (Ink, Body, InkInverse) живут только в коде.
    private static void Publish()
    {
        if (_resources == null)
            return;

        var ink = InkRgb;
        _resources["Ink"] = Copy(Color.FromArgb(0xFF, ink.R, ink.G, ink.B));
        _resources["InkInverse"] = Copy(IsLight ? Colors.White : Colors.Black);
        _resources["Dim"] = Copy(Color.FromArgb(0x99, ink.R, ink.G, ink.B));

        foreach (var alpha in XamlAlphas)
            _resources["Ink" + alpha.ToString("X2")] = Copy(Color.FromArgb(alpha, ink.R, ink.G, ink.B));
    }

    private static Brush Copy(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush InkBrush(byte alpha)
    {
        if (!InkBrushes.TryGetValue(alpha, out var brush))
        {
            var ink = InkRgb;
            brush = new SolidColorBrush(Color.FromArgb(alpha, ink.R, ink.G, ink.B));
            InkBrushes[alpha] = brush;
        }

        return brush;
    }

    // Плавная смена цвета тела острова, остальное меняется сразу.
    private static void Set(SolidColorBrush brush, Color color, bool animate)
    {
        if (brush.IsFrozen)
            return; // замороженную кисть менять нельзя; такие кисти сюда попадать не должны

        brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
        if (!animate || Motion.Reduced || brush.Color == color)
        {
            brush.Color = color;
            return;
        }

        brush.BeginAnimation(SolidColorBrush.ColorProperty,
            new ColorAnimation(color, Motion.Ms(600)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }
}
