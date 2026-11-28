namespace Capslight.Core;

/// <summary>Строка, которую модуль добавляет в меню острова; Value — значение справа (например, остаток).</summary>
public sealed record MenuRow(string Title, Func<string?>? Value, Action Click);
