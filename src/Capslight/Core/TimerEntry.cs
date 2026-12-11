namespace Capslight.Core;

/// <summary>Перевод набранных цифр в секунды таймера. Два способа набора, выбираются в настройках.</summary>
public static class TimerEntry
{
    /// <summary>
    /// fromLeft = false: цифры заполняются справа налево, как на микроволновке: 2 это 00:02, 25 это 00:25, 2500 это 25:00.
    /// fromLeft = true: сначала минуты, потом секунды: 2 это 02:00, 25 это 25:00, 251 это 25:10, 2530 это 25:30.
    /// Секунды больше 59 переносятся в минуты. Принимает до четырёх цифр.
    /// </summary>
    public static int ToSeconds(string digits, bool fromLeft)
    {
        if (string.IsNullOrEmpty(digits))
            return 0;

        int minutes, seconds;
        if (!fromLeft)
        {
            var padded = digits.PadLeft(4, '0');
            minutes = Parse(padded[..2]);
            seconds = Parse(padded[2..]);
        }
        else
        {
            minutes = digits.Length == 1 ? Parse(digits) : Parse(digits[..2]);
            seconds = digits.Length <= 2 ? 0 : Parse(digits[2..].PadRight(2, '0'));
        }

        return minutes * 60 + seconds;
    }

    private static int Parse(string digits) => int.Parse(digits, System.Globalization.CultureInfo.InvariantCulture);
}
