using System.Windows;
using System.Windows.Media;
using Capslight.Activities.Music;
using Capslight.Controls;
using Capslight.Core;

namespace Capslight;

public partial class MainWindow
{
    // Рост с лёгким перелётом, сжатие уверенное; смена строки текста скользит без отскока.
    private void SetShapeTarget(FrameworkElement? view, Size size)
    {
        // Талисман знает, играет ли музыка: под неё уши танцуют, на паузе «спят».
        var music = _activities.Find<MusicActivity>();
        Mascot.Playing = music is { IsActive: true, IsPlaying: true };
        Mascot.Paused = music is { IsActive: true, IsPlaying: false };
        if (music is { IsActive: true })
            Mascot.Accent = music.AccentColor;

        // Новый трек: уши встряхиваются и на миг розовеют.
        var track = music is { IsActive: true } ? music.Title : null;
        if (track != _lastTrack)
        {
            if (_lastTrack != null && track != null)
                Mascot.Shake();

            _lastTrack = track;
        }

        SetMusicLayer(view, music);
        var growing = size.Width * size.Height >= _target.Width * _target.Height;
        var sameView = ReferenceEquals(view, _lastView) && Math.Abs(size.Height - _target.Height) < 0.5;
        _quietMorph = sameView;

        // Настройки: остров доезжает до размера без перелёта. Содержимое страниц лежит в конечном размере, и любой
        // перелёт пружины выглядел как «дыхание»: края острова то заходили на элементы, то отпускали их.
        if (_settingsOpen)
        {
            _w.Tune(340, Spring.DampingFor(340, 1.0));
            _h.Tune(340, Spring.DampingFor(340, 1.0));
        }

        // Ширина откликается чуть быстрее высоты при росте, высота быстрее при сжатии: остров движется «живой каплей».
        else if (sameView)
        {
            _w.Tune(340, Spring.DampingFor(340, 1.0));
            _h.Tune(340, Spring.DampingFor(340, 1.0));
        }
        else if (growing)
        {
            _w.Tune(360, Spring.DampingFor(360, Motion.OpeningDamping));
            _h.Tune(300, Spring.DampingFor(300, Motion.OpeningDamping));
        }
        else
        {
            _w.Tune(340, Spring.DampingFor(340, 0.9));
            _h.Tune(400, Spring.DampingFor(400, 0.9));
        }

        _lastView = view;
        _target = size;
        _compact = size.Height < CompactLimit;

        // Живой масштаб (наведение, нажатие) только у свёрнутого острова. У раскрытого он без отскока возвращается в 1:
        // иначе остаток наведения (1,07) пружинил бы вокруг единицы и сжимал всё содержимое.
        _scale.Tune(320, _compact ? 20 : Spring.DampingFor(320, 1.0));

        _w.Target = size.Width;
        _h.Target = size.Height;
        _r.Target = Math.Min(size.Height / 2, MaxRadius);
    }

    private readonly Spring _musicOpen = new(0, 330, 32);
    private readonly Spring _artSize = new(1, 260, 25);

    private void SetMusicLayer(FrameworkElement? view, MusicActivity? music)
    {
        if (music == null || view == null || (view != music.CompactView && view != music.ExpandedView))
        {
            MusicLayer.Visibility = Visibility.Collapsed;
            MusicLayer.DataContext = null;
            return;
        }

        _musicOpen.Target = view == music.ExpandedView ? 1 : 0;
        _artSize.Target = music.IsPlaying ? 1 : 0.86;
        if (MusicLayer.Visibility != Visibility.Visible)
        {
            _musicOpen.Snap(_musicOpen.Target);
            _artSize.Snap(_artSize.Target);
        }
        MusicLayer.DataContext = music;
        MusicLayer.Visibility = Visibility.Visible;
    }

