using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Capslight.Native;

namespace Capslight.Controls;

internal static class IslandTextInput
{
    internal static Action Bind(TextBox box, bool focus = false)
    {
        var typing = false;
        // Остров не активируется, чтобы не отбирать фокус у других программ: на время ввода окно берёт его себе.
        void EndTyping()
        {
            if (!typing)
                return;

            typing = false;
            Keyboard.ClearFocus();
            if (PresentationSource.FromVisual(box) is HwndSource source)
                NativeMethods.MakeNoActivateToolWindow(source.Handle);
        }

        void BeginTyping()
        {
            if (!typing && PresentationSource.FromVisual(box) is HwndSource source)
            {
                NativeMethods.AllowTyping(source.Handle);
                typing = true;
            }

            box.Focus();
            Keyboard.Focus(box);
        }

        box.PreviewMouseLeftButtonDown += (_, _) => BeginTyping();
        box.LostKeyboardFocus += (_, _) => EndTyping();
        if (focus)
            BeginTyping();
        return EndTyping;
    }
}
