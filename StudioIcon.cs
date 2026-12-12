using W = System.Windows;
using Media = System.Windows.Media;

namespace SharePrototype;

public enum StudioIconKind { ArrowUp, ArrowDown, ArrowUpRight, ChevronDown, Plus, Minus, Stop, Minimize, Maximize, Restore, Close, Sun, Moon, Check }

// Icons share a 16-unit drawing grid and rounded strokes. They don't depend on
// font glyphs, text baselines, platform fallback fonts or external icon packages.
public sealed class StudioIcon : System.Windows.Controls.Control
{
    public static readonly W.DependencyProperty KindProperty = W.DependencyProperty.Register(
        nameof(Kind), typeof(StudioIconKind), typeof(StudioIcon), new W.FrameworkPropertyMetadata(StudioIconKind.ArrowUp, W.FrameworkPropertyMetadataOptions.AffectsRender));
    public StudioIconKind Kind { get => (StudioIconKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    static readonly Dictionary<StudioIconKind, Media.Geometry> Shapes = CreateShapes();

    public StudioIcon() { Width = Height = 16; Focusable = false; IsHitTestVisible = false; }

    protected override void OnRender(Media.DrawingContext drawing)
    {
        base.OnRender(drawing);
        if (ActualWidth <= 0 || ActualHeight <= 0 || !Shapes.TryGetValue(Kind, out var shape)) return;
        double size = Math.Min(ActualWidth, ActualHeight), scale = size / 16;
        var transform = new Media.Matrix(scale, 0, 0, scale, (ActualWidth - size) / 2, (ActualHeight - size) / 2);
        drawing.PushTransform(new Media.MatrixTransform(transform));
        var pen = new Media.Pen(Foreground, 2) { StartLineCap = Media.PenLineCap.Round, EndLineCap = Media.PenLineCap.Round, LineJoin = Media.PenLineJoin.Round };
        drawing.DrawGeometry(Kind == StudioIconKind.Stop ? Foreground : null, Kind == StudioIconKind.Stop ? null : pen, shape);
        drawing.Pop();
    }

    static Dictionary<StudioIconKind, Media.Geometry> CreateShapes()
    {
        var data = new Dictionary<StudioIconKind, string>
        {
            [StudioIconKind.ArrowUp] = "M8,13 V3 M3,8 L8,3 13,8",
            [StudioIconKind.ArrowDown] = "M8,3 V13 M3,8 L8,13 13,8",
            [StudioIconKind.ArrowUpRight] = "M3,13 L13,3 M5,3 H13 V11",
            [StudioIconKind.ChevronDown] = "M3,5.5 L8,10.5 13,5.5",
            [StudioIconKind.Plus] = "M8,3 V13 M3,8 H13",
            [StudioIconKind.Minus] = "M3,8 H13",
            [StudioIconKind.Stop] = "M4,4 H12 V12 H4 Z",
            [StudioIconKind.Minimize] = "M3,8 H13",
            [StudioIconKind.Maximize] = "M3,3 H13 V13 H3 Z",
            [StudioIconKind.Restore] = "M5,3 V2 H14 V11 H13 M2,5 H11 V14 H2 Z",
            [StudioIconKind.Close] = "M4,4 L12,12 M12,4 L4,12",
            [StudioIconKind.Sun] = "M11,8 A3,3 0 1 1 5,8 A3,3 0 1 1 11,8 M8,1 V2 M8,14 V15 M1,8 H2 M14,8 H15 M3,3 L4,4 M12,12 L13,13 M3,13 L4,12 M12,4 L13,3",
            [StudioIconKind.Moon] = "M13.5,9.5 A6,6 0 1 1 6.5,2.5 A5,5 0 0 0 13.5,9.5 Z",
            [StudioIconKind.Check] = "M3,8 L6.5,11.5 13,5"
        };
        return data.ToDictionary(pair => pair.Key, pair => { var geometry = Media.Geometry.Parse(pair.Value); geometry.Freeze(); return geometry; });
    }
}