    private void LayoutMusic(double width)
    {
        if (MusicLayer.DataContext is not MusicActivity music)
            return;

        var pull = Math.Clamp(_dragY.Value / 150, 0, 0.45);
        var t = Math.Clamp(_musicOpen.Value + (1 - _musicOpen.Value) * pull, 0, 1);
        var size = 22 + (72 * _artSize.Value - 22) * t;
        var center = 17 + 37 * t;
        var left = (HostWidth - width) / 2;
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX * UserScale * Math.Max(_scale.Value, 0.01);
        var settled = _musicOpen.IsSettled && _w.IsSettled && _artSize.IsSettled && _dragY.IsSettled && _scale.IsSettled;
        double Align(double value, double origin = 0) => settled
            ? origin + Math.Round((value - origin) * dpi) / dpi : value;

        // Координаты отсчитываются от движущихся краёв, даже при развороте пружины.
        ArtworkOffset.X = Align(left + 18 + 38 * t - size / 2, HostWidth / 2);
        ArtworkOffset.Y = Align(center - size / 2);
        ArtworkScale.ScaleX = ArtworkScale.ScaleY = size / 72;
        Artwork.CornerRadius = ArtworkImage.CornerRadius = new CornerRadius(
            _settings.RoundCover ? 36 : 20 - 4 * t);

        PlayerBars.Visibility = music.FaceRoom && _musicOpen.Value <= 0 ? Visibility.Collapsed : Visibility.Visible;
        PlayerBars.Opacity = music.FaceRoom ? Math.Clamp(_musicOpen.Value, 0, 1) : 1;
        BarsOffset.X = Align(left + width - 37 - 61 * t, HostWidth / 2);
        BarsOffset.Y = Align(center - 8 - 4 * t);
        BarsScale.ScaleX = (26 + 12 * t) / 38;
        BarsScale.ScaleY = (16 + 8 * t) / 24;
    }

    private void ShowBubble(IslandActivity activity)
    {
        var size = activity.BubbleSize;

        if (!ReferenceEquals(_bubbleActivity, activity) || Math.Abs(Bubble.Width - size.Width) > 0.5)
        {
            _bubblePressed = false;
            _bubbleActivity = activity;
            Bubble.ToolTip = _bubbleHover ? BubbleHint(activity) : null;
            Bubble.Width = size.Width;
            Bubble.Height = size.Height;
            Bubble.CornerRadius = new CornerRadius(size.Height / 2);

            var inner = new Size(Math.Max(1, size.Width), Math.Max(1, size.Height));
            _bubbleClip.Rect = new Rect(0, 0, inner.Width, inner.Height);
            _bubbleClip.RadiusX = _bubbleClip.RadiusY = inner.Height / 2;
            _bubbleViews.Show(activity.BubbleView, inner);
        }
    }

    private void SetTargets()
    {
        if (!IsHidden)
            Root.Visibility = Visibility.Visible;

        // Нажатие «сжимает» только свёрнутый остров. В раскрытом каждый клик по строке или стрелке в настройках сжимал
        // и снова разжимал всё содержимое, и страницы «дышали».
        _scale.Target = _pressed && _compact ? 0.95 : _hover && _compact ? 1.055 : 1;
        _bubbleScale.Target = _bubblePressed ? 0.93 : _bubbleHover ? 1.07 : 1;
        _offset.Target = IsHidden ? -(_target.Height + 30) : 0;

        Animate();
    }

    private double UserScale => Math.Clamp(_settings.IslandScalePercent, 70, 120) / 100.0;

