using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Capslight.Core;

namespace Capslight.Controls;

/// <summary>
/// Пять строк: текущая посередине крупнее и ярче. Идея, числа и движение перенесены из окна острова Lumisense.
/// Смена строки: колода едет на пружине без перелёта (если прежний сдвиг не доехал, новый начинается с того места,
/// где строки сейчас), а строки меняют размер и яркость. «Read along»: текущая строка читается по словам: за словом едет
/// пилюля, прочитанные слова яркие, будущие приглушены. Края пилюли две пружины, передний быстрый, задний ленивый,
/// поэтому она тянется на ходу. В данных нет таймингов слов, поэтому время строки делится между словами по длине.
/// </summary>
public sealed class LyricsCarousel : Grid
{
    private const int Rows = 5;
    private const double RowHeight = 40;
    private const double PillPad = 0.16, DwellBase = 0.2, DwellPerChar = 0.035;
    private static readonly double[] LineOpacity = { 0.25, 0.5, 1, 0.5, 0.25 };
    private static readonly double[] LineScale = { 0.88, 0.92, 1.08, 0.92, 0.88 };
    private static Duration Slide => Motion.Ms(460);
    private static Duration Spring => Motion.Ms(640);

    public static readonly DependencyProperty LinesProperty = DependencyProperty.Register(
        nameof(Lines), typeof(IReadOnlyList<LyricLine>), typeof(LyricsCarousel),
        new PropertyMetadata(null, (d, _) => ((LyricsCarousel)d).Refill(animate: 0)));

    public static readonly DependencyProperty IndexProperty = DependencyProperty.Register(
        nameof(Index), typeof(int), typeof(LyricsCarousel),
        new PropertyMetadata(-1, (d, e) => ((LyricsCarousel)d).OnIndexChanged((int)e.OldValue, (int)e.NewValue)));

    public static readonly DependencyProperty ClockProperty = DependencyProperty.Register(
        nameof(Clock), typeof(ILyricsClock), typeof(LyricsCarousel),
        new PropertyMetadata(null, (d, _) => ((LyricsCarousel)d).SetupReadAlong()));

    public static readonly DependencyProperty ReadAlongProperty = DependencyProperty.Register(
        nameof(ReadAlong), typeof(bool), typeof(LyricsCarousel),
        new PropertyMetadata(true, (d, _) => ((LyricsCarousel)d).Refill(animate: 0)));

    private readonly TextBlock[] _lines = new TextBlock[Rows];
    private readonly TranslateTransform _shift = new();

    // «Read along».
    private readonly Brush _bright = Theme.Ink();
    private readonly Brush _dim = Theme.Ink(0x8C);
    private readonly Brush _now = Theme.Body;
    private readonly List<Run> _words = new();
    private readonly Grid _pillHost = new() { IsHitTestVisible = false, RenderTransformOrigin = new Point(0.5, 0.5) };
    private readonly Border _pill = new()
    {
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
        Height = 0,
        Opacity = 0,
        Background = Theme.Ink()
    };
    private readonly TranslateTransform _pillMove = new();
    private readonly Core.Spring _left = new(0, 520, 40);
    private readonly Core.Spring _right = new(0, 210, 26);
    private readonly Core.Spring _top = new(0, 600, 48);
    private readonly Core.Spring _fade = new(0, 300, 30);
    private double[] _starts = Array.Empty<double>();
    private double _lineStart;
    private double _lineTop = double.NaN;
    private int _word = -2;
    private long _lastTick;
    private bool _looping;

    public LyricsCarousel()
    {
        Height = Rows * RowHeight;
        ClipToBounds = true;
        IsHitTestVisible = false;

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, RenderTransform = _shift };
        for (var i = 0; i < Rows; i++)
        {
            var line = new TextBlock
            {
                Foreground = Theme.Ink(),
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                LineHeight = 18,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                Padding = new Thickness(14, 0, 14, 0),
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new ScaleTransform(),
                Opacity = LineOpacity[i]
            };

            ((ScaleTransform)line.RenderTransform).ScaleX = ((ScaleTransform)line.RenderTransform).ScaleY = LineScale[i];
            _lines[i] = line;

            var row = new Grid { Height = RowHeight };

            // Слой пилюли делит со строкой масштаб (одно преобразование), поэтому пилюля сидит на словах и во время сдвига.
            if (i == Rows / 2)
            {
                _pillHost.RenderTransform = (ScaleTransform)line.RenderTransform;
                _pill.RenderTransform = _pillMove;
                _pillHost.Children.Add(_pill);
                row.Children.Add(_pillHost);
            }

            row.Children.Add(line);
            stack.Children.Add(row);
        }

        Children.Add(stack);

