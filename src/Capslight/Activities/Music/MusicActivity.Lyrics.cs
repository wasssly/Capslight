using System.Windows;
using Capslight.Core;
using Capslight.Services;

namespace Capslight.Activities.Music;

public sealed partial class MusicActivity
{
    private async void StartLyricsFetch(MusicInfo info)
    {
        _lyricsCts?.Cancel();
        _lyricsDuration = info.Duration;

        if (!_settings.LyricsEnabled)
            return;

        var cts = new CancellationTokenSource();
        _lyricsCts = cts;

        try
        {
            var variants = await _lyricsService.GetAsync(info.Title, info.Artist, info.Duration, cts.Token);
            if (cts.IsCancellationRequested)
                return;

            _variants = variants;
            _variantIndex = 0;
            _extraLoaded = variants.Any(variant => variant.Source != "LRCLIB");
            ShowVariant();
        }
        catch (OperationCanceledException)
        {
            // трек сменился, пока искали текст
        }
        catch (Exception ex)
        {
            Log.Write(ex, "MusicActivity.StartLyricsFetch");
        }
    }

    private void ResetVariants()
    {
        _variants = Array.Empty<LyricsVariant>();
        _variantIndex = 0;
        _extraLoaded = false;
        OnPropertyChanged(nameof(CanSwitchLyrics));
    }

    // Показать выбранный вариант текста: строки, ширина острова и подсветка текущей строки.
    private void ShowVariant()
    {
        var lines = _variants.Count > 0 ? _variants[_variantIndex].Lines : Array.Empty<LyricLine>();
        _lyrics = lines;
        HasLyrics = lines.Count > 0;
        OnPropertyChanged(nameof(Lyrics));
        OnPropertyChanged(nameof(CanSwitchLyrics));
        ApplyLyricWidth(LyricWidthFor(lines));
        UpdateTimeline();
    }

    /// <summary>Кнопка «другой текст» нужна, когда есть из чего выбирать или можно спросить дополнительные источники.</summary>
    public bool CanSwitchLyrics => HasLyrics && (_variants.Count > 1 || (_settings.ExtraLyricSources && !_extraLoaded));

    /// <summary>
    /// Следующий вариант текста (по кругу). Если варианты кончились, а дополнительные источники ещё не спрашивали,
    /// спрашивает их: так лишних запросов не бывает, пока текст всех устраивает.
    /// </summary>
    public async void NextLyricsVariant()
    {
        var info = _info;
        if (info == null || _variantBusy || !HasLyrics)
            return;

        _variantBusy = true;
        try
        {
            if (_variantIndex + 1 >= _variants.Count && _settings.ExtraLyricSources && !_extraLoaded)
            {
                _extraLoaded = true;
                var more = await _lyricsService.GetExtraVariantsAsync(
                    info.Title, info.Artist, info.Duration, _variants, _lyricsCts?.Token ?? CancellationToken.None);
                if (more.Count > 0)
                    _variants = _variants.Concat(more).ToList();
            }

            if (_variants.Count < 2)
            {
                Notify(Loc.T("lyrics.noOther"));
                OnPropertyChanged(nameof(CanSwitchLyrics));
                return;
            }

            _variantIndex = (_variantIndex + 1) % _variants.Count;
            ShowVariant();
            Notify(Loc.T("lyrics.variant", _variants[_variantIndex].Source, _variantIndex + 1, _variants.Count));
        }
        catch (OperationCanceledException)
        {
            // трек сменился
        }
        catch (Exception ex)
        {
            Log.Write(ex, "MusicActivity.NextLyricsVariant");
        }
        finally
        {
            _variantBusy = false;
        }
    }

    private void Notify(string title) =>
        _postToast?.Invoke(new Toast(ToastKind.Neutral, "Lyrics", title, Seconds: 2, Remember: false));

    private void SetLine(string text, bool isTitle, double seconds)
    {
        if (text == _line.Text && isTitle == _line.IsTitle)
            return;

        var width = WidthFor(text, isTitle);

        _boxBase = width - LyricInset;
        _line = new LineInfo(text, isTitle, seconds, _boxBase + _settings.CompactExtraWidth);
        LineChanged?.Invoke(_line);

        if (Math.Abs(width - _compactWidth) > 0.5)
        {
            _compactWidth = width;
            InvalidateLayout();
        }
    }

    // По умолчанию ширина следует за текущей строкой: короткая строка даёт узкий остров, длинная широкий.
    // Выключено («Ширина по строке» в настройках): с текстом песни ширина одна на весь трек, остров не дёргается.
    // Без текста он подгоняется под название.
    private double WidthFor(string text, bool isTitle)
    {
        if (!_settings.DynamicLyricWidth && _lyricWidth > 0)
            return _lyricWidth;

        // Как в Lumisense: остров точно по ширине строки (и название трека тоже), до предела; дальше строка прокручивается.
        // Без сглаживания: ширина едет на пружине сама, а шаг сетки «толкал» остров лишний раз.
        if (text.Length == 0)
            return MediaMinWidth;

        var textWidth = Math.Ceiling(TextMeasure.Width(text, 12.5, FontWeights.SemiBold));
        return Math.Clamp(textWidth + 2 * LyricEdge + LyricInset, MediaMinWidth, MediaMaxWidth);
    }

    // Ширина по строке, в которую укладывается 85% строк, но не уже 280.
    private double LyricWidthFor(IReadOnlyList<LyricLine> lines)
    {
        var widths = lines
            .Where(l => l.Text.Length > 0)
            .Select(l => Math.Ceiling(TextMeasure.Width(l.Text, 12.5, FontWeights.SemiBold)))
            .OrderBy(w => w)
            .ToList();

        if (widths.Count == 0)
            return 0;

        var typical = widths[Math.Min(widths.Count - 1, (int)(widths.Count * 0.85))];
        return Math.Clamp(typical + 2 * LyricEdge + LyricInset, 280, MediaMaxWidth);
    }

    private void ApplyLyricWidth(double lyricWidth)
    {
        _lyricWidth = lyricWidth;

        var width = WidthFor(_line.Text, _line.IsTitle);
        _boxBase = width - LyricInset;
        _line = new LineInfo(_line.Text, _line.IsTitle, _line.Seconds, _boxBase + _settings.CompactExtraWidth);
        LineChanged?.Invoke(_line);

        if (Math.Abs(width - _compactWidth) > 0.5)
        {
            _compactWidth = width;
            InvalidateLayout();
        }
    }
}
