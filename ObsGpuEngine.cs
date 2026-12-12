using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace SharePrototype;

// Uses libobs as a rendering library inside this process, never obs64.exe.
// This replaces GDI screen readback and CPU bitmap composition. The only module
// loaded is win-capture; no browser, recording, encoding, or audio modules.
// The first GPU version uses the existing OBS installation's signed libraries.
internal sealed partial class ObsGpuEngine : IDisposable
{
    const string Library = "prototype-libobs";
    static IntPtr libraryHandle;
    static readonly List<IntPtr> searchDirectories = [];
    static readonly object logLock = new();
    static readonly LogCallback logger = WriteEngineLog;
    IntPtr scene, display;
    bool started, disposed;
    readonly DrawCallback draw;
    readonly Stopwatch elapsed = new();
    uint width, height;
    int targetFps;
    int frameCount;
    internal int FrameCount => Volatile.Read(ref frameCount);
    // A preview and output may both present during one video tick. Use the
    // engine's video clock so the UI never reports their combined rate as FPS.
    internal double ActualFps => started && !disposed ? obs_get_active_fps() : 0;
    internal double RenderMilliseconds => started && !disposed ? obs_get_average_frame_time_ns() / 1_000_000d : 0;
    internal uint MissedFrames => started && !disposed ? obs_get_lagged_frames() : 0;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void DrawCallback(IntPtr parameter, uint cx, uint cy);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void LogCallback(int level, IntPtr format, IntPtr arguments, IntPtr parameter);
    [StructLayout(LayoutKind.Sequential)] struct VideoInfo
    {
        public IntPtr graphicsModule;
        public uint fpsNum, fpsDen, baseWidth, baseHeight, outputWidth, outputHeight;
        public int outputFormat;
        public uint adapter;
        [MarshalAs(UnmanagedType.I1)] public bool gpuConversion;
        public int colorspace, range, scaleType;
    }
    [StructLayout(LayoutKind.Sequential)] struct DisplayInfo
    {
        public IntPtr hwnd;
        public uint width, height, backbuffers;
        public int format, depthFormat;
        public uint adapter;
    }
    [StructLayout(LayoutKind.Sequential)] struct Vec2 { public float x, y; }

    internal ObsGpuEngine(IntPtr hwnd, Size size, Native.Display[] monitors, Rectangle[] layout, int fps, StudioScene? document = null, bool captureCursor = true)
    {
        width = (uint)size.Width; height = (uint)size.Height;
        draw = Draw;
        try
        {
            string root = LoadLibraries();
            base_set_log_handler(logger, IntPtr.Zero);
            string cache = Path.Combine(StudioStorage.Root, "engine-cache");
            Directory.CreateDirectory(cache);
            if (!obs_startup("en-US", cache, IntPtr.Zero)) throw new InvalidOperationException("Could not initialize the GPU capture engine.");
            started = true;
            // libobs check_path concatenates the filename directly: this path
            // must have a trailing separator, unlike an ordinary Directory path.
            obs_add_data_path(Path.Combine(root, "data", "libobs").Replace('\\', '/') + "/");
            engineRoot = root;
            ConfigureVideo(size, fps);
            captureMouse = captureCursor;
            LoadModule("win-capture");
            obs_post_load_modules();

            scene = obs_scene_create_private("Virtual Share");
            if (scene == IntPtr.Zero) throw new InvalidOperationException("Could not create the GPU scene.");
            if (document is null)
                for (int i = 0; i < monitors.Length; i++) AddMonitor(monitors[i], layout[i], i);
            else
                foreach (var layer in document.Layers) AddLayer(layer);
            // Makes the scene and its sources active/ticking on the libobs video
            // thread even when the controls are hidden. No UI-thread frame loop.
            obs_set_output_source(0, obs_scene_get_source(scene));
            var data = new DisplayInfo { hwnd = hwnd, width = width, height = height, backbuffers = 2, format = 5, depthFormat = 0 };
            display = obs_display_create(ref data, 0xFF000000); // GS_BGRA
            if (display == IntPtr.Zero) throw new InvalidOperationException("Could not create the GPU projector swap chain.");
            elapsed.Start();
            primaryIsPreview = document is not null;
            obs_display_add_draw_callback(display, draw, primaryIsPreview ? (IntPtr)1 : IntPtr.Zero);
            obs_display_set_enabled(display, true);
            Program.Log($"GPU pipeline initialized: {width}x{height} target={fps}fps, {monitors.Length} monitor sources, cursor capture enabled; engine={root}");
        }
        catch { Dispose(); throw; }
    }

