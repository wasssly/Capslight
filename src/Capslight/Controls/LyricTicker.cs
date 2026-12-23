using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Capslight.Core;

namespace Capslight.Controls;

/// <summary>
/// Одна строка текста песни в свёрнутом острове. Система отображения перенесена из острова Lumisense.
/// Остров сам расширяется под каждую строку (до предела), поэтому строка почти всегда показана целиком и не прокручивается.
/// Смена строки: буквы старой по очереди уезжают вверх, а буквы новой выезжают снизу («каток», <see cref="WordRollLayer"/>);
/// остров растёт тут же, а если он ещё заметно растёт, новая строка ждёт. Строка, не влезающая даже в самый широкий остров,
/// не обрезается многоточием: после паузы она один раз прокручивается справа налево до конца, пока не придёт следующая,
/// а края плавно гаснут только там, где текст реально обрезан. Без катка (выключен или нет анимаций) работает обычная смена:
/// старая строка уходит вверх и гаснет, новая приходит снизу. После показа все анимации снимаются: неподвижный текст чёткий.
/// </summary>
public sealed class LyricTicker : Grid
{
    private const double Edge = 8;             // запас по краям при подгонке ширины острова
    private const double LineHeightPx = 16;   // фиксированная высота строки: вертикальное положение текста не зависит от набора букв
    private const double Slide = 6;            // на сколько пикселей строка въезжает и уезжает
    private const double MarqueeInset = 10;    // отступ бегущей строки от левого края окна
    private const double MarqueePause = 0.7;   // пауза перед началом прокрутки
    private const double MarqueeSpeed = 45;    // пикселей в секунду

    private static readonly Brush Dim = Theme.Ink(0x99);

    private readonly TextBlock _text;
    private readonly TranslateTransform _textMove = new();
    private readonly WordRollLayer _roll = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Canvas _marqueeCanvas;
    private readonly TextBlock _marqueeText;
    private readonly TranslateTransform _marqueeMove = new();
    private readonly Rectangle _fadeLeft;
    private readonly Rectangle _fadeRight;
    private string? _pending;
    private double _boxWidth;
    private double _window = 8;

    public LyricTicker()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        // Центрует раскладка, а блок по размеру строки лежит на целом пикселе: центровка внутри блока давала мягкий текст.
        _text = new TextBlock
        {
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            LineHeight = LineHeightPx,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            Foreground = Theme.Ink(),
            // Центр, а не левый край: старая и новая строка катка разной длины стоят в слое по центру, и в конце катка
            // слой не «перепрыгивает» на новое место, когда уходящая строка убирается.
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = _textMove
        };

        // Бегущая строка в Canvas: иначе раскладка обрезала бы блок по ширине окна.
        _marqueeText = new TextBlock
        {
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            LineHeight = LineHeightPx,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            Foreground = Theme.Ink(),
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.None,
            RenderTransform = _marqueeMove
        };
        Canvas.SetLeft(_marqueeText, MarqueeInset);
        _marqueeCanvas = new Canvas { Height = 18, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        _marqueeCanvas.Children.Add(_marqueeText);

        // Края гаснут полосками цвета тела острова поверх текста: маска прозрачности рисовала бы буквы через поверхность,
        // и они мылились бы.
        _fadeLeft = CreateFade(HorizontalAlignment.Left);
        _fadeRight = CreateFade(HorizontalAlignment.Right);

        Children.Add(_text);
        Children.Add(_roll);
        Children.Add(_marqueeCanvas);
        Children.Add(_fadeLeft);
        Children.Add(_fadeRight);
    }

    /// <summary>Каток букв при смене строки (настройка «Анимация букв»).</summary>
    public bool WordRoll { get; set; } = true;

