using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Color = System.Windows.Media.Color;

namespace SharePrototype;

internal static class StudioTheme
{
    internal static void Apply(StudioSettings settings)
    {
        bool dark = settings.Theme != "Light";
        if (settings.Theme == "System")
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            dark = key?.GetValue("AppsUseLightTheme") is not int flag || flag == 0;
        }
        var resources = System.Windows.Application.Current.Resources;
        void Set(string key, string hex) => resources[key] = new SolidColorBrush((Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        Set("Page", dark ? "#0B0E17" : "#EDF1F8");
        Set("Surface", dark ? "#151B2A" : "#FFFFFF");
        Set("Raised", dark ? "#20293C" : "#DFE6F1");
        Set("Line", dark ? "#354059" : "#BAC6D8");
        Set("Ink", dark ? "#F4F6FC" : "#151C2C");
        Set("Muted", dark ? "#ACB8CE" : "#52617B");
        Set("Focus", dark ? "#FFFFFF" : "#182338");
        string accent = settings.Accent;
        try { Set("Accent", accent); } catch { accent = settings.Accent = "#68ACFF"; Set("Accent", accent); }
        var c = (Color)System.Windows.Media.ColorConverter.ConvertFromString(accent);
        double Bright(byte channel) { double x = channel / 255.0; return x <= .04045 ? x / 12.92 : Math.Pow((x + .055) / 1.055, 2.4); }
        double luminance = .2126 * Bright(c.R) + .7152 * Bright(c.G) + .0722 * Bright(c.B);
        Set("AccentInk", luminance > .179 ? "#000000" : "#FFFFFF");
        // Accent fills keep the chosen color. Small accent labels get a separate
        // contrast-safe tone so gold/pink also remain readable in light mode.
        double surfaceLuminance = dark ? .023 : .785; // Conservative raised-tile backgrounds.
        var text = c;
        for (int i = 0; i < 24; i++)
        {
            double value = .2126 * Bright(text.R) + .7152 * Bright(text.G) + .0722 * Bright(text.B);
            double contrast = (Math.Max(value, surfaceLuminance) + .05) / (Math.Min(value, surfaceLuminance) + .05);
            if (contrast >= 4.5) break;
            byte Blend(byte channel) => (byte)Math.Round(channel * .88 + (dark ? 255 : 0) * .12);
            text = Color.FromRgb(Blend(text.R), Blend(text.G), Blend(text.B));
        }
        resources["AccentText"] = new SolidColorBrush(text);
        foreach (System.Windows.Window window in System.Windows.Application.Current.Windows)
        {
            IntPtr handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            if (handle != IntPtr.Zero) { int useDark = dark ? 1 : 0; Native.DwmSetWindowAttribute(handle, 20, ref useDark, 4); }
        }
    }
}
