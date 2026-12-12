using System.Text.Json;

namespace SharePrototype;

internal enum LayerKind { Display, Window, Camera, Text, Image }
internal sealed class SceneLayer
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Source";
    public LayerKind Kind { get; set; }
    public string Device { get; set; } = "";
    public string Text { get; set; } = "Hello, everyone";
    public string Color { get; set; } = "#FFFFFF";
    public bool TextOutline { get; set; } = true;
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 640;
    public double Height { get; set; } = 360;
    public bool Visible { get; set; } = true;
    public bool Locked { get; set; }
    public string Caption => $"{(Visible ? "●" : "○")}  {Name}{(Locked ? "   · locked" : "")}";
    public string Detail => Kind switch { LayerKind.Display => "DISPLAY", LayerKind.Window => "WINDOW", LayerKind.Camera => "CAMERA", LayerKind.Text => "TEXT", _ => "IMAGE" };
}
internal sealed class StudioScene
{
    public string Name { get; set; } = "My scene";
    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1080;
    public bool AutoSizeCanvas { get; set; } = true;
    public List<SceneLayer> Layers { get; set; } = [];
}
internal sealed class StudioSettings
{
    public string Theme { get; set; } = "Dark";
    public string Accent { get; set; } = "#68ACFF";
    public int Fps { get; set; } = 60;
    public bool CloseToTray { get; set; } = true;
    public bool CaptureCursor { get; set; } = true;
    public bool OnboardingComplete { get; set; }
    public string? EnginePath { get; set; }
    public List<StudioScene> Scenes { get; set; } = [new()];
    public int SelectedScene { get; set; }
}
internal static class StudioStorage
{
    internal static string Root => Environment.GetEnvironmentVariable("VIRTUAL_SHARE_DATA_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VirtualShare");
    internal static string FilePath => Path.Combine(Root, "settings.json");
    internal static StudioSettings Load()
    {
        try
        {
            var value = JsonSerializer.Deserialize<StudioSettings>(File.ReadAllText(FilePath)) ?? new();
            value.Scenes ??= [];
            value.Scenes.RemoveAll(scene => scene is null);
            if (value.Scenes.Count == 0) value.Scenes.Add(new());
            foreach (var scene in value.Scenes)
            {
                scene.Name = string.IsNullOrWhiteSpace(scene.Name) ? "My scene" : scene.Name;
                scene.Width = (Math.Clamp(scene.Width, 256, 7680) + 3) / 4 * 4;
                scene.Height = Math.Clamp(scene.Height, 256, 1080) / 2 * 2;
                scene.Layers ??= [];
                scene.Layers.RemoveAll(layer => layer is null);
                var layerIds = new HashSet<string>();
                foreach (var layer in scene.Layers)
                {
                    if (string.IsNullOrWhiteSpace(layer.Id) || !layerIds.Add(layer.Id)) { layer.Id = Guid.NewGuid().ToString("N"); layerIds.Add(layer.Id); }
                    layer.Name ??= "Source"; layer.Device ??= ""; layer.Text ??= ""; layer.Color ??= "#FFFFFF";
                    layer.Width = double.IsFinite(layer.Width) ? Math.Clamp(layer.Width, 24, scene.Width * 2) : 640;
                    layer.Height = double.IsFinite(layer.Height) ? Math.Clamp(layer.Height, 24, scene.Height * 2) : 360;
                    layer.X = double.IsFinite(layer.X) ? Math.Clamp(layer.X, -layer.Width + 24, scene.Width - 24) : 0;
                    layer.Y = double.IsFinite(layer.Y) ? Math.Clamp(layer.Y, -layer.Height + 24, scene.Height - 24) : 0;
                }
            }
            value.SelectedScene = Math.Clamp(value.SelectedScene, 0, value.Scenes.Count - 1);
            value.Fps = value.Fps == 30 ? 30 : 60;
            return value;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }
    internal static void Save(StudioSettings value)
    {
        Directory.CreateDirectory(Root);
        string temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, FilePath, true);
    }
}
