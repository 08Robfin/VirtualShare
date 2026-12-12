using System.Diagnostics;

namespace SharePrototype;

internal sealed class PreviewSurface : System.Windows.Forms.Panel
{
    internal bool GpuOwnsSurface;
    internal PreviewSurface()
    {
        BackColor = System.Drawing.Color.FromArgb(10, 12, 18);
        TabStop = true;
        SetStyle(System.Windows.Forms.ControlStyles.Opaque, true);
        SetStyle(System.Windows.Forms.ControlStyles.Selectable, true);
    }
    protected override bool IsInputKey(System.Windows.Forms.Keys keyData) =>
        (keyData & System.Windows.Forms.Keys.KeyCode) is System.Windows.Forms.Keys.Left or System.Windows.Forms.Keys.Right or System.Windows.Forms.Keys.Up or System.Windows.Forms.Keys.Down || base.IsInputKey(keyData);
    protected override void OnPaintBackground(System.Windows.Forms.PaintEventArgs e) { }
    protected override void OnPaint(System.Windows.Forms.PaintEventArgs e) { if (!GpuOwnsSurface) e.Graphics.Clear(BackColor); }
    internal void ResetGpuTarget()
    {
        // DXGI flip swap chains cannot safely be replaced on an HWND while
        // destruction of the previous device's resources is still deferred.
        // The WPF host retains its adapter; only its native child is renewed.
        GpuOwnsSurface = false;
        RecreateHandle();
        Invalidate();
    }
}

internal sealed class StudioOutput : System.Windows.Forms.Form
{
    protected override bool ShowWithoutActivation => true;
    protected override System.Windows.Forms.CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x80; return p; } }
    internal StudioOutput(Rectangle bounds)
    {
        Text = "Virtual Share Output"; FormBorderStyle = System.Windows.Forms.FormBorderStyle.None;
        ShowInTaskbar = false; TopMost = true; AutoScaleMode = System.Windows.Forms.AutoScaleMode.None;
        StartPosition = System.Windows.Forms.FormStartPosition.Manual; Bounds = bounds;
        SetStyle(System.Windows.Forms.ControlStyles.Opaque, true);
    }
    internal void Place(Rectangle bounds)
    {
        if (!Native.SetWindowPos(Handle, (IntPtr)(-1), bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x10 | 0x40))
            throw new InvalidOperationException("Could not place the composition on the virtual screen.");
    }
    internal void ResetGpuTarget() => RecreateHandle();
    protected override void OnPaintBackground(System.Windows.Forms.PaintEventArgs e) { }
    protected override void OnPaint(System.Windows.Forms.PaintEventArgs e) { }
}

