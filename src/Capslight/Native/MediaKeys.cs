using System.Runtime.InteropServices;

namespace Capslight.Native;

/// <summary>Мультимедийные клавиши: так управляем локальными плеерами, которые не сообщают системе о треке.</summary>
internal static class MediaKeys
{
    public enum Key : byte
    {
        Next = 0xB0,
        Previous = 0xB1,
        PlayPause = 0xB3
    }

    private const uint KeyEventExtendedKey = 0x0001;
    private const uint KeyEventKeyUp = 0x0002;

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte virtualKey, byte scan, uint flags, UIntPtr extraInfo);

    public static void Send(Key key)
    {
        keybd_event((byte)key, 0, KeyEventExtendedKey, UIntPtr.Zero);
        keybd_event((byte)key, 0, KeyEventExtendedKey | KeyEventKeyUp, UIntPtr.Zero);
    }
}
