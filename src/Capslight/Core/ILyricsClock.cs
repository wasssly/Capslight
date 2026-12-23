namespace Capslight.Core;

/// <summary>Часы текста песни: позиция трека в секундах вместе со сдвигом текста из настроек.</summary>
public interface ILyricsClock
{
    double LyricSeconds { get; }
}