internal sealed class StudioSession : IDisposable
{
    readonly PreviewSurface surface;
    readonly StudioSettings settings;
    ObsGpuEngine? engine;
    StudioOutput? output;
    IntPtr outputDisplay;
    string? outputId;
    DisplayDeviceLease? deviceLease;
    CancellationTokenSource? operation;
    bool disposed, busy, previewEnabled = true;
    Size engineSize;
    int engineFps;
    bool engineCursor;
    internal StudioScene Scene { get; private set; }
    internal bool IsSharing => output is not null;
    internal bool IsBusy => busy;
    internal double Fps => engine?.ActualFps ?? 0;
    internal int FrameCount => engine?.FrameCount ?? 0;
    internal double CheckFrameSignal() => engine?.CheckFrameSignal() ?? 0;
    internal uint TextTextureWidth(SceneLayer layer) => engine?.TextTextureWidth(layer) ?? 0;
    internal async Task CheckHiddenOutput(Action hide, Action restore)
    {
        if (engine is null || IsSharing) throw new InvalidOperationException("Expected an isolated editor.");
        using var target = new System.Windows.Forms.Form { ClientSize = new Size(960,540), ShowInTaskbar = false };
        var handle = engine.AttachOutput(target.Handle, target.ClientSize);
        try
        {
            hide();
            await Task.Delay(200);
            int start = FrameCount;
            await Task.Delay(450);
            if (FrameCount <= start || CheckFrameSignal() <= 0)
                throw new InvalidOperationException("Output stopped with the editor hidden.");
        }
        finally { engine.DetachOutput(handle); restore(); }
    }
    internal double RenderMilliseconds => engine?.RenderMilliseconds ?? 0;
    internal uint MissedFrames => engine?.MissedFrames ?? 0;
    internal string OutputName => outputId?.Replace(@"\\.\", "") ?? "";
    internal Size OutputSize => output?.Size ?? Size.Empty;

    internal StudioSession(PreviewSurface surface, StudioSettings settings, StudioScene scene)
    { this.surface = surface; this.settings = settings; Scene = scene; }

    internal void Rebuild(StudioScene scene)
    {
        if (busy || disposed) return;
        Scene = scene;
        if (engine is not null)
        {
            if (engineSize != new Size(scene.Width, scene.Height) || engineFps != settings.Fps || engineCursor != settings.CaptureCursor)
                engine.Reconfigure(scene, settings.Fps, settings.CaptureCursor);
            else engine.SyncScene(scene);
            RememberEngineSettings();
            return;
        }
        outputDisplay = IntPtr.Zero;
        surface.ResetGpuTarget();
        output?.ResetGpuTarget();
        try
        {
            engine = new ObsGpuEngine(surface.Handle, new Size(Scene.Width, Scene.Height), [], [], settings.Fps, Scene, settings.CaptureCursor);
            RememberEngineSettings();
            engine.ResizePreview(surface.ClientSize);
            surface.GpuOwnsSurface = true;
            if (output is not null) outputDisplay = engine.AttachOutput(output.Handle, output.Size);
            engine.EnablePreview(previewEnabled);
        }
        catch { Stop(); throw; }
    }
    internal void Update(SceneLayer layer, bool interactive = false) { engine?.UpdateLayer(layer, interactive); engine?.SelectLayer(layer); }
    internal void Select(SceneLayer? layer) => engine?.SelectLayer(layer);
    internal LayerRectangle ContentBounds(SceneLayer layer) => engine?.ContentBounds(layer) ?? LayerRectangle.From(layer);
    internal void ResizePreview() { if (previewEnabled) engine?.ResizePreview(surface.ClientSize); }
    internal void EnablePreview(bool enabled)
    {
        if (enabled && !previewEnabled) engine?.ResizePreview(surface.ClientSize);
        previewEnabled = enabled;
        engine?.EnablePreview(enabled && (!busy || IsSharing));
    }
    internal IReadOnlyList<ObsGpuEngine.SourceOption> GetOptions(LayerKind kind)
    {
        if (engine is null) Rebuild(Scene);
        return engine?.GetOptions(kind) ?? [];
    }

    internal async Task StartAsync()
    {
        if (IsSharing || busy || disposed) return;
        if (Scene.Layers.All(l => !l.Visible)) throw new InvalidOperationException("Add a visible source to your scene first.");
        if (engine is null) Rebuild(Scene);
        busy = true; operation = new(); var cancellation = operation.Token;
        try
        {
            // UAC switches desktops. Drop the preview and detach the OBS
            // scene before Windows invalidates desktop duplication handles.
            engine!.EnablePreview(false);
            await Task.Delay(250, cancellation);
            Program.Log("Capture paused before display approval.");
            deviceLease = await DisplayDeviceLease.BeginAsync(cancellation);
            var readyTimer = Stopwatch.StartNew();
            while (Native.VirtualMonitors().Count == 0 && readyTimer.Elapsed.TotalSeconds < 6) await Task.Delay(150, cancellation);
            cancellation.ThrowIfCancellationRequested();
            Size target = Native.ChooseVirtualResolution(new Size(Scene.Width, Scene.Height));
            outputId = Native.ConnectVirtual(target.Width, target.Height);
            Native.Display? display = null;
            var elapsed = Stopwatch.StartNew();
            while (elapsed.Elapsed.TotalSeconds < 6)
            {
                await Task.Delay(150, cancellation);
                display = Native.Displays().FirstOrDefault(d => d.Id == outputId && d.Bounds.Size == target);
                if (display is not null) break;
            }
            cancellation.ThrowIfCancellationRequested();
            if (display is null) throw new InvalidOperationException("Windows did not connect the virtual screen. Try setup again in Settings.");
            await Task.Delay(250, cancellation);
            output = new StudioOutput(display.Bounds); output.Show(); output.Place(display.Bounds);
            outputDisplay = engine!.AttachOutput(output.Handle, display.Bounds.Size);
            engine.EnablePreview(previewEnabled);
        }
        catch { Stop(); throw; }
        finally { busy = false; }
    }
    internal bool VerifyOutput(IReadOnlyList<Native.Display> monitors)
    {
        if (output is null) return true;
        var display = monitors.FirstOrDefault(m => m.Id == outputId);
        if (display is null || display.Bounds.Size != output.Size ||
            !Native.VirtualMonitors().Any(adapter => adapter.DeviceName == outputId)) return false;
        if (output.Bounds != display.Bounds) output.Place(display.Bounds);
        return true;
    }
    void RememberEngineSettings() { engineSize = new Size(Scene.Width, Scene.Height); engineFps = settings.Fps; engineCursor = settings.CaptureCursor; }
    internal void Stop()
    {
        operation?.Cancel(); operation?.Dispose(); operation = null;
        Exception? cleanupError = null;
        if (deviceLease is not null)
            try { engine?.EnablePreview(false); } catch (Exception error) { Program.Log(error.ToString()); }
        try { if (outputDisplay != IntPtr.Zero) engine?.DetachOutput(outputDisplay); }
        catch (Exception error) { cleanupError = error; }
        outputDisplay = IntPtr.Zero;
        try { output?.Dispose(); } catch (Exception error) { cleanupError = error; }
        output = null;
        string? id = outputId; outputId = null;
        try { if (id is not null && deviceLease is null) Native.DisconnectVirtual(id); }
        catch (Exception error) { cleanupError = error; }
        try
        {
            if (deviceLease is not null)
            {
                deviceLease.Dispose();
                if (cleanupError is not null) Program.Log(cleanupError.ToString());
                // Successful helper exit verifies the device is gone, even if
                // an earlier desktop-detach call raced the display topology.
                cleanupError = null;
            }
        }
        catch (Exception error)
        {
            cleanupError = error;
            try { if (id is not null) Native.DisconnectVirtual(id); }
            catch (Exception fallback) { Program.Log(fallback.ToString()); }
        }
        finally
        {
            deviceLease = null;
            try { engine?.EnablePreview(previewEnabled); } catch (Exception error) { Program.Log(error.ToString()); }
        }
        if (cleanupError is not null) throw cleanupError;
    }
    public void Dispose()
    {
        if (disposed) return;
        try { Stop(); } finally { disposed = true; engine?.Dispose(); engine = null; surface.GpuOwnsSurface = false; }
    }
}