    private void ApplyShape()
    {
        var w = Math.Max(_w.Value, 24) + Math.Max(0, _dragY.Value) * (MusicLayer.DataContext == null ? 0.65 : 1.65);
        // Пока остров тянут вниз, он вытягивается следом за курсором.
        var h = Math.Max(_h.Value, 24) + Math.Max(0, _dragY.Value);
        var r = Math.Clamp(_r.Value, 0, Math.Min(w, h) / 2);

        // «Желе»: пока остров быстро растёт или сжимается, его форма едва заметно вытягивается вдоль движения
        // и сплющивается поперёк (не больше 2,2 %). Деформируется только фигура и её обрезка, а не масштаб:
        // масштаб на каждом кадре заставлял бы пересчитывать эффекты внутри и мерцал.
        // В настройках «желе» выключено: края острова не должны ходить по содержимому страниц.
        var calm = Motion.Reduced || _settingsOpen || _quietMorph;
        var stretchX = calm ? 0 : Math.Clamp(_w.Velocity / w * 0.005, -0.022, 0.022);
        var stretchY = calm ? 0 : Math.Clamp(_h.Velocity / h * 0.005, -0.022, 0.022);
        w *= 1 + stretchX - stretchY * 0.4;
        h *= 1 + stretchY - stretchX * 0.4;
        r = Math.Min(r, Math.Min(w, h) / 2);

        LayoutMusic(w);
        Pill.Width = w;
        Pill.Height = h;
        Mascot.PlaceOn(w, h);
        ShapeGeometry.Fill(_pillShape, SmoothShape.RoundedRect(0, 0, w, h, r));
        ShapeGeometry.Fill(_clip, SmoothShape.RoundedRect((HostWidth - w) / 2, 0, w, h, r));

        var depth = Math.Clamp((h - 40) / 50, 0, 1);
        _shadowFar.Opacity = _shadowNear.Opacity = depth;
        if (depth > 0.01)
        {
            _shadowFar.Update(w, h, r);
            _shadowNear.Update(w, h, r);
        }

        // Размер из настроек умножается на «живой» масштаб (наведение, нажатие, появление).
        var user = UserScale;
        var scale = Math.Max(_scale.Value, 0.01) * user;
        IslandScale.ScaleX = IslandScale.ScaleY = scale;
        RootMove.Y = _offset.Value;
        if (IsHidden && _offset.Value == _offset.Target)
            Root.Visibility = Visibility.Hidden;
        RootMove.X = _dragX.Value;

        // Пузырь спрятан за правым краем острова, потом выходит наружу; содержимое проявляется последним.
        var split = _split.Value;
        Bubble.IsHitTestVisible = split >= 0.8 && _split.Target > 0 && !IsHidden;
        Bubble.Visibility = split > 0.01 && !IsHidden ? Visibility.Visible : Visibility.Collapsed;
        var bubbleScale = Math.Max(_bubbleScale.Value, 0.01) * user;
        var bubbleWidth = Bubble.Width * bubbleScale;
        // Левый край пузыря: спрятан за правым краем острова (split = 0) или стоит рядом через зазор (split = 1).
        // Масштаб пузыря считается от его левого края, поэтому левый край от масштаба не зависит.
        var bubbleLeft = w * scale / 2 - bubbleWidth + (BubbleGap * user + bubbleWidth) * split;
        BubbleMove.X = bubbleLeft + Bubble.Width / 2;
        BubbleScale.ScaleX = BubbleScale.ScaleY = bubbleScale;
        BubbleBody.Opacity = Math.Clamp(split * 2 - 1, 0, 1);

        UpdateNeck(w, h, r, scale, user, bubbleScale, bubbleLeft);
    }

    // Мостик между островом и пузырём. Круги берутся по скруглённым торцам двух капсул; пока пузырь вплотную или
    // перекрывает остров, торцы сливаются гладкой «перетяжкой», а к конечному зазору она истончается в ноль без скачка.
    private void UpdateNeck(double w, double h, double r, double scale, double user, double bubbleScale, double bubbleLeft)
    {
        ShapePath? bridge = null;

        if (Bubble.Visibility == Visibility.Visible && !Motion.Reduced && r >= h / 2 - 0.5)
        {
            var r1 = h * scale / 2;
            var r2 = Bubble.Height * bubbleScale / 2;
            var c1x = HostWidth / 2 + w * scale / 2 - r1;
            var c2x = HostWidth / 2 + bubbleLeft + r2;
            var rest = r1 + r2 + BubbleGap * user;          // расстояние между центрами торцов, когда пузырь встал на место
            var full = r1 + r2 - 0.5 * Math.Min(r1, r2);    // перекрытие, при котором мостик в полную силу

            if (c2x > c1x)
            {
                var v = 0.5 * Math.Clamp((rest - (c2x - c1x)) / (rest - full), 0, 1);
                bridge = Metaball.Bridge(c1x, r1, r1, c2x, r2, r2, v);
            }
        }

        ShapeGeometry.Fill(_neck, bridge);
    }

    // С талисманом остров опускается на высоту ушей, иначе они ушли бы за верхний край экрана.
    private static double RootTop(AppSettings settings) =>
        settings.TopMargin + (settings.Mascot is "Cat" or "Fox" or "Bunny" ? MascotEars.Room : 0);
}
