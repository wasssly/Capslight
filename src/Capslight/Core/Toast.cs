namespace Capslight.Core;

public enum ToastKind
{
    Neutral,
    Good,
    Warning,
    Critical
}

/// <summary>
/// Короткое сообщение острова. Source: приложение, которое выводит клик по карточке;
/// Launch: что открыть, если окна нет (адрес, идентификатор приложения или путь к файлу); Seconds: 0 значит как обычно; Remember: false не записывать в историю уведомлений (подтверждения вроде «Скопировано»).
/// </summary>
public sealed record Toast(
    ToastKind Kind,
    string Icon,
    string Title,
    string? Detail = null,
    System.Windows.Media.ImageSource? Cover = null,
    string? Source = null,
    double Seconds = 0,
    string? Launch = null,
    bool Remember = true);
