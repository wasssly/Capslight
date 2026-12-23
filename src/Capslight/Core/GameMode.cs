namespace Capslight.Core;

/// <summary>
/// Игровой режим: пока на экране полноэкранное приложение (игра, видео), остров ничем не отвлекает.
/// Уведомления не показываются (они остаются в истории), спектр не считается, анимации упрощены.
/// Состояние выставляет главное окно, читают его любые потоки.
/// </summary>
public static class GameMode
{
    private static volatile bool _active;

    /// <summary>Игровой режим включён в настройках и сейчас открыто полноэкранное приложение.</summary>
    public static bool Active => _active;

    public static void Set(bool active) => _active = active;
}
