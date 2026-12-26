using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Csopak.Wpf.Services;

public static class ThemeService
{
    public static bool CurrentDark { get; private set; } = SystemIsDark();

    public static bool IsDark(int mode) => mode == 2 || mode == 0 && SystemIsDark();

    public static bool SystemIsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return Convert.ToInt32(key?.GetValue("AppsUseLightTheme", 1)) == 0;
        }
        catch { return false; }
    }

    public static void Apply(int mode)
    {
        bool dark = IsDark(mode);
        CurrentDark = dark;
        Set("WindowBrush", dark ? "#202124" : "#F5F6F8");
        Set("ToolbarBrush", dark ? "#202124" : "#FFFFFF");
        Set("PanelBrush", dark ? "#25272B" : "#FFFFFF");
        Set("InputBrush", dark ? "#1C1E21" : "#FFFFFF");
        Set("TextBrush", dark ? "#F1F3F7" : "#17233B");
        Set("MutedBrush", dark ? "#A7B7D3" : "#67789C");
        Set("BorderBrush", dark ? "#393D46" : "#D4DBE7");
        Set("HoverBrush", dark ? "#30343B" : "#EAF1FC");
        Set("TabSelectedBrush", dark ? "#363940" : "#E3E5E8");
        Set("SelectionBrush", dark ? "#304D79" : "#DAE7FA");
        Set("SelectedTextBrush", dark ? "#FFFFFF" : "#14243F");
        Set("AccentBrush", dark ? "#3678E9" : "#2D6DE0");
        Set("AccentHoverBrush", dark ? "#4B8AF2" : "#1E5ECB");
        Set("ScrollThumbBrush", dark ? "#62666E" : "#969BA3");
        Set("ScrollThumbHoverBrush", dark ? "#858B95" : "#737B86");
    }

    private static void Set(string name, string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        Application.Current.Resources[name] = brush;
    }
}
