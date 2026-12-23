using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Capslight.Core;

namespace Capslight.Controls;

/// <summary>
/// «Каток» букв (идея и числа из острова Lumisense): при смене текста буквы старого слова по очереди уезжают вверх, а буквы
/// нового выезжают снизу. Слой кладётся поверх обычного TextBlock в одну ячейку Grid: TextBlock остаётся источником шрифта,
/// размера и запасным вариантом, когда слой выключен. Слишком длинный текст перед показом обрезается многоточием по
/// ширине строки (<see cref="Fit"/>). Каждая буква движется на своей пружине с задержкой от соседней.
/// </summary>
internal sealed class WordRollLayer : Grid
{
    private const double OutStagger = 0.022;
    private const double InFirstDelay = 0.06;
    private const double InStagger = 0.028;

    // Длинная строка (текст песни) не должна катиться дольше короткого названия: шаг между буквами сжимается так, чтобы
    // последняя буква стартовала не позже OutBudget / InBudget секунд после первой.
    private const double OutBudget = 0.2;
    private const double InBudget = 0.3;

    // Пружина буквы: чуть жёстче и без перелёта, иначе строка выглядела бы дёрганой.
    private const double Stiffness = 380, Damping = 36;

    private sealed class Letter
    {
        public Letter(TextBlock block, double startValue, double target, double delay)
        {
            Block = block;
            Delay = delay;
            Leaving = target < 0;
            Spring = new Capslight.Core.Spring(startValue, Stiffness, Damping);
            FinalTarget = target;
            block.RenderTransform = Shift;
        }

        public TextBlock Block { get; }
        public double Delay { get; }
        public bool Leaving { get; }
        public double FinalTarget { get; }
        public bool Started { get; set; }
        public Capslight.Core.Spring Spring { get; }
        public TranslateTransform Shift { get; } = new();
    }

    private sealed class Word
    {
        public Word(StackPanel panel, List<Letter> letters)
        {
            Panel = panel;
            Letters = letters;
        }

        public StackPanel Panel { get; }
        public List<Letter> Letters { get; }
    }

    private Word? _current;
    private Word? _outgoing;
    private List<Letter> _all = new();
    private Stopwatch _clock = new();
    private double _height;
    private long _lastTick;
    private bool _running;

    public WordRollLayer()
    {
        IsHitTestVisible = false;

        // Буквы выезжают из-под полосы и уходят за неё: срезаем только по вертикали, по горизонтали остров может расти.
        SizeChanged += (_, e) => Clip = new RectangleGeometry(new Rect(-4000, 0, e.NewSize.Width + 8000, e.NewSize.Height));
        Unloaded += (_, _) => FinishNow();
    }

    /// <summary>true, пока текст показывает слой, а не сам TextBlock.</summary>
    public bool Active => _current is not null;

    /// <summary>Текст, который показывает слой (возможно, обрезанный).</summary>
    public string Text { get; private set; } = string.Empty;

    /// <summary>Исходный текст, из которого получен показанный.</summary>
    public string FullText { get; private set; } = string.Empty;

    /// <summary>
    /// Текст для показа слоем: целиком, если он влезает в <paramref name="availableWidth"/>, иначе обрезанный многоточием.
    /// null: слой применить нельзя (пусто, нет ширины или не влезает даже одна буква).
    /// </summary>
    public static string? Fit(string text, TextBlock source, double availableWidth)
    {
        if (string.IsNullOrEmpty(text) || availableWidth <= 0)
            return null;

        // Ширины букв берутся из кэша: раньше на каждую строку собиралась панель из сотни TextBlock только ради замера,
        // и появление строки вешало интерфейс на несколько кадров.
        var elements = new List<string>();
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
            elements.Add((string)enumerator.Current);

        var ellipsis = WidthOf("…", source);
        var total = 0.0;
        foreach (var element in elements)
            total += WidthOf(element, source);

        if (total <= availableWidth)
            return text;

        var used = 0.0;
        var count = 0;
        while (count < elements.Count && used + WidthOf(elements[count], source) + ellipsis <= availableWidth)
            used += WidthOf(elements[count++], source);

        var cut = string.Concat(elements.Take(count)).TrimEnd();
        return cut.Length == 0 ? null : cut + "…";
    }