    private static Rectangle CreateFade(HorizontalAlignment side)
    {
        var mask = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        mask.GradientStops.Add(new GradientStop(side == HorizontalAlignment.Left ? Colors.Black : Color.FromArgb(0, 0, 0, 0), 0));
        mask.GradientStops.Add(new GradientStop(side == HorizontalAlignment.Left ? Color.FromArgb(0, 0, 0, 0) : Colors.Black, 1));
        mask.Freeze();

        return new Rectangle
        {
            Width = 14,
            HorizontalAlignment = side,
            Fill = Theme.Body,
            OpacityMask = mask,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
    }

    /// <summary>Строка, которая сейчас показана (для проверок и повторных вызовов).</summary>
    public string CurrentText => _pending ?? (_roll.Active ? _roll.FullText : _text.Text);

    public void Show(string text, bool isTitle, double seconds, double boxWidth, bool snap)
    {
        _boxWidth = boxWidth;
        _window = seconds;

        var brush = isTitle ? Dim : Theme.Ink();
        _text.Foreground = brush;
        _marqueeText.Foreground = brush;

        if (CurrentText == text)
            return;

        StopMarquee();

        var animate = !snap && !Motion.Reduced;

        // Длинная строка не обрезается многоточием, а прокручивается, поэтому без катка букв.
        var overflow = Overflow(text) > 1;
        RollText(text, animate, WordRoll && !overflow, () => StartMarquee(text), AvailableWidth, outMs: 150, inMs: 340);
    }

    // Ширина, в которую должен влезть катающийся текст: остров расширяется под строку до предела.
    private double AvailableWidth => Math.Max(10, _boxWidth - 2 * Edge);

    // Пока остров заметно растёт, новая строка ждёт: к её появлению форма уже почти на месте.
    private double GrowDelayMs => _boxWidth - ActualWidth > 8 ? 150 : 0;

    // Насколько строка шире места под неё в самом широком острове (0, если влезает).
    private double Overflow(string text) => text.Length > 0 ? Measure(text) - AvailableWidth : 0;

    private double Measure(string text)
    {
        if (text.Length == 0)
            return 0;

        var probe = new TextBlock
        {
            Text = text,
            FontFamily = _text.FontFamily,
            FontSize = _text.FontSize,
            FontStyle = _text.FontStyle,
            FontWeight = _text.FontWeight,
            FontStretch = _text.FontStretch,
            TextWrapping = TextWrapping.NoWrap
        };
        TextOptions.SetTextFormattingMode(probe, TextOptions.GetTextFormattingMode(_text));
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return Math.Ceiling(probe.DesiredSize.Width);
    }

    // Каток букв: текст катается по буквам поверх TextBlock (он остаётся источником шрифта и запасным вариантом). Слишком
    // длинный текст обрезается многоточием по ширине строки. Без катка или без анимации работает обычная смена.
    private void RollText(string text, bool animate, bool rollEnabled, Action applied, double availableWidth, double outMs, double inMs)
    {
        var rolled = _roll.Active;
        var display = animate && rollEnabled ? WordRollLayer.Fit(text, _text, availableWidth) : null;
        if (display is null)
        {
            _roll.Clear();
            _text.BeginAnimation(OpacityProperty, null);
            _text.Opacity = 1;
            SwapText(text, animate, applied, outMs, inMs);
            return;
        }

        if ((rolled ? _roll.FullText : _text.Text) == text)
        {
            applied();
            return;
        }

        _pending = null;
        var previous = _text.Text;
        _text.Text = text;
        _text.BeginAnimation(OpacityProperty, null);
        _text.Opacity = 0;
        var previousDisplay = rolled || string.IsNullOrEmpty(previous)
            ? null
            : WordRollLayer.Fit(previous, _text, availableWidth) ?? previous;
        _roll.Show(text, display, _text, previousDisplay, animate: true);
        applied();
    }

    // Обычная смена: старая строка чуть уходит вверх, пока гаснет, новая приходит снизу на те же 6 пикселей. Движение кончается
    // раньше проявления, чтобы последние доли пикселя проходили на ещё полупрозрачном тексте и не были видны как «шаг».
    private void SwapText(string text, bool animate, Action applied, double outMs, double inMs)
    {
        if (!animate)
        {
            _pending = null;
            _text.BeginAnimation(OpacityProperty, null);
            _textMove.BeginAnimation(TranslateTransform.YProperty, null);
            _text.Text = text;
            _text.Opacity = 1;
            _textMove.Y = 0;
            applied();
            return;
        }

        if (_text.Text == text)
        {
            // Вернулись к строке, которая ещё на экране (быстрое «вперёд и назад»): уход отменяем, иначе по его окончании
            // показалась бы промежуточная строка, а не эта.
            _pending = null;
            _text.BeginAnimation(OpacityProperty, null);
            _text.Opacity = 1;
            _textMove.BeginAnimation(TranslateTransform.YProperty, null);
            _textMove.Y = 0;
            applied();
            return;
        }

        _pending = text;
        _textMove.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(-Slide, TimeSpan.FromMilliseconds(outMs)) { EasingFunction = AppleMotion.Accelerate });

        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(outMs)) { EasingFunction = AppleMotion.Accelerate };
        fade.Completed += (_, _) =>
        {
            if (_pending is not { } latest)
                return;

            _pending = null;
            _text.Text = latest;
            applied();

            // Остров ещё растёт под эту строку: она проявляется, когда форма почти доросла, а не раскрывается из центра.
            var wait = TimeSpan.FromMilliseconds(GrowDelayMs);
            _text.Opacity = 0;
            _textMove.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(Slide, 0, TimeSpan.FromMilliseconds(inMs * 0.75)) { BeginTime = wait, EasingFunction = AppleMotion.Decelerate });

