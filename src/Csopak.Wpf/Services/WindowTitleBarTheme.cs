using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Csopak.Wpf.Services;

internal static class WindowTitleBarTheme
{
    private const int UseImmersiveDarkMode = 20;
    private const int CaptionColor = 35;
    private const int TextColor = 36;
    private const int ColorDefault = unchecked((int)0xFFFFFFFF);

    public static void Apply(Window window, bool dark)
    {
        nint handle = new WindowInteropHelper(window).Handle;
        if (handle == 0) return;

        int enabled = dark ? 1 : 0;
        DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref enabled, sizeof(int));

        // Explicit caption colors keep the app's Dark choice dark even when Windows uses Light.
        int caption = dark ? 0x00242120 : ColorDefault; // COLORREF for #202124
        int text = dark ? 0x00F7F3F1 : ColorDefault; // COLORREF for #F1F3F7
        DwmSetWindowAttribute(handle, CaptionColor, ref caption, sizeof(int));
        DwmSetWindowAttribute(handle, TextColor, ref text, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}
