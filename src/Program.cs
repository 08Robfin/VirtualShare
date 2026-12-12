using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json;
using Microsoft.Win32;

namespace SharePrototype;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args.Contains("--display-lease")) return DisplayDeviceLease.RunHelper(args);
        if (args.Contains("--disable-driver")) return DriverSetup.DisableInstalled();
        if (args.Contains("--install-driver")) return DriverSetup.Install();
        if (args.Contains("--enable-driver")) return DriverSetup.EnableInstalled();
        if (args.Contains("--self-test")) return SelfTest.Run();
        if (args.Contains("--device-cycle-test")) return DriverSetup.CheckDeviceCycle();
        if (args.Contains("--studio-render-test")) return StudioEntry.RunRenderTest();
        if (args.Contains("--gpu-test"))
        {
            using var form = new ControlsForm(showErrors: false);
            int result = 1;
            form.Shown += async (_, _) =>
            {
                try { await form.RunGpuTest(); result = 0; }
                catch (Exception e) { Log(e.ToString()); Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "checks")); File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "checks", "gpu-test.json"), JsonSerializer.Serialize(new { Success = false, Error = e.ToString() })); }
                finally { form.Quit(); }
            };
            Application.Run(form); return result;
        }
        if (args.Contains("--integration-test"))
        {
            using var form = new ControlsForm(showErrors: false);
            int result = 1;
            form.Shown += async (_, _) => { try { await form.RunIntegrationTest(); result = 0; } catch (Exception e) { Log(e.ToString()); File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "checks", "integration-test.json"), JsonSerializer.Serialize(new { Success = false, Error = e.ToString() })); } finally { form.Quit(); } };
            Application.Run(form); return result;
        }
        if (args.Contains("--ui-smoke-test"))
        {
            using var form = new ControlsForm(false) { Opacity = 0, ShowInTaskbar = false };
            using var timer = new System.Windows.Forms.Timer { Interval = 500 };
            form.Shown += (_, _) => timer.Start();
            timer.Tick += (_, _) => { timer.Stop(); form.Quit(); };
            Application.Run(form);
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "checks", "ui-smoke-test.txt"), "Controls created, message loop ran, and shutdown completed.");
            return 0;
        }
        if (args.Contains("--diagnose"))
        {
            var report = new { Time = DateTimeOffset.Now, Displays = Native.Displays().Select(d => new { d.Id, d.Adapter, d.Bounds, d.Primary, d.IsVirtual }), Adapters = Native.Adapters().Where(Native.IsVirtualAdapter).Select(d => new { d.DeviceName, d.StateFlags, d.DeviceID, d.DeviceKey, Monitors = Native.Monitors(d.DeviceName).Select(m => new { m.DeviceName, m.DeviceID, m.StateFlags }) }), ModeSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.Mode>() };
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "diagnostics.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        using var instance = new Mutex(true, @"Local\VirtualShareFeasibilityPrototype", out bool first);
        if (!first) { MessageBox.Show("The prototype is already running. Open it from its tray icon."); return 0; }
        Application.ThreadException += (_, e) => { Log(e.Exception.ToString()); MessageBox.Show(e.Exception.Message, "Sharing prototype"); };
        if (args.Contains("--legacy")) { Application.Run(new ControlsForm()); return 0; }
        return StudioEntry.Run();
    }
    internal static void Log(string message)
    {
        try { Directory.CreateDirectory(StudioStorage.Root); File.AppendAllText(Path.Combine(StudioStorage.Root, "prototype.log"), $"{DateTimeOffset.Now:O} {message}\n"); }
        catch { /* Diagnostics must not interrupt sharing. */ }
    }
}