    private static readonly Dictionary<(string Font, double Size, int Weight, string Element), double> Widths = new();

    private static double WidthOf(string element, TextBlock source)
    {
        var key = (source.FontFamily.Source, source.FontSize, source.FontWeight.ToOpenTypeWeight(), element);
        if (Widths.TryGetValue(key, out var width))
            return width;

        var probe = new TextBlock
        {
            Text = element,
            FontFamily = source.FontFamily,
            FontSize = source.FontSize,
            FontWeight = source.FontWeight,
            FontStyle = source.FontStyle,
            FontStretch = source.FontStretch
        };
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        width = probe.DesiredSize.Width;

        if (Widths.Count > 4000)
            Widths.Clear();

        Widths[key] = width;
        return width;
    }

    public void Clear()
    {
        FinishNow();
        Children.Clear();
        _current = null;
        Text = string.Empty;
        FullText = string.Empty;
    }

    /// <param name="previous">Текст, который сейчас показывает TextBlock (если слой ещё не работал): его буквы тоже уедут вверх.</param>
    public void Show(string fullText, string text, TextBlock source, string? previous, bool animate)
    {
        FinishNow();

        var outgoing = _current;
        if (outgoing is null && animate && !string.IsNullOrEmpty(previous))
        {
            var panel = BuildPanel(previous, source, AlignmentOf(source), out var letters, 0, -1,
                (k, count) => k * Step(count, OutStagger, OutBudget));
            Children.Add(panel);
            outgoing = new Word(panel, letters);
        }
        else if (outgoing is not null)
        {
            foreach (var letter in outgoing.Letters)
                letter.Spring.Snap(0);

            RebindOutgoing(outgoing);
        }

        var enter = animate ? 1 : 0;
        var incomingPanel = BuildPanel(text, source, AlignmentOf(source), out var incomingLetters, enter, 0,
            (k, count) => InFirstDelay + k * Step(count, InStagger, InBudget));
        Children.Add(incomingPanel);
        var incoming = new Word(incomingPanel, incomingLetters);
        _current = incoming;
        Text = text;
        FullText = fullText;

        _height = source.ActualHeight > 0 ? source.ActualHeight : source.FontSize * 1.3;
        _all = new List<Letter>(incoming.Letters);
        if (outgoing is not null)
            _all.AddRange(outgoing.Letters);

        _outgoing = outgoing;
        _clock = Stopwatch.StartNew();

        Apply();
        if (animate)
            Start();
        else
            Done();
    }

    private void Start()
    {
        _lastTick = Stopwatch.GetTimestamp();
        _running = true;
        CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = Stopwatch.GetTimestamp();
        var dt = Math.Clamp((now - _lastTick) / (double)Stopwatch.Frequency, 0.001, 0.05);
        _lastTick = now;

        foreach (var letter in _all)
            letter.Spring.Advance(dt);

        Apply();

        if (_all.TrueForAll(letter => letter.Started && letter.Spring.IsSettled))
            Done();
    }

    private void Apply()
    {
        var elapsed = _clock.Elapsed.TotalSeconds;
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleY;

        foreach (var letter in _all)
        {
            if (!letter.Started && elapsed >= letter.Delay)
            {
                letter.Started = true;
                letter.Spring.Target = letter.FinalTarget;
            }

            var y = letter.Spring.Value;

            // На ходу буква движется плавно, по дробным координатам: целые пиксели давали ступенчатый, дёрганый бег. У самой
            // остановки (меньше двух пикселей) координата привязывается к пикселю устройства, чтобы буква не оставалась мягкой.
            var raw = y * _height * 1.05;
            var shift = Math.Abs(raw) < 2 ? Math.Round(raw * dpi) / dpi : raw;
            if (shift == 0 && !letter.Leaving)
            {
                letter.Shift.Y = 0;
                letter.Block.Opacity = 1;
                continue;
            }

            letter.Shift.Y = shift;

            // Гаснет только на пути за полосу: небольшой перелёт пружины за «на месте» не должен мигать затемнением.
            var away = letter.Leaving ? Math.Max(0, -y) : Math.Max(0, y);
            var fade = Math.Clamp(away, 0, 1);
            letter.Block.Opacity = 1 - fade * fade * (3 - 2 * fade);
        }
    }

