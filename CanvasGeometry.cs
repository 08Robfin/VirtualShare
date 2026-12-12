namespace SharePrototype;

// Pure geometry, shared by hit-testing and gestures. Dimensions here are native
// preview pixels, not WPF DIPs (the hosted HWND may be on a different DPI).
internal readonly record struct CanvasViewport(double Left, double Top, double Width, double Height, int CanvasWidth, int CanvasHeight)
{
    internal static CanvasViewport Fit(int clientWidth, int clientHeight, int canvasWidth, int canvasHeight)
    {
        clientWidth = Math.Max(1, clientWidth);
        clientHeight = Math.Max(1, clientHeight);
        int width = Math.Max(1, (int)Math.Min(clientWidth, (long)clientHeight * canvasWidth / canvasHeight));
        int height = Math.Max(1, (int)Math.Min(clientHeight, (long)clientWidth * canvasHeight / canvasWidth));
        return new((clientWidth - width) / 2, (clientHeight - height) / 2, width, height, canvasWidth, canvasHeight);
    }
    internal double Scale => Math.Min(Width / CanvasWidth, Height / CanvasHeight);
    internal (double X, double Y) ToCanvas(double x, double y) => ((x - Left) * CanvasWidth / Width, (y - Top) * CanvasHeight / Height);
    internal bool Contains(double x, double y) => x >= Left && y >= Top && x < Left + Width && y < Top + Height;
}

internal readonly record struct LayerRectangle(double X, double Y, double Width, double Height)
{
    internal static LayerRectangle From(SceneLayer layer) => new(layer.X, layer.Y, layer.Width, layer.Height);
    // Match libobs SCALE_INNER. Existing items are aligned at the top left.
    internal LayerRectangle Contain(double sourceWidth, double sourceHeight, bool center = false)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0) return this;
        double scale = Math.Min(Width / sourceWidth, Height / sourceHeight);
        double w = sourceWidth * scale, h = sourceHeight * scale;
        return new(center ? X + (Width - w) / 2 : X, center ? Y + (Height - h) / 2 : Y, w, h);
    }
    internal void Apply(SceneLayer layer) { layer.X = X; layer.Y = Y; layer.Width = Width; layer.Height = Height; }
    internal bool Contains(double x, double y) => x >= X && y >= Y && x <= X + Width && y <= Y + Height;
    internal int Corner(double x, double y, double tolerance)
    {
        // Return bit 0 = left, bit 1 = top; -1 means no corner.
        double fromLeft = Math.Abs(x - X), fromRight = Math.Abs(x - X - Width);
        double fromTop = Math.Abs(y - Y), fromBottom = Math.Abs(y - Y - Height);
        bool left = fromLeft <= tolerance && fromLeft <= fromRight, right = fromRight <= tolerance && fromRight < fromLeft;
        bool top = fromTop <= tolerance && fromTop <= fromBottom, bottom = fromBottom <= tolerance && fromBottom < fromTop;
        return (left || right) && (top || bottom) ? (left ? 1 : 0) | (top ? 2 : 0) : -1;
    }
    internal LayerRectangle Move(double dx, double dy, int canvasWidth, int canvasHeight, double snap)
    {
        double x = Math.Clamp(X + dx, -Width + 24, canvasWidth - 24);
        double y = Math.Clamp(Y + dy, -Height + 24, canvasHeight - 24);
        static double Snap(double position, double size, double canvas, double tolerance)
        {
            double center = (canvas - size) / 2, end = canvas - size;
            double nearest = Math.Abs(center - position) < Math.Abs(position) ? center : 0;
            if (Math.Abs(end - position) < Math.Abs(nearest - position)) nearest = end;
            return Math.Abs(nearest - position) <= tolerance ? nearest : position;
        }
        if (snap > 0) { x = Snap(x, Width, canvasWidth, snap); y = Snap(y, Height, canvasHeight, snap); }
        return this with { X = x, Y = y };
    }
    internal LayerRectangle Resize(double dx, double dy, int corner, bool preserveAspect, int canvasWidth, int canvasHeight, double snap = 0)
    {
        bool left = (corner & 1) != 0, top = (corner & 2) != 0;
        double width = Math.Clamp(Width + dx * (left ? -1 : 1), 24, canvasWidth * 2);
        double height = Math.Clamp(Height + dy * (top ? -1 : 1), 24, canvasHeight * 2);
        if (preserveAspect)
        {
            double scale = Math.Abs(width / Width - 1) >= Math.Abs(height / Height - 1) ? width / Width : height / Height;
            scale = Math.Clamp(scale, Math.Max(24 / Width, 24 / Height), Math.Min(canvasWidth * 2 / Width, canvasHeight * 2 / Height));
            width = Width * scale; height = Height * scale;
        }
        if (snap > 0)
        {
            double anchorX = left ? X + Width : X, anchorY = top ? Y + Height : Y;
            static double? EdgeTarget(double moving, double canvas, double tolerance)
            {
                double target = Math.Abs(moving) <= Math.Abs(moving - canvas) ? 0 : canvas;
                return Math.Abs(moving - target) <= tolerance ? target : null;
            }
            double? targetX = EdgeTarget(left ? anchorX - width : anchorX + width, canvasWidth, snap);
            double? targetY = EdgeTarget(top ? anchorY - height : anchorY + height, canvasHeight, snap);
            double? targetWidth = targetX is double edgeX ? left ? anchorX - edgeX : edgeX - anchorX : null;
            double? targetHeight = targetY is double edgeY ? top ? anchorY - edgeY : edgeY - anchorY : null;
            if (preserveAspect)
            {
                double scale = width / Width, best = scale, distance = double.PositiveInfinity;
                double minimum = Math.Max(24 / Width, 24 / Height), maximum = Math.Min(canvasWidth * 2 / Width, canvasHeight * 2 / Height);
                void Consider(double candidate)
                {
                    double difference = Math.Abs(candidate - scale);
                    if (candidate >= minimum && candidate <= maximum && difference < distance)
                    { best = candidate; distance = difference; }
                }
                // Snap one scale, never the axes independently: the opposite
                // corner and the source's aspect ratio remain unchanged.
                if (targetWidth is double w) Consider(w / Width);
                if (targetHeight is double h) Consider(h / Height);
                width = Width * best; height = Height * best;
            }
            else
            {
                if (targetWidth is double w && w >= 24 && w <= canvasWidth * 2) width = w;
                if (targetHeight is double h && h >= 24 && h <= canvasHeight * 2) height = h;
            }
        }
        return new(left ? X + Width - width : X, top ? Y + Height - height : Y, width, height);
    }
}
