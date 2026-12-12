using System.Globalization;
using System.Windows.Media;

namespace SharePrototype;

internal static class TextOverlay
{
    internal static SceneLayer Create(string text, StudioScene scene)
    {
        double width = Math.Min(800, scene.Width * .9), height = Math.Min(130, scene.Height * .8);
        return new SceneLayer
        {
            Kind = LayerKind.Text, Name = "Text", Text = text, Visible = true, Locked = false,
            Width = width, Height = height, X = Math.Min(80, (scene.Width - width) / 2),
            Y = Math.Min(80, (scene.Height - height) / 2)
        };
    }

    internal static int FontPixels(SceneLayer layer)
    {
        // Measure only on a committed size or content change. Allow some
        // supersampling, leaving headroom for GDI+ bearings and the stroke.
        const double sample = 100;
        var family = new System.Windows.Media.FontFamily("Segoe UI");
        var metrics = new FormattedText(layer.Text, CultureInfo.CurrentUICulture,
            System.Windows.FlowDirection.LeftToRight,
            new Typeface(family, System.Windows.FontStyles.Normal,
                System.Windows.FontWeights.Bold, System.Windows.FontStretches.Normal),
            sample, System.Windows.Media.Brushes.White, 1);
        // WPF measures ems. The native source uses positive LOGFONT height
        // (the whole cell), and reserves at least one cell on each axis.
        double cell = sample * family.LineSpacing;
        double w = Math.Max(1, metrics.WidthIncludingTrailingWhitespace / cell + .06);
        double h = Math.Max(1, metrics.Height / cell + .06);
        double desired = 1.5 * Math.Min(layer.Width / w, layer.Height / h);
        double limit = Math.Min(14000 / Math.Max(w, h), Math.Sqrt(12000000 / (w * h)));
        return Math.Clamp((int)Math.Min(Math.Ceiling(desired), limit), 1, 2048);
    }

    internal static string NormalizeColor(string value)
    {
        string hex = value.Trim().TrimStart('#');
        if (hex.Length == 3) hex = string.Concat(hex.Select(c => new string(c, 2)));
        return hex.Length == 6 && hex.All(Uri.IsHexDigit) ? "#" + hex.ToUpperInvariant() : "";
    }
}