internal sealed class ControlsForm : Form
{
    readonly ComboBox output = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 550 };
    readonly CheckedListBox sources = new() { Width = 550, Height = 100, CheckOnClick = true };
    readonly Label size = new() { Text = "Resolution: automatic", Width = 300, AutoSize = false, Height = 25 };
    readonly NumericUpDown fps = new() { Minimum = 1, Maximum = 60, Value = 60, Width = 65 };
    readonly Label status = new() { AutoSize = false, Width = 550, Height = 80 };
    readonly Button start = new() { Text = "Start output", AutoSize = true };
    readonly Button stop = new() { Text = "Stop output", AutoSize = true, Enabled = false };
    readonly CheckBox pattern = new() { Text = "Resolution test pattern instead of monitors", AutoSize = true };
    readonly NotifyIcon tray;
    readonly System.Windows.Forms.Timer health = new() { Interval = 1000 };
    OutputForm? renderer;
    string? outputId;
    bool quitting, hotkeyReady, transitioning;
    CancellationTokenSource? starting;
    readonly bool manageDisplay;
    readonly bool showErrors;

    internal ControlsForm(bool manageDisplay = true, bool showErrors = true)
    {
        this.manageDisplay = manageDisplay;
        this.showErrors = showErrors;
        Text = "Virtual share — feasibility prototype";
        ClientSize = new Size(590, 610); FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false;
        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(18), AutoScroll = true };
        void Label(string text) => layout.Controls.Add(new Label { Text = text, AutoSize = true, Margin = new Padding(0, 7, 0, 4) });
        Label("1. Virtual screen (connected on Start, disconnected on Stop)");
        layout.Controls.Add(output);
        Label("2. Physical displays to combine, left to right"); layout.Controls.Add(sources);
        var options = new FlowLayoutPanel { Width = 550, Height = 36 };
        options.Controls.AddRange([size, new Label { Text = "FPS", AutoSize = true, Padding = new Padding(8, 5, 0, 0) }, fps]);
        layout.Controls.Add(options); layout.Controls.Add(pattern);
        var buttons = new FlowLayoutPanel { Width = 550, Height = 38 };
        var refresh = new Button { Text = "Refresh displays", AutoSize = true };
        var hide = new Button { Text = "Hide to tray", AutoSize = true };
        buttons.Controls.AddRange([start, stop, refresh, hide]); layout.Controls.Add(buttons);
        Label("Share the virtual SCREEN in Discord, with screen audio enabled.\nNo OBS or virtual camera. Audio mixing is not implemented in this test.");
        layout.Controls.Add(status);
        var setup = new Button { Text = "Install virtual-display driver (Windows admin prompt)", AutoSize = true };
        layout.Controls.Add(setup); Controls.Add(layout);
        tray = new NotifyIcon { Icon = SystemIcons.Application, Text = "Virtual share prototype", Visible = true };
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open controls", null, (_, _) => OpenControls());
        menu.Items.Add("Stop output", null, (_, _) => StopOutput());
        menu.Items.Add("Quit", null, (_, _) => Quit());
        tray.ContextMenuStrip = menu; tray.DoubleClick += (_, _) => OpenControls();
        start.Click += async (_, _) => await StartOutput(); stop.Click += (_, _) => StopOutput();
        refresh.Click += (_, _) => RefreshDisplays(); hide.Click += (_, _) => Hide();
        setup.Click += (_, _) =>
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--install-driver") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
                status.Text = "Driver setup started. Approve the Windows prompt, then Refresh displays when setup finishes.";
            }
            catch (Exception e) { status.Text = e.Message; }
        };
        FormClosing += (_, e) => { if (!quitting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
        FormClosed += (_, _) => { StopOutput(); health.Dispose(); tray.Dispose(); Native.UnregisterHotKey(Handle, 1); SystemEvents.DisplaySettingsChanged -= DisplayChanged; };
        Shown += (_, _) =>
        {
            hotkeyReady = Native.RegisterHotKey(Handle, 1, 0x4000 | 2 | 4, (uint)Keys.F12);
            if (manageDisplay)
            {
                try { Native.DisconnectVirtual(); RefreshDisplays(); status.Text = "Ready. Start connects the fake screen; Stop disconnects it.\nSelect two monitors for the 3840 × 1080 test."; }
                catch (Exception e) { status.Text = e.Message; Program.Log(e.ToString()); }
            }
            if (!hotkeyReady) status.Text += " Emergency shortcut is unavailable; use the tray menu to stop.";
        };
        SystemEvents.DisplaySettingsChanged += DisplayChanged;
        health.Tick += (_, _) =>
        {
            if (renderer is not null && !transitioning)
            {
                var current = Native.Displays();
                if (!current.Any(d => d.Id == outputId && d.Bounds == renderer.ExpectedBounds) || renderer.Sources.Any(s => !current.Any(d => d.Id == s.Id && d.Bounds == s.Bounds)))
                { StopOutput(); status.Text = "Stopped because a source or output display changed. Start again when ready."; OpenControls(); return; }
                status.Text = $"RUNNING — {renderer.Width} × {renderer.Height}, {renderer.ActualFps:F1} FPS\nDiscord: Screens → {outputId}. Close controls to tray.\n{(hotkeyReady ? "Ctrl+Alt+F12 stops output and reopens controls." : "Stop using the tray menu.")}";
            }
        };
        health.Start(); RefreshDisplays();
        sources.ItemCheck += (_, _) => BeginInvoke((Action)UpdateAutomaticResolution);
    }

    void DisplayChanged(object? sender, EventArgs e)
    {
        if (!IsHandleCreated || IsDisposed || transitioning) return;
        BeginInvoke((Action)(() =>
        {
            // Display-change notifications can arrive after our own mode switch.
            // The health tick validates fresh native bounds after the transition settles.
            if (!transitioning && renderer is null) RefreshDisplays(false);
        }));
    }

    void OpenControls() { Show(); WindowState = FormWindowState.Normal; Activate(); }
    internal void Quit() { quitting = true; Close(); }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x312 && m.WParam == (IntPtr)1) { StopOutput(); OpenControls(); }
        base.WndProc(ref m);
    }
    void RefreshDisplays(bool updateStatus = true)
    {
        if (renderer is not null || transitioning) return;
        var selected = sources.CheckedItems.Cast<Native.Display>().Select(d => d.Id).ToHashSet();
        bool hadSources = sources.Items.Count > 0;
        var displays = Native.Displays(); output.Items.Clear(); sources.Items.Clear();
        foreach (var adapter in Native.VirtualMonitors()) output.Items.Add($"{adapter.DeviceName.Replace(@"\\.\", "")} — virtual screen ready (automatic)");
        int index = 0;
        foreach (var d in displays.Where(d => !d.IsVirtual).OrderBy(d => d.Bounds.Left).ThenBy(d => d.Bounds.Top)) sources.Items.Add(d, hadSources ? selected.Contains(d.Id) : index++ < 2);
        if (output.Items.Count > 0) output.SelectedIndex = 0;
        UpdateAutomaticResolution();
        if (updateStatus) status.Text = output.Items.Count == 0 ? "No virtual-display driver found. Install it below, then Refresh displays." : "Ready. Start connects the fake screen; Stop disconnects it. Ctrl+Alt+F12 stops output.";
    }
    internal async Task StartOutput()
    {
        if (renderer is not null || transitioning) return;
        transitioning = true; start.Enabled = false;
        starting = new CancellationTokenSource(); var cancellation = starting.Token;
        try
        {
            var ids = sources.CheckedItems.Cast<Native.Display>().Select(d => d.Id).ToArray();
            if (!pattern.Checked && ids.Length == 0) throw new InvalidOperationException("Select at least one physical display.");
            var requested = AutomaticResolution(sources.CheckedItems.Cast<Native.Display>().Select(d => d.Bounds.Size).ToArray());
            var chosen = Native.ChooseVirtualResolution(requested);
            var dimensions = new[] { chosen.Width, chosen.Height };
            size.Text = $"Automatic: {chosen.Width} × {chosen.Height}";
            status.Text = "Connecting virtual screen…";
            outputId = Native.ConnectVirtual(dimensions[0], dimensions[1]);
            var timeout = Stopwatch.StartNew(); Native.Display? target;
            do
            {
                await Task.Delay(150, cancellation);
                target = Native.Displays().FirstOrDefault(d => d.Id == outputId && d.Bounds.Width == dimensions[0] && d.Bounds.Height == dimensions[1]);
            } while (target is null && timeout.Elapsed.TotalSeconds < 5);
            if (target is null) throw new InvalidOperationException("Windows did not activate the virtual screen at the requested resolution.");
            cancellation.ThrowIfCancellationRequested();
            var displays = Native.Displays();
            renderer = new OutputForm(target.Bounds, ids.Select(id => displays.Single(d => d.Id == id)).ToArray(), (int)fps.Value, pattern.Checked);
            renderer.Failed += message => { StopOutput(); status.Text = message; OpenControls(); };
            renderer.Show();
            renderer.StartRendering();
            Program.Log($"Output started: {outputId} expected={target.Bounds} actualWindow={renderer.Bounds}; sources={string.Join(",", ids)}");
            if (renderer.Bounds != target.Bounds) throw new InvalidOperationException($"Output window bounds {renderer.Bounds} do not match virtual screen {target.Bounds}.");
            start.Enabled = false; stop.Enabled = true; output.Enabled = sources.Enabled = size.Enabled = fps.Enabled = pattern.Enabled = false;
        }
        catch (OperationCanceledException) { StopOutput(); }
        catch (Exception e) { Program.Log(e.ToString()); StopOutput(); status.Text = "Could not start: " + e.Message; if (showErrors) MessageBox.Show(this, e.Message, "Output could not start", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        finally { transitioning = false; if (renderer is null) start.Enabled = true; }
    }
    internal static Size AutomaticResolution(Size[] sources)
    {
        if (sources.Length == 0) return new Size(1920, 1080);
        int height = Math.Min(1080, sources.Max(s => s.Height));
        int width = (int)Math.Ceiling(sources.Sum(s => (double)s.Width / s.Height * height));
        return new Size(Math.Max(4, (width + 3) / 4 * 4), Math.Max(2, height / 2 * 2));
    }
    void UpdateAutomaticResolution()
    {
        if (renderer is not null || transitioning || IsDisposed) return;
        var requested = AutomaticResolution(sources.CheckedItems.Cast<Native.Display>().Select(d => d.Bounds.Size).ToArray());
        var chosen = Native.ChooseVirtualResolution(requested);
        size.Text = $"Automatic: {chosen.Width} × {chosen.Height}";
    }
    void StopOutput()
    {
        transitioning = true;
        starting?.Cancel(); starting?.Dispose(); starting = null;
        var old = renderer; renderer = null; old?.Dispose();
        try
        {
            if (manageDisplay) Native.DisconnectVirtual(outputId);
            status.Text = "Stopped. The virtual screen is disconnected; Start reconnects it.";
            Program.Log("Output stopped; virtual screen disconnected.");
        }
        catch (Exception e) { Program.Log(e.ToString()); status.Text = "Stopped, but screen cleanup failed: " + e.Message; }
        finally { transitioning = false; }
        outputId = null;
        start.Enabled = true; stop.Enabled = false; output.Enabled = sources.Enabled = size.Enabled = fps.Enabled = pattern.Enabled = true;
        RefreshDisplays(false);
    }
    internal async Task RunIntegrationTest()
    {
        Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "checks"));
        var results = new List<string>();
        pattern.Checked = true;
        await StartOutput(); await Task.Delay(1000);
        var running = renderer ?? throw new Exception("Output failed to stay running.");
        Native.DwmGetWindowAttribute(running.Handle, 14, out uint cloaked, 4);
        var windowAtMarker = Native.WindowFromPoint(new Native.Point { x = running.Right - 48, y = running.Bottom - 48 });
        Program.Log($"Render check: visible={running.Visible}, painted={running.PaintCount}, frames={running.TotalFrames}, windowState={running.WindowState}, cloaked={cloaked}, hwnd={running.Handle}, windowAtMarker={windowAtMarker}");
        if (running.Bounds.Size != new Size(3840, 1080)) throw new Exception("Actual output dimensions are wrong: " + running.Bounds);
        if (running.TotalFrames < 3) throw new Exception("Rendering is not advancing.");
        results.Add("3840x1080 virtual output stays running after display-change notifications");
        using (var sample = new Bitmap(1, 1))
        using (var g = Graphics.FromImage(sample))
        {
            // Sample inside the window: DWM may round/clip its outermost corner.
            g.CopyFromScreen(running.Right - 48, running.Bottom - 48, 0, 0, new Size(1, 1));
            var pixel = sample.GetPixel(0, 0);
            if (pixel.G < 200 || pixel.R > 50 || pixel.B > 50)
            {
                using var image = new Bitmap(running.Width, running.Height);
                running.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                image.Save(Path.Combine(AppContext.BaseDirectory, "checks", "window-render.png"), ImageFormat.Png);
                Program.Log($"Render marker inside window: {image.GetPixel(image.Width - 48, image.Height - 48)}; desktop: {pixel}.");
                throw new Exception("Virtual desktop does not show the rendered test pattern: " + pixel);
            }
        }
        results.Add("Actual virtual desktop pixel contains the rendered green test-pattern marker");
        StopOutput(); await Task.Delay(300);
        if (Native.Displays().Any(d => d.IsVirtual)) throw new Exception("Virtual display is still active after Stop.");
        results.Add("Stop disconnects the virtual display");
        pattern.Checked = false; await StartOutput(); await Task.Delay(800);
        running = renderer ?? throw new Exception("Monitor capture failed to start.");
        if (running.TotalFrames < 3) throw new Exception("Monitor capture is not advancing.");
        results.Add("Real-monitor capture produces continuing frames after reconnect");
        Hide(); await Task.Delay(300);
        if (running.TotalFrames < 5) throw new Exception("Rendering stopped when controls were hidden.");
        results.Add("Output continues while controls are hidden in the tray");
        StopOutput(); await Task.Delay(300);
        if (Native.Displays().Any(d => d.IsVirtual)) throw new Exception("Virtual display remains after second Stop.");
        results.Add("Repeated Start/Stop reconnects and disconnects the virtual display");
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "checks", "integration-test.json"), JsonSerializer.Serialize(new { Success = true, Passed = results }, new JsonSerializerOptions { WriteIndented = true }));
    }
    internal async Task RunGpuTest()
    {
        Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "checks"));
        await StartOutput(); await Task.Delay(2500);
        var running = renderer ?? throw new Exception("GPU output failed to start. See gpu-engine.log and prototype.log.");
        int before = running.TotalFrames;
        if (before < 5) throw new Exception("The GPU projector is not presenting frames.");
        Hide(); await Task.Delay(1000);
        if (running.TotalFrames <= before) throw new Exception("The GPU projector stopped when controls were hidden.");
        var fps = running.ActualFps;
        StopOutput(); await Task.Delay(300);
        if (Native.Displays().Any(d => Native.IsVirtualAdapter(Native.Adapters().First(a => a.DeviceName == d.Id)))) throw new Exception("The prototype screen was not disconnected.");
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "checks", "gpu-test.json"), JsonSerializer.Serialize(new { Success = true, PresentedFps = fps, HiddenControlsRendering = true, DisconnectedOnStop = true, Note = "Presentation rate does not establish Discord transmission rate or visual correctness." }, new JsonSerializerOptions { WriteIndented = true }));
    }
}

