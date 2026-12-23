using System.Windows.Media;

namespace Capslight.Activities.Music;

/// <summary>
/// Снимок состояния плеера; Position относится к моменту PositionAt. IsLocal: трек определён по окну плеера,
/// управлять можно только медиаклавишами. CanSeek: плеер принимает перемотку на любое место.
/// </summary>
public sealed record MusicInfo(
    string Title,
    string Artist,
    bool IsPlaying,
    ImageSource? Cover,
    TimeSpan Duration,
    TimeSpan Position,
    DateTime PositionAt,
    double Rate,
    bool IsLocal = false,
    bool CanSeek = false,
    string Source = "")
{
    /// <summary>
    /// Запись давно доиграла до конца, а источник всё ещё говорит «играет». Так ведут себя голосовые и видеосообщения
    /// мессенджеров: сессия остаётся «играющей» на последней секунде.
    /// </summary>
    public bool PlayedPastEnd(TimeSpan margin)
    {
        if (!IsPlaying || Duration <= TimeSpan.Zero)
            return false;

        var position = Position + TimeSpan.FromSeconds((DateTime.UtcNow - PositionAt).TotalSeconds * Rate);
        return position > Duration + margin;
    }

    /// <summary>Текущая позиция с учётом времени, прошедшего с момента снимка.</summary>
    public TimeSpan PositionNow()
    {
        var position = Position;

        if (IsPlaying)
            position += TimeSpan.FromSeconds((DateTime.UtcNow - PositionAt).TotalSeconds * Rate);

        if (Duration > TimeSpan.Zero && position > Duration)
            position = Duration;

        return position < TimeSpan.Zero ? TimeSpan.Zero : position;
    }
}