            var reveal = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(inMs)) { BeginTime = wait, EasingFunction = AppleMotion.Decelerate };

            // После показа часы снимаются: удерживающая анимация оставляла бы текст в «анимированной» отрисовке.
            reveal.Completed += (_, _) =>
            {
                if (_pending != null)
                    return;

                _text.BeginAnimation(OpacityProperty, null);
                _text.Opacity = 1;
                _textMove.BeginAnimation(TranslateTransform.YProperty, null);
                _textMove.Y = 0;
            };
            _text.BeginAnimation(OpacityProperty, reveal);
        };
        _text.BeginAnimation(OpacityProperty, fade);
    }

    private void StopMarquee()
    {
        if (_marqueeCanvas.Visibility != Visibility.Visible)
            return;

        _marqueeMove.BeginAnimation(TranslateTransform.XProperty, null);
        _marqueeMove.X = 0;
        _marqueeCanvas.BeginAnimation(OpacityProperty, null);
        _marqueeCanvas.Visibility = Visibility.Collapsed;
        _fadeLeft.Visibility = _fadeRight.Visibility = Visibility.Collapsed;
        _fadeLeft.BeginAnimation(OpacityProperty, null);
        _fadeRight.BeginAnimation(OpacityProperty, null);
        _text.Visibility = Visibility.Visible;
    }

    // Строка показывается с начала и после паузы прокручивается до конца, пока не придёт следующая.
    private void StartMarquee(string text)
    {
        if (CurrentText != text || Overflow(text) <= 1)
            return;

        StopMarquee();
        _marqueeText.Text = text;
        _marqueeText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var textWidth = Math.Ceiling(_marqueeText.DesiredSize.Width);

        // Остров к концу раскрывается на всю ширину, поэтому путь считается от неё.
        var distance = textWidth + MarqueeInset * 2 - _boxWidth;
        if (distance <= 0)
            return;

        _text.Visibility = Visibility.Hidden;
        _roll.Clear();
        _marqueeCanvas.Visibility = Visibility.Visible;
        _marqueeCanvas.Opacity = 1;

        // Края окна гаснут только там, где текст реально обрезан: в начале строки слева, а в конце справа полосы нет.
        _fadeLeft.Visibility = _fadeRight.Visibility = Visibility.Visible;
        _fadeLeft.Opacity = 0;
        _fadeRight.Opacity = 1;
        if (Motion.Reduced)
            return;

        // Новая строка проявляется, как и обычная: без этого длинная строка возникала сразу на полной яркости.
        _marqueeCanvas.Opacity = 0;
        _marqueeCanvas.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(340))
        {
            BeginTime = TimeSpan.FromMilliseconds(GrowDelayMs),
            EasingFunction = AppleMotion.Decelerate
        });

        var window = _window > 0 ? _window : 8;
        var scrollSeconds = Math.Clamp(Math.Min(distance / MarqueeSpeed, window - MarqueePause - 0.4), 0.6, 12);
        _marqueeMove.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, -distance, TimeSpan.FromSeconds(scrollSeconds))
        {
            BeginTime = TimeSpan.FromSeconds(MarqueePause),
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            FillBehavior = FillBehavior.HoldEnd
        });

        var ramp = TimeSpan.FromMilliseconds(260);
        _fadeLeft.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, ramp)
        {
            BeginTime = TimeSpan.FromSeconds(MarqueePause),
            FillBehavior = FillBehavior.HoldEnd
        });
        _fadeRight.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, ramp)
        {
            BeginTime = TimeSpan.FromSeconds(MarqueePause + Math.Max(0, scrollSeconds - 0.26)),
            FillBehavior = FillBehavior.HoldEnd
        });
    }
}