internal sealed class OutputForm : Form
{
    readonly Native.Display[] sources;
    readonly Bitmap canvas;
    readonly Graphics canvasGraphics;
    readonly System.Windows.Forms.Timer timer;
    ObsGpuEngine? gpu;
    readonly int requestedFps;
    readonly bool pattern;
    internal Rectangle ExpectedBounds { get; }
    internal Native.Display[] Sources => sources;
    readonly Stopwatch clock = Stopwatch.StartNew();
    int frames;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal int TotalFrames => gpu?.FrameCount ?? patternFrames;
    int patternFrames;
    internal int PaintCount;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal double ActualFps => gpu?.ActualFps ?? patternFps;
    double patternFps;
    internal string[] SourceIds => sources.Select(s => s.Id).ToArray();
    public event Action<string>? Failed;
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x80; return p; } }
    internal OutputForm(Rectangle bounds, Native.Display[] sources, int fps, bool pattern)
    {
        this.sources = sources; this.pattern = pattern;
        requestedFps = fps;
        ExpectedBounds = bounds;
        Text = "Virtual Share Output"; FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
        AutoScaleMode = AutoScaleMode.None; StartPosition = FormStartPosition.Manual; Bounds = bounds;
        // The GPU swap chain owns the output surface for monitor capture.
        // WinForms painting/double buffering must not overwrite its frames.
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, pattern);
        if (!pattern) SetStyle(ControlStyles.Opaque, true);
        canvas = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb); canvasGraphics = Graphics.FromImage(canvas);
        timer = new System.Windows.Forms.Timer { Interval = Math.Max(1, (int)Math.Round(1000.0 / fps)) };
        timer.Tick += (_, _) => Render();
    }
    internal void StartRendering()
    {
        var b = ExpectedBounds;
        if (!Native.SetWindowPos(Handle, (IntPtr)(-1), b.X, b.Y, b.Width, b.Height, 0x10 | 0x40))
            throw new InvalidOperationException("Could not position output on virtual display.");
        if (pattern) { Render(); Update(); timer.Start(); }
        else
        {
            var layout = ComputeLayout(sources.Select(s => s.Bounds.Size).ToArray(), ExpectedBounds.Size);
            gpu = new ObsGpuEngine(Handle, ExpectedBounds.Size, sources, layout, requestedFps);
        }
    }
    void Render()
    {
        try
        {
            if (!pattern) return;
            DrawPattern(canvasGraphics, canvas.Width, canvas.Height);
            Invalidate(); frames++; patternFrames++;
            if (clock.Elapsed.TotalSeconds >= 1) { patternFps = frames / clock.Elapsed.TotalSeconds; frames = 0; clock.Restart(); }
        }
        catch (Exception e) { timer.Stop(); BeginInvoke((Action)(() => Failed?.Invoke("Capture stopped: " + e.Message))); }
    }
    internal static Rectangle[] ComputeLayout(Size[] sizes, Size canvas)
    {
        if (sizes.Length == 0) return [];
        int height = sizes.Max(s => s.Height);
        double totalWidth = sizes.Sum(s => (double)s.Width / s.Height * height);
        double scale = Math.Min(canvas.Width / totalWidth, (double)canvas.Height / height);
        double x = (canvas.Width - totalWidth * scale) / 2;
        int h = Math.Max(1, (int)Math.Round(height * scale));
        return sizes.Select(s => { int left = (int)Math.Round(x); x += (double)s.Width / s.Height * height * scale; return new Rectangle(left, (canvas.Height - h) / 2, Math.Max(1, (int)Math.Round(x) - left), h); }).ToArray();
    }
    internal static void DrawPattern(Graphics g, int width, int height)
    {
        g.Clear(Color.FromArgb(20, 24, 32));
        using var pen = new Pen(Color.FromArgb(80, 100, 120));
        for (int x = 0; x < width; x += 100) g.DrawLine(pen, x, 0, x, height);
        for (int y = 0; y < height; y += 100) g.DrawLine(pen, 0, y, width, y);
        using var big = new Font("Segoe UI", 44, FontStyle.Bold, GraphicsUnit.Pixel);
        using var small = new Font("Consolas", 18, FontStyle.Regular, GraphicsUnit.Pixel);
        g.DrawString($"VIRTUAL DISPLAY: {width} × {height}", big, Brushes.White, 40, 40);
        g.DrawString("Check Discord's RECEIVED resolution, not just its 1080p menu label.", small, Brushes.White, 40, 115);
        g.DrawString("18px text: ABCDEFGHIJKLMNOPQRSTUVWXYZ 0123456789", small, Brushes.White, 40, 150);
        for (int x = 40; x < Math.Min(width - 40, 1800); x += 2) g.DrawLine(Pens.White, x, 210, x, 310);
        g.DrawString("One-pixel stripes above reveal downscaling. Original output has no preview scaling.", small, Brushes.White, 40, 340);
        g.DrawString(DateTime.Now.ToString("HH:mm:ss.fff"), big, Brushes.Lime, 40, height - 100);
        g.DrawRectangle(Pens.Lime, 0, 0, width - 1, height - 1);
        g.FillRectangle(Brushes.Lime, width - 64, height - 64, 32, 32);
    }
    protected override void OnPaint(PaintEventArgs e) { if (pattern) { PaintCount++; e.Graphics.DrawImageUnscaled(canvas, 0, 0); } }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { timer.Stop(); timer.Dispose(); gpu?.Dispose(); gpu = null; canvasGraphics.Dispose(); canvas.Dispose(); }
        base.Dispose(disposing);
    }
}