    void ConfigureVideo(Size size, int fps)
    {
        IntPtr module = Marshal.StringToCoTaskMemUTF8(Path.Combine(engineRoot, "bin", "64bit", "libobs-d3d11.dll"));
        try
        {
            var info = new VideoInfo {
                graphicsModule = module, fpsNum = (uint)fps, fpsDen = 1,
                baseWidth = (uint)size.Width, baseHeight = (uint)size.Height,
                outputWidth = (uint)size.Width, outputHeight = (uint)size.Height,
                outputFormat = 7, gpuConversion = false, colorspace = 0, range = 2, scaleType = 1
            };
            int result = obs_reset_video(ref info);
            if (result != 0) throw new InvalidOperationException($"Could not update the canvas (libobs code {result}).");
            width = (uint)size.Width; height = (uint)size.Height; targetFps = fps;
        }
        finally { Marshal.FreeCoTaskMem(module); }
    }

    static string LoadLibraries()
    {
        string? configured = Environment.GetEnvironmentVariable("VIRTUAL_SHARE_OBS_ROOT");
        string bundled = Path.Combine(AppContext.BaseDirectory, "engine");
        string root = !string.IsNullOrWhiteSpace(configured) ? Path.GetFullPath(configured)
            : File.Exists(Path.Combine(bundled, "bin", "64bit", "obs.dll")) ? bundled
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "obs-studio");
        string bin = Path.Combine(root, "bin", "64bit");
        string plugin = Path.Combine(root, "obs-plugins", "64bit", "win-capture.dll");
        if (!File.Exists(Path.Combine(bin, "obs.dll")) || !File.Exists(plugin))
            throw new InvalidOperationException("This GPU prototype needs the OBS capture libraries. It does not launch OBS. Expected OBS installation: " + root);
        if (libraryHandle != IntPtr.Zero) return root;
        if (!Environment.Is64BitProcess) throw new InvalidOperationException("The GPU engine requires a 64-bit app.");
        if (!SetDefaultDllDirectories(0x1000)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Cannot configure this process's GPU library search path.");
        foreach (string directory in new[] { bin, Path.GetDirectoryName(plugin)! })
        {
            IntPtr cookie = AddDllDirectory(directory);
            if (cookie == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Cannot add GPU library search directory.");
            searchDirectories.Add(cookie);
        }
        // LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS.
        libraryHandle = LoadLibraryEx(Path.Combine(bin, "obs.dll"), IntPtr.Zero, 0x1100);
        if (libraryHandle == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Cannot load obs.dll and its dependencies.");
        NativeLibrary.SetDllImportResolver(typeof(ObsGpuEngine).Assembly, Resolve);
        return root;
    }
    static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? search) => name == Library ? libraryHandle : IntPtr.Zero;
    static void WriteEngineLog(int level, IntPtr format, IntPtr arguments, IntPtr parameter)
    {
        try
        {
            byte[] buffer = new byte[8192];
            int count = vsnprintf(buffer, (UIntPtr)buffer.Length, format, arguments);
            string line = count < 0 ? Marshal.PtrToStringUTF8(format) ?? "Engine log" : Encoding.UTF8.GetString(buffer, 0, Math.Min(count, buffer.Length - 1));
            lock (logLock) { Directory.CreateDirectory(StudioStorage.Root); File.AppendAllText(Path.Combine(StudioStorage.Root, "gpu-engine.log"), $"{DateTimeOffset.Now:O} [{level}] {line}\n"); }
        }
        catch (Exception e)
        {
            try { lock (logLock) File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "gpu-engine.log"), $"Log formatting error: {e.Message}; format={Marshal.PtrToStringUTF8(format)}\n"); } catch { }
        }
    }

    void AddMonitor(Native.Display monitor, Rectangle destination, int index)
    {
        IntPtr settings = obs_data_create(), source = IntPtr.Zero;
        try
        {
            // win-capture 32.0.1 supports the GDI device name as its documented
            // fallback monitor identifier, avoiding enumeration-order mistakes.
            obs_data_set_string(settings, "monitor_id", monitor.Id);
            obs_data_set_int(settings, "method", 1); // METHOD_DXGI
            obs_data_set_bool(settings, "capture_cursor", captureMouse);
            obs_data_set_bool(settings, "force_sdr", true);
            source = obs_source_create_private("monitor_capture", $"Monitor {index + 1}", settings);
            if (source == IntPtr.Zero) throw new InvalidOperationException("Could not create GPU capture for " + monitor.Id);
            IntPtr item = obs_scene_add(scene, source);
            if (item == IntPtr.Zero) throw new InvalidOperationException("Could not add monitor to GPU scene.");
            obs_sceneitem_set_alignment(item, 1 | 4); // left | top
            var position = new Vec2 { x = destination.X, y = destination.Y };
            var scale = new Vec2 { x = (float)destination.Width / monitor.Bounds.Width, y = (float)destination.Height / monitor.Bounds.Height };
            obs_sceneitem_set_pos(item, ref position);
            obs_sceneitem_set_scale(item, ref scale);
        }
        finally { if (source != IntPtr.Zero) obs_source_release(source); if (settings != IntPtr.Zero) obs_data_release(settings); }
    }

    void Draw(IntPtr parameter, uint cx, uint cy)
    {
        // Called by libobs on its graphics thread. No Forms/GDI calls or locks.
        gs_viewport_push(); gs_projection_push();
        var viewport = CanvasViewport.Fit((int)cx, (int)cy, (int)width, (int)height);
        gs_set_viewport((int)viewport.Left, (int)viewport.Top, (int)viewport.Width, (int)viewport.Height);
        gs_ortho(0, width, 0, height, -100, 100);
        obs_render_main_texture();
        if (parameter != IntPtr.Zero) DrawSelection((float)viewport.Scale);
        gs_projection_pop(); gs_viewport_pop();
        Interlocked.Increment(ref frameCount);
    }

    public void Dispose()
    {
        if (disposed) return; disposed = true;
        DestroyAuxiliaryDisplays();
        if (display != IntPtr.Zero)
        {
            obs_display_set_enabled(display, false);
            obs_display_remove_draw_callback(display, draw, primaryIsPreview ? (IntPtr)1 : IntPtr.Zero);
            obs_display_destroy(display); display = IntPtr.Zero;
        }
        if (started) obs_set_output_source(0, IntPtr.Zero);
        if (scene != IntPtr.Zero) { obs_scene_release(scene); scene = IntPtr.Zero; }
        if (started) { obs_shutdown(); started = false; }
        elapsed.Stop();
        GC.KeepAlive(draw);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr AddDllDirectory(string path);
    [DllImport("msvcrt.dll", EntryPoint = "_vsnprintf", CallingConvention = CallingConvention.Cdecl)] static extern int vsnprintf(byte[] buffer, UIntPtr size, IntPtr format, IntPtr arguments);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void base_set_log_handler(LogCallback handler, IntPtr parameter);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] static extern bool SetDefaultDllDirectories(uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_add_data_path([MarshalAs(UnmanagedType.LPUTF8Str)] string path);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] static extern bool obs_startup([MarshalAs(UnmanagedType.LPUTF8Str)] string locale, [MarshalAs(UnmanagedType.LPUTF8Str)] string? config, IntPtr store);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_shutdown();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern double obs_get_active_fps();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern ulong obs_get_average_frame_time_ns();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern uint obs_get_lagged_frames();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern int obs_reset_video(ref VideoInfo info);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern int obs_open_module(out IntPtr module, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, [MarshalAs(UnmanagedType.LPUTF8Str)] string data);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] static extern bool obs_init_module(IntPtr module);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_post_load_modules();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr obs_scene_create_private([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_scene_release(IntPtr scene);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr obs_scene_get_source(IntPtr scene);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr obs_scene_add(IntPtr scene, IntPtr source);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_set_output_source(uint channel, IntPtr source);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr obs_data_create();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_data_release(IntPtr data);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_data_set_string(IntPtr data, [MarshalAs(UnmanagedType.LPUTF8Str)] string key, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_data_set_int(IntPtr data, [MarshalAs(UnmanagedType.LPUTF8Str)] string key, long value);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_data_set_bool(IntPtr data, [MarshalAs(UnmanagedType.LPUTF8Str)] string key, [MarshalAs(UnmanagedType.I1)] bool value);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr obs_source_create_private([MarshalAs(UnmanagedType.LPUTF8Str)] string id, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, IntPtr settings);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_source_release(IntPtr source);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_sceneitem_set_alignment(IntPtr item, uint alignment);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_sceneitem_set_pos(IntPtr item, ref Vec2 pos);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_sceneitem_set_scale(IntPtr item, ref Vec2 scale);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr obs_display_create(ref DisplayInfo info, uint background);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_display_destroy(IntPtr display);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_display_set_enabled(IntPtr display, [MarshalAs(UnmanagedType.I1)] bool enabled);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_display_add_draw_callback(IntPtr display, DrawCallback callback, IntPtr parameter);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_display_remove_draw_callback(IntPtr display, DrawCallback callback, IntPtr parameter);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_render_main_texture();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void gs_viewport_push();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void gs_viewport_pop();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void gs_projection_push();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void gs_projection_pop();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void gs_set_viewport(int x, int y, int cx, int cy);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void gs_ortho(float left, float right, float top, float bottom, float near, float far);
}
