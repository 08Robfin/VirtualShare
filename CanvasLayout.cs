namespace SharePrototype;

internal static class CanvasLayout
{
    internal static bool RepairDisplays(StudioScene scene, IReadOnlyList<Native.Display> monitors)
    {
        bool changed = false;
        foreach (var layer in scene.Layers.Where(l => l.Kind == LayerKind.Display))
        {
            var monitor = monitors.FirstOrDefault(m => !m.IsVirtual && string.Equals(m.Id, layer.Device, StringComparison.OrdinalIgnoreCase));
            if (monitor is null) continue;
            var content = LayerRectangle.From(layer).Contain(monitor.Bounds.Width, monitor.Bounds.Height);
            if (Math.Abs(content.Width - layer.Width) < .001 && Math.Abs(content.Height - layer.Height) < .001) continue;
            content.Move(0, 0, scene.Width, scene.Height, 0).Apply(layer);
            changed = true;
        }
        return changed;
    }

    internal static bool CanArrange(StudioScene scene)
    {
        var displays = scene.Layers.Where(l => l.Visible && l.Kind == LayerKind.Display).ToArray();
        return displays.Length >= 2 && displays.All(l => !l.Locked);
    }

    internal static void ArrangeDisplays(StudioScene scene)
    {
        if (!CanArrange(scene)) return;
        var displays = scene.Layers.Where(l => l.Visible && l.Kind == LayerKind.Display).OrderBy(l => l.X).ToArray();
        double totalRatio = displays.Sum(l => l.Width / l.Height);
        double height = Math.Min(scene.Height, scene.Width / totalRatio);
        double x = (scene.Width - height * totalRatio) / 2;
        foreach (var layer in displays)
        {
            double width = height * (layer.Width / layer.Height);
            new LayerRectangle(x, (scene.Height - height) / 2, width, height).Apply(layer);
            x += width;
        }
    }

    internal static Size ParseRatio(string text)
    {
        var parts = text.Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[0], out int horizontal) || !int.TryParse(parts[1], out int vertical))
            throw new ArgumentException("Use width:height, such as 32:9.");
        return FromRatio(horizontal, vertical);
    }
    internal static Size FromRatio(int horizontal, int vertical)
    {
        if (horizontal < 1 || vertical < 1 || horizontal > 1000 || vertical > 1000 || horizontal / (double)vertical is < .25 or > 8)
            throw new ArgumentException("Use a ratio between 1:4 and 8:1, such as 16:9 or 32:9.");
        int divisor = Gcd(horizontal, vertical);
        horizontal /= divisor; vertical /= divisor;
        // Keep the requested shape exact while using aligned GPU dimensions.
        int widthStep = 4 / Gcd(horizontal, 4), heightStep = 2 / Gcd(vertical, 2);
        int step = widthStep * heightStep / Gcd(widthStep, heightStep);
        int scale = Math.Min(7680 / horizontal, 1080 / vertical) / step * step;
        if (scale == 0 || horizontal * scale < 256 || vertical * scale < 256)
            throw new ArgumentException("That ratio is too precise. Try smaller numbers, such as 16:9.");
        return new Size(horizontal * scale, vertical * scale);
    }

    internal static string RatioLabel(StudioScene scene)
    {
        foreach (var ratio in new[] { (16, 9), (32, 9), (48, 9), (21, 9), (1, 1), (9, 16) })
            if ((long)scene.Width * ratio.Item2 == (long)scene.Height * ratio.Item1) return $"{ratio.Item1}:{ratio.Item2}";
        int divisor = Gcd(scene.Width, scene.Height);
        return $"{scene.Width / divisor}:{scene.Height / divisor}";
    }

    internal static void Resize(StudioScene scene, Size size)
    {
        var visible = scene.Layers.Where(layer => layer.Visible).ToArray();
        if (visible.Length > 0)
        {
            double left = visible.Min(layer => layer.X), top = visible.Min(layer => layer.Y);
            double width = visible.Max(layer => layer.X + layer.Width) - left;
            double height = visible.Max(layer => layer.Y + layer.Height) - top;
            double scale = Math.Min(size.Width / Math.Max(1, width), size.Height / Math.Max(1, height));
            double offsetX = (size.Width - width * scale) / 2, offsetY = (size.Height - height * scale) / 2;
            foreach (var layer in scene.Layers)
            {
                layer.X = (layer.X - left) * scale + offsetX;
                layer.Y = (layer.Y - top) * scale + offsetY;
                layer.Width *= scale; layer.Height *= scale;
            }
        }
        scene.Width = size.Width; scene.Height = size.Height;
        scene.AutoSizeCanvas = false;
    }

    internal static void FitToSources(StudioScene scene)
    {
        var visible = scene.Layers.Where(layer => layer.Visible).ToArray();
        if (visible.Length == 0) return;
        double width = visible.Max(layer => layer.X + layer.Width) - visible.Min(layer => layer.X);
        double height = visible.Max(layer => layer.Y + layer.Height) - visible.Min(layer => layer.Y);
        double scale = Math.Min(1, Math.Min(7680 / Math.Max(1, width), 1080 / Math.Max(1, height)));
        var size = new Size(Math.Clamp((int)Math.Ceiling(width * scale / 4) * 4, 256, 7680), Math.Clamp((int)Math.Ceiling(height * scale / 2) * 2, 256, 1080));
        Resize(scene, size);
        scene.AutoSizeCanvas = true;
    }

    static int Gcd(int a, int b) { while (b != 0) { int next = a % b; a = b; b = next; } return a; }
}
