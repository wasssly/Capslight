using System.Windows.Controls;
using Capslight.Controls;
using Capslight.Core;

namespace Capslight.Menu;

public sealed partial class IslandSettingsView
{
    // Музыка: переключатель модуля вверху, остальное по темам.
    private void BuildMusic(StackPanel page)
    {
        page.Children.Add(Card(
            ToggleRow(Loc.T("settings.music"), _settings.MusicEnabled, v => _settings.MusicEnabled = v, refresh: true)));

        if (_settings.MusicEnabled)
        {
            Section(page, Loc.T("settings.grpPlayer"));
            page.Children.Add(Card(
                ToggleRow(Loc.T("settings.localPlayers"), _settings.LocalPlayersEnabled, v => _settings.LocalPlayersEnabled = v),
                ToggleRow(Loc.T("settings.remainingTime"), _settings.ShowRemainingTime, v => _settings.ShowRemainingTime = v),
                ToggleRow(Loc.T("settings.notifyTrack"), _settings.NotifyTrackChange, v => _settings.NotifyTrackChange = v),
                ToggleRow(Loc.T("settings.playerWheel"), _settings.PlayerWheelVolume, v => _settings.PlayerWheelVolume = v),
                ToggleRow(Loc.T("settings.coverPulse"), _settings.CoverPulse, v => _settings.CoverPulse = v),
                ToggleRow(Loc.T("settings.swipe"), _settings.SwipeGestures, v => _settings.SwipeGestures = v),
                ToggleRow(Loc.T("settings.roundCover"), _settings.RoundCover, v => _settings.RoundCover = v),
                StepperRow(Loc.T("settings.musicHide"), _settings.MusicHideAfterPauseSeconds, 2, 60, 2,
                    v => Loc.T("settings.seconds", v), v => _settings.MusicHideAfterPauseSeconds = v)));

            Section(page, Loc.T("settings.grpLyrics"));
            page.Children.Add(Card(
                ToggleRow(Loc.T("settings.lyrics"), _settings.LyricsEnabled, v => _settings.LyricsEnabled = v),
                StepperRow(Loc.T("settings.lyricsOffset"), _settings.LyricsOffsetMs, -3000, 3000, 100,
                    v => (v / 1000.0).ToString("+0.0;-0.0;0.0", System.Globalization.CultureInfo.InvariantCulture) + " " + Loc.T("settings.secondsShort"),
                    v => _settings.LyricsOffsetMs = v),
                ToggleRow(Loc.T("settings.wordRoll"), _settings.LyricsWordRoll, v => _settings.LyricsWordRoll = v),
                ToggleRow(Loc.T("settings.readAlong"), _settings.LyricsReadAlong, v => _settings.LyricsReadAlong = v,
                    hint: Loc.T("settings.readAlongHint")),
                ToggleRow(Loc.T("settings.dynamicWidth"), _settings.DynamicLyricWidth, v => _settings.DynamicLyricWidth = v),
                ToggleRow(Loc.T("settings.extraLyrics"), _settings.ExtraLyricSources, v => _settings.ExtraLyricSources = v)));

            Section(page, Loc.T("settings.grpSpectrum"));
            page.Children.Add(Card(
                ToggleRow(Loc.T("settings.spectrum"), _settings.SpectrumEnabled, v => _settings.SpectrumEnabled = v),
                ToggleRow(Loc.T("settings.musicBackdrop"), _settings.MusicBackdrop, v => _settings.MusicBackdrop = v, refresh: true),
                SegmentRow(Loc.T("settings.spectrumStyle"),
                    SpectrumBars.Looks.Select(look => Loc.T("settings.style" + look)).ToList(),
                    Math.Max(0, Array.IndexOf(SpectrumBars.Looks, _settings.SpectrumStyle)),
                    i => _settings.SpectrumStyle = SpectrumBars.Looks[i], spectrum: true)));

            // Вид фона раскрытого плеера имеет смысл, только пока фон включён.
            if (_settings.MusicBackdrop)
            {
                Gap(page);
                page.Children.Add(Card(BackdropRow()));
            }
        }
    }
}
