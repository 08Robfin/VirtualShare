using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace SharePrototype;

internal static class SelfTest
{
    internal static int Run()
    {
        var passed = new List<string>();
        string directory = Path.Combine(AppContext.BaseDirectory, "checks"); Directory.CreateDirectory(directory);
        try
        {
            void Assert(bool ok, string name) { if (!ok) throw new Exception(name); passed.Add(name); }
            Assert(Marshal.SizeOf<Native.Mode>() == 220, "Win32 DEVMODE layout is 220 bytes");
            var defaults = new StudioSettings();
            var label = TextOverlay.Create("Test", defaults.Scenes[0]);
            Assert(label.Visible && !label.Locked && label.TextOutline, "Text is visible and movable by default");
            int smallFont = TextOverlay.FontPixels(label);
            label.Width *= 4; label.Height *= 4;
            Assert(TextOverlay.FontPixels(label) >= smallFont * 3, "Expanding a label increases its native font resolution");
            Assert(TextOverlay.NormalizeColor(" f0A ") == "#FF00AA" && TextOverlay.NormalizeColor("#abcdzz") == "", "Color entry supports short hex and rejects invalid input");
            Assert(defaults.Theme == "Dark" && defaults.Fps == 60 && defaults.CaptureCursor, "Studio defaults use dark mode, 60 FPS and a visible cursor");
            var saved = new StudioSettings { Theme = "Light", Accent = "#50C8B2", Scenes = [new StudioScene { Name = "Demo", Layers = [new SceneLayer { Kind = LayerKind.Text, Text = "Hello", X = 140, Y = 80, Width = 700, Height = 120 }] }] };
            var restored = JsonSerializer.Deserialize<StudioSettings>(JsonSerializer.Serialize(saved))!;
            Assert(restored.Theme == "Light" && restored.Scenes[0].Layers[0].Text == "Hello" && restored.Scenes[0].Layers[0].X == 140, "Scene layers and appearance survive a JSON round trip");
            var viewport = CanvasViewport.Fit(960, 600, 1920, 1080);
            var center = viewport.ToCanvas(480, 300);
            Assert(center == (960d, 540d) && !viewport.Contains(480, 10), "Letterboxed preview maps native mouse pixels to scene coordinates and excludes its bars");
            viewport = CanvasViewport.Fit(1500, 900, 3840, 1080);
            center = viewport.ToCanvas(viewport.Left + viewport.Width / 2, viewport.Top + viewport.Height / 2);
            Assert(center == (1920d, 540d), "Ultrawide canvas maps correctly at a larger preview pixel size");
            var rectangle = new LayerRectangle(100, 100, 640, 360);
            Assert(rectangle.Corner(100, 100, 10) == 3 && rectangle.Corner(740, 100, 10) == 2 && rectangle.Corner(100, 460, 10) == 1 && rectangle.Corner(740, 460, 10) == 0, "All four resize corners have distinct anchors");
            var resized = rectangle.Resize(-120, -60, 3, false, 1920, 1080);
            Assert(resized.X + resized.Width == 740 && resized.Y + resized.Height == 460, "Top-left resize keeps the opposite corner stationary");
            resized = rectangle.Resize(0, 180, 0, true, 1920, 1080);
            Assert(Math.Abs(resized.Width / resized.Height - 640d / 360) < .0001 && resized.Height == 540, "Aspect-preserving resize follows a vertical gesture");
            var resizeOrigin = new LayerRectangle(0, 0, 640, 360);
            resized = resizeOrigin.Resize(1276, 718, 0, true, 1920, 1080, 8);
            Assert(resized == new LayerRectangle(0, 0, 1920, 1080), "Aspect-preserving resizing snaps exactly to the canvas edges");
            resized = new LayerRectangle(320, 180, 640, 360).Resize(-318, -177, 3, true, 1920, 1080, 8);
            Assert(resized == new LayerRectangle(0, 0, 960, 540), "Top-left snapping keeps the opposite resize anchor fixed");
            resized = resizeOrigin.Resize(1276, 718, 0, true, 1920, 1080, 0);
            Assert(resized.Width < 1920 && resized.Height < 1080 && Math.Abs(resized.Width / resized.Height - 16d / 9) < .0001, "Disabling resize snapping still preserves the aspect ratio");
            resized = rectangle.Resize(1176, 616, 0, false, 1920, 1080, 8);
            Assert(resized.X + resized.Width == 1920 && resized.Y + resized.Height == 1080, "Free resizing snaps each moving edge independently");
            resized = resizeOrigin.Resize(1200, 600, 0, true, 1920, 1080, 8);
            Assert(resized.Width == 1840 && resized.Height == 1035, "Resizing does not snap to distant canvas edges");
            Assert(rectangle.Move(-95, 0, 1920, 1080, 8).X == 0 && rectangle.Move(-95, 0, 1920, 1080, 0).X == 5, "Alt can disable canvas edge snapping");
            Assert(rectangle.Move(-200, 0, 1920, 1080, 0).X == -100, "Sources can be positioned partly outside the canvas");
            Assert(rectangle.Move(-10000, 0, 1920, 1080, 0).X + rectangle.Width == 24, "An off-canvas move leaves a recoverable source edge");
            Assert(CanvasLayout.FromRatio(32, 9) == new Size(3840, 1080), "Two-screen canvas preserves full-HD source size");
            var first = new SceneLayer { Device = "DISPLAY3", Width = 3840, Height = 1080 };
            var second = new SceneLayer { Device = "DISPLAY1", Width = 1920, Height = 1080, X = 1916.63 };
            var overlay = new SceneLayer { Kind = LayerKind.Text, X = 99, Y = 64 };
            var pair = new StudioScene { Width = 3840, Layers = [second, first, overlay] };
            Native.Display[] screens = [new("display3", "GPU", new Rectangle(-1920, 0, 1920, 1080), false),
                new("DISPLAY1", "GPU", new Rectangle(0, 0, 2560, 1440), true)];
            Assert(CanvasLayout.RepairDisplays(pair, screens) && LayerRectangle.From(first) == new LayerRectangle(0, 0, 1920, 1080),
                "Repair a saved two-screen box around a single display");
            Assert(!LayerRectangle.From(first).Contains(2500, 450) && LayerRectangle.From(second).Contains(2500, 450),
                "The second monitor is clickable behind a repaired top layer");
            Assert(!CanvasLayout.RepairDisplays(pair, screens) && second.X == 1916.63, "Repair preserves placement and is idempotent");
            var canvas = new LayerRectangle(0, 0, 3840, 1080);
            Assert(canvas.Contain(1920, 1080, true) == new LayerRectangle(960, 0, 1920, 1080), "Fit centers one monitor without padding its selection");
            Assert(canvas.Contain(1080, 1920).Width == 607.5 && canvas.Contain(0, 0) == canvas, "Portrait and pending captures retain valid bounds");
            CanvasLayout.ArrangeDisplays(pair);
            Assert(first.X == 0 && second.X == first.Width && second.X + second.Width == pair.Width && overlay.X == 99 && pair.Layers[0] == second,
                "Arrange closes gaps while retaining overlays and stacking order");
            second.Locked = true; second.X = 1500;
            CanvasLayout.ArrangeDisplays(pair);
            Assert(second.X == 1500 && !CanvasLayout.CanArrange(pair), "Locked displays block automatic arrangement");
            Assert(CanvasViewport.Fit(1111, 333, 3840, 1080).Width == 1111, "Fractional viewport scales retain the final column");
            var portrait = CanvasLayout.FromRatio(9, 16);
            Assert(portrait.Width * 16 == portrait.Height * 9 && portrait.Height <= 1080 && portrait.Width % 4 == 0 && portrait.Height % 2 == 0, "Portrait canvas retains its exact ratio with GPU-aligned dimensions");
            var reduced = new StudioScene { Width = 5760, Layers = [new SceneLayer { X = 1200, Width = 1920, Height = 1080 }, new SceneLayer { X = 3120, Width = 1920, Height = 1080 }] };
            CanvasLayout.Resize(reduced, CanvasLayout.FromRatio(32, 9));
            Assert(reduced.Width == 3840 && reduced.Layers[0].X == 0 && reduced.Layers[1].X == 1920 && reduced.Layers.All(layer => layer.Width == 1920) && !reduced.AutoSizeCanvas, "Changing a three-screen canvas to two reframes both sources without cropping or downscaling");
            var removal = new StudioScene { Width = 5760, Layers = [new SceneLayer { X = 1920, Width = 1920, Height = 1080 }, new SceneLayer { X = 3840, Width = 1920, Height = 1080 }] };
            CanvasLayout.FitToSources(removal);
            Assert(removal.Width == 3840 && removal.Layers[0].X == 0 && removal.AutoSizeCanvas, "Automatic canvas shrinks after removing a display and clears its unused offset");
            bool invalidRatio = false;
            try { CanvasLayout.ParseRatio("32:0"); } catch (ArgumentException) { invalidRatio = true; }
            Assert(invalidRatio, "Invalid custom ratios are rejected");
            Assert(ControlsForm.AutomaticResolution([new Size(1920, 1080), new Size(1920, 1080)]) == new Size(3840, 1080), "Resolution is chosen automatically for two full-HD monitors");
            Assert(ControlsForm.AutomaticResolution([new Size(2560, 1440)]) == new Size(1920, 1080), "Automatic output scales a 1440p source to 1080 pixels high");
            Assert(Native.IsVirtualAdapter(new Native.Device { DeviceID = @"Root\MttVDD", DeviceString = "Virtual Display Driver" }), "Prototype driver is identified by its hardware ID");
            Assert(!Native.IsVirtualAdapter(new Native.Device { DeviceID = @"Root\Parsec\VDA", DeviceString = "Virtual Display Adapter" }), "Parsec virtual output slots are excluded");
            Assert(!Native.IsVirtualAdapter(new Native.Device { DeviceID = "usbmmidd", DeviceString = "Virtual Display" }), "Other virtual-display drivers are excluded");
            var layout = OutputForm.ComputeLayout([new Size(1920, 1080), new Size(1920, 1080)], new Size(3840, 1080));
            Assert(layout.SequenceEqual([new Rectangle(0, 0, 1920, 1080), new Rectangle(1920, 0, 1920, 1080)]), "Two 1080p displays map 1:1 into 3840x1080");
            layout = OutputForm.ComputeLayout([new Size(1920, 1080), new Size(1920, 1080)], new Size(1920, 1080));
            Assert(layout.SequenceEqual([new Rectangle(0, 270, 960, 540), new Rectangle(960, 270, 960, 540)]), "1920x1080 output preserves aspect ratio when scaling");
            layout = OutputForm.ComputeLayout([new Size(2560, 1440), new Size(1080, 1920)], new Size(3840, 1080));
            Assert(layout.All(r => r.X >= 0 && r.Y >= 0 && r.Right <= 3840 && r.Bottom <= 1080), "Mixed orientations fit without cropping");
            var safe = Native.ClosestPhysical(new Native.Point { x = 4200, y = 200 }, [new Rectangle(-1920, 0, 1920, 1080), new Rectangle(0, 0, 1920, 1080)]);
            Assert(safe.x == 1919 && safe.y == 200, "Cursor is returned to the closest real display edge");
            safe = Native.ClosestPhysical(new Native.Point { x = -2300, y = -200 }, [new Rectangle(-1920, 0, 1920, 1080)]);
            Assert(safe.x == -1920 && safe.y == 0, "Cursor guard supports negative desktop coordinates");
            var placement = Native.CornerPlacement([new Rectangle(-1920, 0, 1920, 1080), new Rectangle(0, 0, 1920, 1080), new Rectangle(1920, 0, 1920, 1080)], new Size(3840, 1080));
            Assert(placement == new Rectangle(3840, -1080, 3840, 1080), "Virtual display uses the user's upper-right corner placement");
            using var bitmap = new Bitmap(3840, 1080);
            using (var g = Graphics.FromImage(bitmap)) OutputForm.DrawPattern(g, bitmap.Width, bitmap.Height);
            Assert(bitmap.GetPixel(0, 0).G > 100, "Test-pattern border reaches the original output edge");
            bitmap.Save(Path.Combine(directory, "resolution-pattern.png"), ImageFormat.Png);
            File.WriteAllText(Path.Combine(directory, "self-test.json"), JsonSerializer.Serialize(new { Passed = passed, Success = true }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception e)
        {
            File.WriteAllText(Path.Combine(directory, "self-test.json"), JsonSerializer.Serialize(new { Passed = passed, Success = false, Error = e.ToString() }, new JsonSerializerOptions { WriteIndented = true }));
            return 1;
        }
    }
}