        IsVisibleChanged += (_, _) => EnsureLoop();
        Unloaded += (_, _) => StopLoop();
        Loaded += (_, _) => EnsureLoop();
    }

    public IReadOnlyList<LyricLine>? Lines
    {
        get => (IReadOnlyList<LyricLine>?)GetValue(LinesProperty);
        set => SetValue(LinesProperty, value);
    }

    /// <summary>Номер текущей строки; -1, пока первая ещё не началась.</summary>
    public int Index
    {
        get => (int)GetValue(IndexProperty);
        set => SetValue(IndexProperty, value);
    }

    /// <summary>Откуда брать позицию трека для подсветки слов.</summary>
    public ILyricsClock? Clock
    {
        get => (ILyricsClock?)GetValue(ClockProperty);
        set => SetValue(ClockProperty, value);
    }

    /// <summary>Подсветка слов текущей строки, пока её поют.</summary>
    public bool ReadAlong
    {
        get => (bool)GetValue(ReadAlongProperty);
        set => SetValue(ReadAlongProperty, value);
    }

    // Пока песня не дошла до первой строки, она уже стоит в середине (приглушённая), как будет стоять активная: когда
    // начнётся пение, строка лишь разгорается, а не выезжает снизу и не дёргает всю колоду. Идея из Lumisense.
    private void OnIndexChanged(int oldIndex, int newIndex)
    {
        var shift = Math.Max(newIndex, 0) - Math.Max(oldIndex, 0);
        Refill(animate: shift, lightCenter: oldIndex < 0 && newIndex >= 0);
    }

    private void Refill(int animate, bool lightCenter = false)
    {
        var lines = Lines;
        var active = Math.Max(Index, 0);

        // Если прежний сдвиг ещё не доехал, новый начинается с того места, где строки сейчас, а не с нуля: движение не дёргается.
        var carry = _shift.Y;

        for (var i = 0; i < Rows; i++)
        {
            var index = active + i - 2;
            _lines[i].Text = lines != null && index >= 0 && index < lines.Count ? lines[index].Text : string.Empty;
        }

        ResetStyles();
        var before = Index < 0 && lines != null && lines.Count > 0;
        if (before)
            DimCenter();

        // Сдвиг на одну-две строки читается как плавная прокрутка; дальние прыжки (перемотка) меняют текст сразу.
        if (animate != 0 && Math.Abs(animate) <= 2 && lines != null && lines.Count > 0 && !Motion.Reduced)
            AnimateSlide(animate, carry);

        if (lightCenter && !Motion.Reduced)
            LightCenter();

        SetupReadAlong();
    }

    // Строка ещё не поётся: в середине она, но приглушена, как соседняя.
    private void DimCenter()
    {
        var center = Rows / 2;
        var scale = (ScaleTransform)_lines[center].RenderTransform;
        _lines[center].Opacity = LineOpacity[center - 1];
        scale.ScaleX = scale.ScaleY = LineScale[center - 1];
    }

    // Дошли до первой строки: она плавно разгорается там же, где стоит.
    private void LightCenter()
    {
        var center = Rows / 2;
        var scale = (ScaleTransform)_lines[center].RenderTransform;
        var fade = new DoubleAnimation(LineOpacity[center - 1], LineOpacity[center], Slide) { EasingFunction = AppleMotion.Decelerate };
        var grow = new DoubleAnimation(LineScale[center - 1], LineScale[center], Slide) { EasingFunction = AppleMotion.Decelerate };
        _lines[center].BeginAnimation(OpacityProperty, fade);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
    }

    // Строки стоят на месте, меняется только текст: сдвиг возвращает прежнюю картинку и плавно едет к новой.
    private void AnimateSlide(int delta, double carry)
    {
        _shift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(delta * RowHeight + carry, 0, Spring) { EasingFunction = AppleMotion.Smooth });

        for (var i = 0; i < Rows; i++)
        {
            // Строка, ставшая i-й, раньше стояла на месте i + delta.
            var was = i + delta;
            var known = was >= 0 && was < Rows;
            var scale = (ScaleTransform)_lines[i].RenderTransform;
            var fade = new DoubleAnimation(known ? LineOpacity[was] : 0, LineOpacity[i], Slide) { EasingFunction = AppleMotion.Decelerate };
            var grow = new DoubleAnimation(known ? LineScale[was] : LineScale[0], LineScale[i], Slide) { EasingFunction = AppleMotion.Decelerate };
            _lines[i].BeginAnimation(OpacityProperty, fade);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        }
    }

    private void ResetStyles()
    {
        _shift.BeginAnimation(TranslateTransform.YProperty, null);
        _shift.Y = 0;

        for (var i = 0; i < Rows; i++)
        {
            var scale = (ScaleTransform)_lines[i].RenderTransform;
            _lines[i].BeginAnimation(OpacityProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _lines[i].Opacity = LineOpacity[i];
            scale.ScaleX = scale.ScaleY = LineScale[i];
        }
    }

    // ---- Read along ----

    // Готовит текущую строку: разбивает на слова и считает, когда читается каждое.
    private void SetupReadAlong()
    {
        ClearReadAlong();

        var lines = Lines;
        var active = Index;
        if (!ReadAlong || Clock == null || lines == null || active < 0 || active >= lines.Count)
            return;

        var parts = lines[active].Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return;

        var line = _lines[Rows / 2];
        line.Inlines.Clear();
        for (var i = 0; i < parts.Length; i++)
        {
            var run = new Run(parts[i]);
            _words.Add(run);
            line.Inlines.Add(run);
            if (i < parts.Length - 1)
                line.Inlines.Add(new Run(" "));
        }

        var start = lines[active].Time.TotalSeconds;
        var end = active + 1 < lines.Count ? lines[active + 1].Time.TotalSeconds : start + 5;
        var duration = Math.Max(0.5, end - start);
        var dwell = parts.Select(part => DwellBase + part.Length * DwellPerChar).ToArray();
        var total = dwell.Sum();

        // Строка читается за 92% своего времени, но не медленнее обычного темпа в полтора раза.
        var scale = Math.Min(duration * 0.92, total * 1.5) / total;
        _starts = new double[parts.Length];
        var at = 0.0;
        for (var i = 0; i < parts.Length; i++)
        {
            _starts[i] = at;
            at += dwell[i] * scale;
        }

        _lineStart = start;
        _word = -2;
        _lineTop = double.NaN;
        EnsureLoop();
    }

    private void ClearReadAlong()
    {
        _words.Clear();
        _starts = Array.Empty<double>();
        _word = -2;
        _lineTop = double.NaN;
        _fade.Snap(0);
        _pill.Opacity = 0;
    }

    private void EnsureLoop()
    {
        var want = IsLoaded && IsVisible && _words.Count > 0;
        if (want == _looping)
            return;

        if (want)
        {
            _lastTick = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += OnFrame;
        }
        else
        {
            CompositionTarget.Rendering -= OnFrame;
        }

        _looping = want;
    }

    private void StopLoop()
    {
        if (!_looping)
            return;

        CompositionTarget.Rendering -= OnFrame;
        _looping = false;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = Stopwatch.GetTimestamp();
        var dt = Math.Clamp((now - _lastTick) / (double)Stopwatch.Frequency, 0.001, 0.05);
        _lastTick = now;

        if (_words.Count == 0)
        {
            StopLoop();
            return;
        }

        if (Clock is { } clock)
            UpdateWord(clock.LyricSeconds);

        _left.Advance(dt);
        _right.Advance(dt);
        _top.Advance(dt);
        _fade.Advance(dt);

        _pill.Width = Math.Max(0, _right.Value - _left.Value);
        _pillMove.X = _left.Value;
        _pillMove.Y = _top.Value;
        _pill.Opacity = Math.Clamp(_fade.Value, 0, 1);
    }

    // Переходит к слову, которое читается сейчас.
    private void UpdateWord(double positionSeconds)
    {
        var t = positionSeconds - _lineStart;
        var index = -1;
        for (var i = 0; i < _starts.Length && _starts[i] <= t; i++)
            index = i;

        if (index == _word)
            return;

        _word = index;
        try
        {
            ShowWord();
        }
        catch (InvalidOperationException ex)
        {
            Log.Write(ex, "LyricsCarousel.ReadAlong"); // раскладка строки ещё не готова: подсветка слов выключается для строки
            ClearReadAlong();
            Refill(animate: 0);
        }
    }

    private void ShowWord()
    {
        for (var i = 0; i < _words.Count; i++)
            _words[i].Foreground = i < _word ? _bright : i == _word ? _now : _dim;

        if (_word < 0)
        {
            _fade.Target = 0;
            return;
        }

        var line = _lines[Rows / 2];
        line.UpdateLayout();
        var word = _words[_word];
        var start = word.ContentStart.GetCharacterRect(LogicalDirection.Forward);
        var end = word.ContentEnd.GetCharacterRect(LogicalDirection.Backward);
        if (start.IsEmpty || end.IsEmpty)
            return;

        // Слой пилюли делит со строкой масштаб, поэтому координаты берутся без его учёта: смещение строки в ячейке плюс
        // прямоугольник слова внутри TextBlock.
        var pad = line.FontSize * PillPad;
        var offset = VisualTreeHelper.GetOffset(line);
        var topLeft = new Point(start.Left - pad + offset.X, start.Top + offset.Y);
        var bottomRight = new Point(end.Right + pad + offset.X, start.Bottom + offset.Y);
        var height = bottomRight.Y - topLeft.Y;
        _pill.Height = height;
        _pill.CornerRadius = new CornerRadius(height * 0.34);

        var forward = topLeft.X >= _left.Target;
        var fresh = double.IsNaN(_lineTop) || Math.Abs(topLeft.Y - _lineTop) > 2 || _fade.Value < 0.05;
        if (fresh || Motion.Reduced)
        {
            // Новая строка или первое слово: пилюля раскрывается с левого края слова, а не едет через весь текст.
            _left.Snap(topLeft.X);
            _right.Snap(fresh ? topLeft.X : bottomRight.X);
            _top.Snap(topLeft.Y);
        }

        _lineTop = topLeft.Y;
        (forward ? _right : _left).Tune(520, 40);
        (forward ? _left : _right).Tune(210, 26);
        _top.Tune(600, 48);
        _fade.Tune(300, 30);
        _left.Target = topLeft.X;
        _right.Target = bottomRight.X;
        _top.Target = topLeft.Y;
        _fade.Target = 1;

        if (Motion.Reduced)
        {
            _left.Snap(_left.Target);
            _right.Snap(_right.Target);
            _fade.Snap(1);
        }
    }
}
