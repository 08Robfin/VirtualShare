using System.Runtime.InteropServices;

namespace SharePrototype;

internal sealed partial class ObsGpuEngine
{
    string engineRoot = "";
    bool captureMouse = true, primaryIsPreview;
    bool previewEnabled = true, sourceAttached = true;
    readonly HashSet<string> loadedModules = [];
    readonly record struct LayerContent(LayerKind Kind, string Device, string Text, string Color, bool Outline, int FontPixels);
    sealed class LayerBinding(IntPtr source, IntPtr item, LayerContent content)
    {
        internal readonly IntPtr Source = source, Item = item;
        internal LayerContent Content = content;
        internal (double Width, double Height) RasterSize;
        internal LayerRectangle? Transform;
        internal bool? Visible;
        internal bool ContentDirty;
    }
    readonly Dictionary<string, LayerBinding> layers = [];
    readonly List<IntPtr> auxiliaryDisplays = [];
    sealed record Selection(double X, double Y, double Width, double Height);
    Selection? selection;
    internal sealed record SourceOption(string Name, string Value) { public override string ToString() => Name; }

    void LoadModule(string name)
    {
        if (loadedModules.Contains(name)) return;
        string path = Path.Combine(engineRoot, "obs-plugins", "64bit", name + ".dll");
        int result = obs_open_module(out var module, path, Path.Combine(engineRoot, "data", "obs-plugins", name));
        if (result != 0 || module == IntPtr.Zero || !obs_init_module(module)) throw new InvalidOperationException($"Could not load {name}. Check the bundled capture libraries (code {result}).");
        loadedModules.Add(name);
    }

    internal IReadOnlyList<SourceOption> GetOptions(LayerKind kind)
    {
        string sourceId, property;
        if (kind == LayerKind.Camera) { LoadModule("win-dshow"); sourceId = "dshow_input"; property = "video_device_id"; }
        else { LoadModule("win-capture"); sourceId = "window_capture"; property = "window"; }
        var result = new List<SourceOption>();
        IntPtr properties = obs_get_source_properties(sourceId);
        if (properties == IntPtr.Zero) return result;
        try
        {
            IntPtr list = obs_properties_get(properties, property);
            if (list == IntPtr.Zero) return result;
            ulong count = obs_property_list_item_count(list).ToUInt64();
            for (ulong i = 0; i < count; i++)
            {
                string name = Marshal.PtrToStringUTF8(obs_property_list_item_name(list, (UIntPtr)i)) ?? "";
                string value = Marshal.PtrToStringUTF8(obs_property_list_item_string(list, (UIntPtr)i)) ?? "";
                if (!string.IsNullOrWhiteSpace(value)) result.Add(new(name, value));
            }
        }
        finally { obs_properties_destroy(properties); }
        return result;
    }