    // Новое слово после остановки стоит ровно на месте, а уходящее убрано.
    private void Done()
    {
        if (_running)
        {
            CompositionTarget.Rendering -= OnFrame;
            _running = false;
        }

        if (_outgoing is not null)
        {
            Children.Remove(_outgoing.Panel);
            _outgoing = null;
        }

        if (_current is not null)
        {
            foreach (var letter in _current.Letters)
            {
                letter.Shift.Y = 0;
                letter.Block.Opacity = 1;
            }
        }

        _all = new List<Letter>();
    }

    // Показ нового текста обрывает прежний: ждущие буквы получают конечную цель, иначе остались бы на старте.
    private void FinishNow()
    {
        if (!_running)
            return;

        foreach (var letter in _all)
        {
            letter.Started = true;
            letter.Spring.Snap(letter.FinalTarget);
        }

        Apply();
        Done();
    }

    // Буквы уходящего слова при повторном показе стартуют с места и получают свои задержки заново.
    private static void RebindOutgoing(Word outgoing)
    {
        var count = outgoing.Letters.Count(letter => !string.IsNullOrWhiteSpace(letter.Block.Text));
        var step = Step(count, OutStagger, OutBudget);
        var visible = 0;
        for (var k = 0; k < outgoing.Letters.Count; k++)
        {
            var old = outgoing.Letters[k];
            if (!string.IsNullOrWhiteSpace(old.Block.Text))
                visible++;

            outgoing.Letters[k] = new Letter(old.Block, 0, -1, Math.Max(0, visible - 1) * step);
        }
    }

    private static double Step(int count, double stagger, double budget) =>
        count <= 1 ? stagger : Math.Min(stagger, budget / (count - 1));

    private static HorizontalAlignment AlignmentOf(TextBlock source) => source.TextAlignment switch
    {
        TextAlignment.Center => HorizontalAlignment.Center,
        TextAlignment.Right => HorizontalAlignment.Right,
        _ => HorizontalAlignment.Left
    };

    private static StackPanel BuildPanel(string text, TextBlock source, HorizontalAlignment alignment, out List<Letter> letters,
        double startValue, double target, Func<int, int, double> delayOf)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = alignment,
            VerticalAlignment = VerticalAlignment.Top
        };
        letters = new List<Letter>();

        // Пробел не катится и не занимает очередь: задержка считается по видимым буквам, иначе в строке из многих слов
        // между словами возникали бы паузы.
        var elements = new List<string>();
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
            elements.Add((string)enumerator.Current);

        var count = elements.Count(element => !string.IsNullOrWhiteSpace(element));
        var visible = 0;

        // Буква это текстовый элемент, а не char: «й» в разложенном виде (и + знак краткости) иначе делилась бы на два
        // блока, и знак рисовался бы отдельно, полоской над соседней буквой.
        foreach (var element in elements)
        {
            if (!string.IsNullOrWhiteSpace(element))
                visible++;

            var block = new TextBlock
            {
                Text = element,
                FontFamily = source.FontFamily,
                FontSize = source.FontSize,
                FontWeight = source.FontWeight,
                FontStyle = source.FontStyle,
                FontStretch = source.FontStretch,
                LineHeight = source.LineHeight,
                LineStackingStrategy = source.LineStackingStrategy,
                Foreground = source.Foreground
            };
            panel.Children.Add(block);
            letters.Add(new Letter(block, startValue, target, delayOf(Math.Max(0, visible - 1), count)));
        }

        return panel;
    }
}