    static LayerContent ContentKey(SceneLayer layer, int fontPixels) => new(layer.Kind, layer.Device, layer.Text, layer.Color, layer.TextOutline, fontPixels);
    void FillSettings(IntPtr settings, SceneLayer layer, int fontPixels)
    {
        switch (layer.Kind)
        {
            case LayerKind.Display:
                obs_data_set_string(settings, "monitor_id", layer.Device);
                obs_data_set_int(settings, "method", 1);
                obs_data_set_bool(settings, "capture_cursor", captureMouse);
                obs_data_set_bool(settings, "force_sdr", true);
                break;
            case LayerKind.Window:
                obs_data_set_string(settings, "window", layer.Device);
                obs_data_set_bool(settings, "cursor", captureMouse);
                obs_data_set_bool(settings, "client_area", true);
                break;
            case LayerKind.Camera:
                obs_data_set_string(settings, "video_device_id", layer.Device);
                break;
            case LayerKind.Image:
                obs_data_set_string(settings, "file", layer.Device);
                obs_data_set_bool(settings, "unload", false);
                break;
            case LayerKind.Text:
                obs_data_set_string(settings, "text", layer.Text);
                IntPtr font = obs_data_create();
                try { obs_data_set_string(font, "face", "Segoe UI"); obs_data_set_int(font, "size", fontPixels); obs_data_set_int(font, "flags", 1); obs_data_set_obj(settings, "font", font); }
                finally { obs_data_release(font); }
                string hex = layer.Color.TrimStart('#');
                if (hex.Length != 6 || !uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out uint rgb)) rgb = 0xFFFFFF;
                uint bgr = ((rgb & 0xFF) << 16) | (rgb & 0xFF00) | ((rgb >> 16) & 0xFF);
                obs_data_set_int(settings, "color", bgr);
                obs_data_set_int(settings, "opacity", 100);
                obs_data_set_bool(settings, "antialiasing", true);
                obs_data_set_bool(settings, "outline", layer.TextOutline);
                obs_data_set_int(settings, "outline_size", Math.Max(1, fontPixels / 30));
                double brightness = .299 * (rgb >> 16) + .587 * ((rgb >> 8) & 255) + .114 * (rgb & 255);
                obs_data_set_int(settings, "outline_color", brightness > 135 ? 0 : 0xFFFFFF);
                obs_data_set_int(settings, "outline_opacity", 90);
                break;
        }
    }

    void AddLayer(SceneLayer layer)
    {
        string id = layer.Kind switch
        {
            LayerKind.Display => "monitor_capture", LayerKind.Window => "window_capture",
            LayerKind.Camera => "dshow_input", LayerKind.Text => "text_gdiplus", _ => "image_source"
        };
        LoadModule(layer.Kind switch { LayerKind.Camera => "win-dshow", LayerKind.Text => "obs-text", LayerKind.Image => "image-source", _ => "win-capture" });
        IntPtr settings = obs_data_create(), source = IntPtr.Zero;
        try
        {
            int fontPixels = layer.Kind == LayerKind.Text ? TextOverlay.FontPixels(layer) : 0;
            FillSettings(settings, layer, fontPixels);
            source = obs_source_create_private(id, layer.Name, settings);
            if (source == IntPtr.Zero) throw new InvalidOperationException($"Could not open {layer.Name}. Check that the source is available.");
            IntPtr item = obs_scene_add(scene, source);
            if (item == IntPtr.Zero) throw new InvalidOperationException("Could not add the source to the scene.");
            layers[layer.Id] = new(source, item, ContentKey(layer, fontPixels)) { RasterSize = (layer.Width, layer.Height) };
            UpdateLayer(layer);
        }
        finally { if (source != IntPtr.Zero) obs_source_release(source); obs_data_release(settings); }
    }

    internal void UpdateLayer(SceneLayer layer, bool interactive = false)
    {
        if (!layers.TryGetValue(layer.Id, out var binding)) throw new InvalidOperationException("This source is not connected to the preview. Reopen the scene and try again.");
        var transform = LayerRectangle.From(layer);
        if (binding.Transform != transform)
        {
            var position = new Vec2 { x = (float)layer.X, y = (float)layer.Y };
            var bounds = new Vec2 { x = (float)Math.Max(1, layer.Width), y = (float)Math.Max(1, layer.Height) };
            // Commit one coherent transform, rather than rebuilding it after
            // each setter. The API takes absolute pixels even in relative mode.
            obs_sceneitem_defer_update_begin(binding.Item);
            try
            {
                obs_sceneitem_set_alignment(binding.Item, 1 | 4);
                obs_sceneitem_set_bounds_alignment(binding.Item, 1 | 4);
                obs_sceneitem_set_bounds_type(binding.Item, 2); // OBS_BOUNDS_SCALE_INNER
                obs_sceneitem_set_bounds(binding.Item, ref bounds);
                obs_sceneitem_set_pos(binding.Item, ref position);
            }
            finally { obs_sceneitem_defer_update_end(binding.Item); }
            // Read the native state back: a changed inspector alone does not
            // prove that an item actually received its new position and bounds.
            obs_sceneitem_get_pos(binding.Item, out var actualPosition);
            obs_sceneitem_get_bounds(binding.Item, out var actualBounds);
            if (!Near(actualPosition.x, position.x) || !Near(actualPosition.y, position.y) ||
                !Near(actualBounds.x, bounds.x) || !Near(actualBounds.y, bounds.y))
                throw new InvalidOperationException("The capture engine did not accept the source position or size.");
            binding.Transform = transform;
        }
        if (binding.Visible != layer.Visible) { obs_sceneitem_set_visible(binding.Item, layer.Visible); binding.Visible = layer.Visible; }
        int fontPixels = binding.Content.FontPixels;
        if (layer.Kind == LayerKind.Text && !interactive &&
            (binding.Content.Text != layer.Text || binding.RasterSize != (layer.Width, layer.Height)))
        {
            fontPixels = TextOverlay.FontPixels(layer);
            binding.RasterSize = (layer.Width, layer.Height);
        }
        LayerContent key = ContentKey(layer, fontPixels);
        if (key != binding.Content || binding.ContentDirty)
        {
            IntPtr settings = obs_data_create();
            try { FillSettings(settings, layer, fontPixels); obs_source_update(binding.Source, settings); }
            finally { obs_data_release(settings); }
            binding.Content = key;
            binding.ContentDirty = false;
        }
    }

    static bool Near(float actual, float expected) => float.IsFinite(actual) && Math.Abs(actual - expected) <= .51f;

    internal void Reconfigure(StudioScene document, int fps, bool captureCursor)
    {
        // Retain the D3D11 device, swap chains and capture sources. Shutting down
        // and restarting libobs can leave desktop-duplication state tied to the
        // old device even while the new scene continues presenting black frames.
        obs_display_set_enabled(display, false);
        foreach (var output in auxiliaryDisplays) obs_display_set_enabled(output, false);
        var previousSize = new Size((int)width, (int)height);
        int previousFps = targetFps;
        try
        {
            if (previousSize != new Size(document.Width, document.Height) || fps != targetFps)
            {
                try { ConfigureVideo(new Size(document.Width, document.Height), fps); }
                catch { ConfigureVideo(previousSize, previousFps); throw; }
                foreach (var binding in layers.Values) binding.Transform = null;
            }
            if (captureMouse != captureCursor)
            {
                captureMouse = captureCursor;
                foreach (var binding in layers.Values) binding.ContentDirty = true;
            }
            SyncScene(document);
            bool active = previewEnabled || auxiliaryDisplays.Count > 0;
            obs_set_output_source(0, active ? obs_scene_get_source(scene) : IntPtr.Zero);
            sourceAttached = active;
            Program.Log($"Canvas reconfigured without restarting capture: {width}x{height}, {fps}fps");
        }
        finally
        {
            obs_display_set_enabled(display, previewEnabled);
            foreach (var output in auxiliaryDisplays) obs_display_set_enabled(output, true);
        }
    }

    internal void SyncScene(StudioScene document)
    {
        var retained = document.Layers.Select(layer => layer.Id).ToHashSet();
        foreach (string id in layers.Keys.Where(id => !retained.Contains(id)).ToArray())
        { var binding = layers[id]; layers.Remove(id); obs_sceneitem_remove(binding.Item); }
        for (int index = 0; index < document.Layers.Count; index++)
        {
            var layer = document.Layers[index];
            // An undo can replace a layer's source type while retaining its ID.
            if (layers.TryGetValue(layer.Id, out var existing) && existing.Content.Kind != layer.Kind)
            { layers.Remove(layer.Id); obs_sceneitem_remove(existing.Item); }
            if (!layers.ContainsKey(layer.Id)) AddLayer(layer); else UpdateLayer(layer);
            obs_sceneitem_set_order_position(layers[layer.Id].Item, index);
        }
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern uint obs_source_get_width(IntPtr source);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern uint obs_source_get_height(IntPtr source);
    internal uint TextTextureWidth(SceneLayer layer) => obs_source_get_width(layers[layer.Id].Source);

    internal LayerRectangle ContentBounds(SceneLayer layer)
    {
        var box = LayerRectangle.From(layer);
        // Display geometry is known before the first frame. Other sources
        // can start at 0x0 or change shape while the editor is open.
        if (layer.Kind == LayerKind.Display || !layers.TryGetValue(layer.Id, out var binding)) return box;
        return box.Contain(obs_source_get_width(binding.Source), obs_source_get_height(binding.Source));
    }
    internal void SelectLayer(SceneLayer? layer)
    {
        if (layer is null || !layer.Visible) { Volatile.Write(ref selection, null); return; }
        var box = ContentBounds(layer);
        Volatile.Write(ref selection, new Selection(box.X, box.Y, box.Width, box.Height));
    }
    internal void ResizePreview(Size size) { if (display != IntPtr.Zero && size.Width > 0 && size.Height > 0) obs_display_resize(display, (uint)size.Width, (uint)size.Height); }
    internal void EnablePreview(bool enabled)
    {
        if (previewEnabled != enabled && display != IntPtr.Zero)
        {
            obs_display_set_enabled(display, enabled);
            if (!enabled) { obs_enter_graphics(); obs_leave_graphics(); }
        }
        previewEnabled = enabled;
        RefreshActivity();
    }
    void RefreshActivity()
    {
        bool active = previewEnabled || auxiliaryDisplays.Count > 0;
        if (!started || active == sourceAttached) return;
        obs_set_output_source(0, active ? obs_scene_get_source(scene) : IntPtr.Zero);
        sourceAttached = active;
    }
    internal IntPtr AttachOutput(IntPtr hwnd, Size size)
    {
        var data = new DisplayInfo { hwnd = hwnd, width = (uint)size.Width, height = (uint)size.Height, backbuffers = 2, format = 5 };
        IntPtr output = obs_display_create(ref data, 0xFF000000);
        if (output == IntPtr.Zero) throw new InvalidOperationException("Could not create the virtual-screen output.");
        obs_display_add_draw_callback(output, draw, IntPtr.Zero);
        obs_display_set_enabled(output, true);
        auxiliaryDisplays.Add(output);
        RefreshActivity();
        return output;
    }
    internal void DetachOutput(IntPtr output)
    {
        if (!auxiliaryDisplays.Remove(output)) return;
        obs_display_set_enabled(output, false);
        obs_display_remove_draw_callback(output, draw, IntPtr.Zero);
        // Wait for the current presentation to finish before releasing its HWND.
        obs_enter_graphics();
        obs_leave_graphics();
        obs_display_destroy(output);
        RefreshActivity();
    }
    void DestroyAuxiliaryDisplays() { foreach (var item in auxiliaryDisplays.ToArray()) DetachOutput(item); }

    void DrawSelection(float scale)
    {
        var box = Volatile.Read(ref selection);
        if (box is null) return;
        IntPtr effect = obs_get_base_effect(3); // OBS_EFFECT_SOLID
        if (effect == IntPtr.Zero) return;
        var color = new Vec4 { x = 1, y = 1, z = 1, w = 1 };
        gs_effect_set_vec4(gs_effect_get_param_by_name(effect, "color"), ref color);
        float x = (float)box.X, y = (float)box.Y, right = (float)(box.X + box.Width), bottom = (float)(box.Y + box.Height);
        while (gs_effect_loop(effect, "Solid"))
        {
            gs_render_start(true);
            gs_vertex2f(x, y); gs_vertex2f(right, y); gs_vertex2f(right, bottom); gs_vertex2f(x, bottom); gs_vertex2f(x, y);
            gs_render_stop(2); // GS_LINESTRIP
            float handle = 7 / Math.Max(.05f, scale);
            DrawHandle(x, y, handle); DrawHandle(right, y, handle);
            DrawHandle(right, bottom, handle); DrawHandle(x, bottom, handle);
        }
    }
    static void DrawHandle(float x, float y, float radius)
    {
        gs_render_start(true);
        gs_vertex2f(x - radius, y - radius); gs_vertex2f(x + radius, y - radius);
        gs_vertex2f(x - radius, y + radius); gs_vertex2f(x + radius, y + radius);
        gs_render_stop(4);
    }

    [StructLayout(LayoutKind.Sequential)] struct Vec4 { public float x, y, z, w; }
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr obs_get_source_properties([MarshalAs(UnmanagedType.LPUTF8Str)] string id);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr obs_properties_get(IntPtr properties, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_properties_destroy(IntPtr properties);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern UIntPtr obs_property_list_item_count(IntPtr list);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr obs_property_list_item_name(IntPtr list, UIntPtr index);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr obs_property_list_item_string(IntPtr list, UIntPtr index);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_data_set_obj(IntPtr data, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, IntPtr value);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_source_update(IntPtr source, IntPtr settings);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_sceneitem_remove(IntPtr item);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_sceneitem_set_order_position(IntPtr item, int position);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_sceneitem_defer_update_begin(IntPtr item);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_sceneitem_defer_update_end(IntPtr item);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_sceneitem_get_pos(IntPtr item, out Vec2 position);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_sceneitem_get_bounds(IntPtr item, out Vec2 bounds);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_sceneitem_set_bounds_type(IntPtr item, int type);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_sceneitem_set_bounds_alignment(IntPtr item, uint alignment);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_sceneitem_set_bounds(IntPtr item, ref Vec2 bounds);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] static extern bool obs_sceneitem_set_visible(IntPtr item, [MarshalAs(UnmanagedType.I1)] bool visible);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_display_resize(IntPtr display, uint width, uint height);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr obs_get_base_effect(int effect);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr gs_effect_get_param_by_name(IntPtr effect, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void gs_effect_set_vec4(IntPtr parameter, ref Vec4 value);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] static extern bool gs_effect_loop(IntPtr effect, [MarshalAs(UnmanagedType.LPUTF8Str)] string technique);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void gs_render_start([MarshalAs(UnmanagedType.I1)] bool immediate);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void gs_vertex2f(float x, float y);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void gs_render_stop(int mode);
}
