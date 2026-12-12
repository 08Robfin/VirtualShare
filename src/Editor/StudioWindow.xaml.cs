using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Windows.Interop;
using Microsoft.Win32;
using W = System.Windows;
using UI = System.Windows.Controls;
using Input = System.Windows.Input;
using Forms = System.Windows.Forms;

namespace SharePrototype;

public partial class StudioWindow : W.Window
{
    readonly StudioSettings settings;
    readonly PreviewSurface surface = new();
    readonly System.Windows.Threading.DispatcherTimer statusTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly System.Windows.Threading.DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    readonly System.Windows.Threading.DispatcherTimer transformTimer = new(System.Windows.Threading.DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
    readonly System.Windows.Threading.DispatcherTimer topologyTimer = new() { Interval = TimeSpan.FromMilliseconds(750) };
    readonly Forms.NotifyIcon tray;
    StudioSession? session;
    SceneLayer? selected;
    bool ready, refreshing, quitting, dragging, transformPending;
    double dragX, dragY;
    int dragCorner = -1;
    long inspectorUpdated;
    SceneLayer? dragLayer;
    LayerRectangle dragOriginal, dragContent;
    string? dragUndo;
    string? undoScene;
    StudioScene Scene => settings.Scenes[settings.SelectedScene];

    public StudioWindow()
    {
        settings = StudioStorage.Load();
        StudioTheme.Apply(settings);
        InitializeComponent();
        BuildTextColors();
        PreviewHost.Child = surface;
        surface.MouseDown += CanvasMouseDown;
        surface.MouseMove += CanvasMouseMove;
        surface.MouseUp += (_, e) => { if (e.Button == Forms.MouseButtons.Left) EndCanvasDrag(); };
        surface.AllowDrop = true;
        surface.DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(Forms.DataFormats.FileDrop) == true ? Forms.DragDropEffects.Copy : Forms.DragDropEffects.None;
        surface.DragDrop += DropImages;
        surface.MouseCaptureChanged += (_, _) => { if (!surface.Capture) EndCanvasDrag(); };
        surface.Resize += (_, _) => session?.ResizePreview();
        surface.KeyDown += SurfaceKeyDown;
        tray = new Forms.NotifyIcon { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application, Text = "Virtual Share", Visible = true };
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open editor", null, (_, _) => Dispatcher.Invoke(OpenEditor));
        menu.Items.Add("Stop sharing", null, (_, _) => Dispatcher.Invoke(StopSharing));
        menu.Items.Add("Quit", null, (_, _) => Dispatcher.Invoke(() => { quitting = true; Close(); }));
        tray.ContextMenuStrip = menu; tray.DoubleClick += (_, _) => Dispatcher.Invoke(OpenEditor);
        saveTimer.Tick += (_, _) => { saveTimer.Stop(); Save(); };
        transformTimer.Tick += (_, _) => FlushCanvasTransform(false);
        topologyTimer.Tick += (_, _) => { topologyTimer.Stop(); VerifyOutputDisplay(); };
        statusTimer.Tick += (_, _) =>
        {
            RefreshStatus();
            if (!dragging && selected is { Kind: not LayerKind.Display }) session?.Select(selected);
        };
        SourceInitialized += (_, _) =>
        {
            StudioTheme.Apply(settings);
            var handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle)?.AddHook(WindowMessage);
            if (!Native.RegisterHotKey(handle, 7, 0x4000 | 2 | 4, (uint)Forms.Keys.F12)) Status.Text = "Emergency shortcut is busy. Use Stop sharing or the tray menu.";
        };
        Loaded += async (_, _) =>
        {
            RepairDisplays();
            RefreshSceneLists();
            if (!settings.OnboardingComplete)
            {
                var setup = new SetupWindow(settings, false) { Owner = this };
                setup.ShowDialog();
            }
            await Dispatcher.InvokeAsync(() => InitializeSession());
        };
        IsVisibleChanged += (_, _) => UpdatePreviewVisibility();
        StateChanged += (_, _) =>
        {
            UpdatePreviewVisibility();
            if (settings.CloseToTray && WindowState == W.WindowState.Minimized)
                Dispatcher.InvokeAsync(() => { if (IsVisible && WindowState == W.WindowState.Minimized) Hide(); });
        };
        SystemEvents.UserPreferenceChanged += SystemPreferenceChanged;
        SystemEvents.DisplaySettingsChanged += DisplaySettingsChanged;
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            EndCanvasDrag(); statusTimer.Stop(); saveTimer.Stop(); transformTimer.Stop(); topologyTimer.Stop();
            SystemEvents.UserPreferenceChanged -= SystemPreferenceChanged;
            SystemEvents.DisplaySettingsChanged -= DisplaySettingsChanged;
            Native.UnregisterHotKey(new WindowInteropHelper(this).Handle, 7);
            try { session?.Dispose(); } catch (Exception e) { Program.Log(e.ToString()); }
            tray.Dispose(); Save();
        };
    }

    void InitializeSession()
    {
        if (session is not null) return;
        session = new StudioSession(surface, settings, Scene);
        try { session.Rebuild(Scene); ready = true; Status.Text = Scene.Layers.Count == 0 ? "Add a source to begin. Your scene stays private until you start sharing." : "Scene restored. Ready when you are."; }
        catch (Exception e) { Status.Text = e.Message; Program.Log(e.ToString()); }
        UpdatePreviewVisibility(); RefreshStatus();
    }
    void UpdatePreviewVisibility()
    {
        bool visible = IsVisible && WindowState != W.WindowState.Minimized;
        if (!visible) EndCanvasDrag();
        session?.EnablePreview(visible);
        if (visible) { statusTimer.Start(); RefreshStatus(); } else statusTimer.Stop();
    }
    void DisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.HasShutdownStarted) return;
        Dispatcher.InvokeAsync(() => { topologyTimer.Stop(); topologyTimer.Start(); });
    }
    void VerifyOutputDisplay()
    {
        if (session is null) return;
        if (session.IsBusy || dragging) { topologyTimer.Start(); return; }
        try
        {
            var monitors = Native.Displays();
            if (!session.VerifyOutput(monitors)) StopSharing();
            if (RepairDisplays(monitors)) { RefreshInspector(); Rebuild(); }
        }
        catch (Exception error) { Program.Log(error.ToString()); Status.Text = "Windows is changing the display configuration. Stop sharing if the output does not recover."; }
    }
    IntPtr WindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == 0x312 && wParam == (IntPtr)7) { StopSharing(); OpenEditor(); handled = true; }
        return IntPtr.Zero;
    }
    void SystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (settings.Theme == "System") Dispatcher.InvokeAsync(() => StudioTheme.Apply(settings));
    }
    void OnClosing(object? sender, CancelEventArgs e)
    {
        EndCanvasDrag();
        if (!quitting && settings.CloseToTray) { e.Cancel = true; session?.EnablePreview(false); Hide(); Save(); return; }
        // A tray session can keep sharing. A full Quit must remove its screen.
        try { session?.Stop(); }
        catch (Exception error)
        {
            e.Cancel = true; Program.Log(error.ToString());
            StudioDialogs.Notice(this, "Screen cleanup needs attention", error.Message);
            return;
        }
    }
    void OpenEditor() { Show(); if (WindowState == W.WindowState.Minimized) WindowState = W.WindowState.Normal; Activate(); }
    void Save() { try { StudioStorage.Save(settings); } catch (Exception e) { Status.Text = "Could not save your scene: " + e.Message; } }
    void SaveSoon() { saveTimer.Stop(); saveTimer.Start(); }
    void RememberUndo() => undoScene = JsonSerializer.Serialize(Scene);
    bool RepairDisplays(IReadOnlyList<Native.Display>? monitors = null)
    {
        if (!Scene.Layers.Any(l => l.Kind == LayerKind.Display)) return false;
        try
        {
            if (!CanvasLayout.RepairDisplays(Scene, monitors ?? Native.Displays())) return false;
            SaveSoon();
            return true;
        }
        catch (Exception error) { Program.Log(error.ToString()); return false; }
    }
    void Undo()
    {
        if (undoScene is null) return;
        var previous = JsonSerializer.Deserialize<StudioScene>(undoScene);
        if (previous is null) return;
        undoScene = JsonSerializer.Serialize(Scene); settings.Scenes[settings.SelectedScene] = previous;
        selected = null; RepairDisplays(); RefreshSceneLists(); Rebuild(); SaveSoon();
    }

    void RefreshSceneLists()
    {
        refreshing = true;
        ScenesList.ItemsSource = null; ScenesList.ItemsSource = settings.Scenes;
        ScenesList.SelectedIndex = settings.SelectedScene;
        SourcesList.ItemsSource = null; SourcesList.ItemsSource = Scene.Layers.AsEnumerable().Reverse().ToList();
        SourcesList.SelectedItem = selected;
        SceneHeading.Text = Scene.Name.ToUpperInvariant();
        CanvasLabel.ToolTip = $"{Scene.Width} × {Scene.Height}";
        CanvasLabel.Text = $"Canvas · {CanvasLayout.RatioLabel(Scene)}";
        FitPreviewCanvas();
        refreshing = false; RefreshInspector();
    }
    void PreviewSlotSizeChanged(object sender, W.SizeChangedEventArgs e) => FitPreviewCanvas();
    void FitPreviewCanvas()
    {
        if (CanvasFrame is null || PreviewSlot.ActualWidth <= 4 || PreviewSlot.ActualHeight <= 4) return;
        // Fit the native canvas itself, rather than filling the workspace with
        // a black HWND and hiding the real output edges inside its letterbox.
        // Four DIPs account for the frame's border and padding on both sides.
        double scale = Math.Min((PreviewSlot.ActualWidth - 4) / Scene.Width, (PreviewSlot.ActualHeight - 4) / Scene.Height);
        CanvasFrame.Width = Scene.Width * scale + 4;
        CanvasFrame.Height = Scene.Height * scale + 4;
    }
    void Rebuild()
    {
        try { session?.Rebuild(Scene); ready = true; session?.Select(selected); Status.Text = "Scene updated."; }
        catch (Exception e) { ready = false; Status.Text = e.Message; Program.Log(e.ToString()); }
        RefreshStatus();
    }
    void RetryPreview(object sender, W.RoutedEventArgs e) => Rebuild();
    void CanvasMenu(object sender, W.RoutedEventArgs e)
    {
        if (session?.IsSharing == true || session?.IsBusy == true) return;
        var menu = new UI.ContextMenu();
        void Add(string title, Action action)
        {
            var item = new UI.MenuItem { Header = title, Style = (W.Style)FindResource("SourceMenuItem") };
            item.Click += (_, _) => action(); menu.Items.Add(item);
        }
        foreach (var preset in new[] { ("1 screen · 16:9", 16, 9), ("2 screens · 32:9", 32, 9), ("3 screens · 48:9", 48, 9), ("Ultrawide · 21:9", 21, 9), ("Square · 1:1", 1, 1), ("Portrait · 9:16", 9, 16) })
            Add(preset.Item1, () => ChangeCanvas(CanvasLayout.FromRatio(preset.Item2, preset.Item3)));
        Add("Fit to sources", () => { RememberUndo(); CanvasLayout.FitToSources(Scene); RefreshSceneLists(); Rebuild(); SaveSoon(); });
        if (CanvasLayout.CanArrange(Scene))
            Add("Arrange displays side by side", () => { RememberUndo(); CanvasLayout.ArrangeDisplays(Scene); RefreshSceneLists(); Rebuild(); SaveSoon(); });
        Add("Custom ratio…", () =>
        {
            string? text = StudioDialogs.Prompt(this, "Canvas", "Aspect ratio, such as 16:9 or 32:9", CanvasLayout.RatioLabel(Scene), value =>
            {
                try { CanvasLayout.ParseRatio(value); return null; }
                catch (ArgumentException error) { return error.Message; }
            });
            if (text is null) return;
            ChangeCanvas(CanvasLayout.ParseRatio(text));
        });
        CanvasButton.ContextMenu = menu; menu.PlacementTarget = CanvasButton; menu.IsOpen = true;
    }
    void ChangeCanvas(Size size)
    {
        if (session?.IsSharing == true || session?.IsBusy == true) return;
        EndCanvasDrag(); RememberUndo();
        CanvasLayout.Resize(Scene, size);
        RefreshSceneLists(); Rebuild(); SaveSoon();
    }
    void SceneSelected(object sender, UI.SelectionChangedEventArgs e)
    {
        if (refreshing || ScenesList.SelectedIndex < 0) return;
        EndCanvasDrag();
        settings.SelectedScene = ScenesList.SelectedIndex; selected = null; undoScene = null;
        RepairDisplays();
        RefreshSceneLists(); Rebuild(); SaveSoon();
    }
    void SourceSelected(object sender, UI.SelectionChangedEventArgs e)
    {
        if (refreshing) return;
        EndCanvasDrag();
        selected = SourcesList.SelectedItem as SceneLayer; session?.Select(selected); RefreshInspector();
    }
    void NewScene(object sender, W.RoutedEventArgs e)
    {
        string? name = StudioDialogs.Prompt(this, "New scene", "Give this scene a name.", "My scene " + (settings.Scenes.Count + 1));
        if (name is null) return;
        settings.Scenes.Add(new StudioScene { Name = name }); settings.SelectedScene = settings.Scenes.Count - 1;
        undoScene = null;
        selected = null; RefreshSceneLists(); Rebuild(); SaveSoon();
    }
    void RenameScene(object sender, W.RoutedEventArgs e)
    {
        string? name = StudioDialogs.Prompt(this, "Rename scene", "Scene name", Scene.Name);
        if (name is null) return;
        Scene.Name = name; RefreshSceneLists(); SaveSoon();
    }
    void AddSourceMenu(object sender, W.RoutedEventArgs e)
    {
        var menu = new UI.ContextMenu();
        foreach (var (name, kind) in new[] { ("Display", LayerKind.Display), ("Application window", LayerKind.Window), ("Camera", LayerKind.Camera), ("Text", LayerKind.Text), ("Image / overlay", LayerKind.Image) })
        {
            var item = new UI.MenuItem { Header = name, Style = (W.Style)FindResource("SourceMenuItem") };
            item.Click += (_, _) => AddLayer(kind); menu.Items.Add(item);
        }
        AddButton.ContextMenu = menu; menu.PlacementTarget = AddButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        menu.IsOpen = true;
    }
    void AddLayer(LayerKind kind)
    {
        try
        {
            SceneLayer? layer = null;
            if (kind == LayerKind.Display)
            {
                var displays = Native.Displays().Where(d => !d.IsVirtual).OrderBy(d => d.Bounds.Left).ToArray();
                var choice = StudioDialogs.Pick(this, "Add a display", "Choose the display to include in your scene.", displays.Select(d => d.ToString()).ToArray());
                if (choice < 0) return;
                var display = displays[choice];
                double height = Math.Min(1080, display.Bounds.Height), width = display.Bounds.Width * height / display.Bounds.Height;
                double x = Scene.Layers.Where(l => l.Kind == LayerKind.Display && l.Visible).Select(l => l.X + l.Width).DefaultIfEmpty(0).Max();
                double y = 0;
                if (!Scene.AutoSizeCanvas || session?.IsSharing == true)
                {
                    double scale = Math.Min(1, Math.Min(Scene.Width / width, Scene.Height / height));
                    width *= scale; height *= scale;
                    y = (Scene.Height - height) / 2;
                    if (x + width > Scene.Width) x = (Scene.Width - width) / 2;
                }
                string name = "Display " + new string(display.Id.Where(char.IsDigit).ToArray());
                string uniqueName = name;
                for (int n = 2; Scene.Layers.Any(l => l.Name == uniqueName); n++) uniqueName = $"{name} ({n})";
                layer = new SceneLayer { Kind = kind, Name = uniqueName, Device = display.Id, X = x, Y = y, Width = width, Height = height };
            }
            else if (kind is LayerKind.Window or LayerKind.Camera)
            {
                if (!ready) Rebuild();
                var options = session?.GetOptions(kind) ?? [];
                int choice = StudioDialogs.Pick(this, kind == LayerKind.Camera ? "Add a camera" : "Add a window", options.Count == 0 ? "No sources found. Open the app or connect a camera, then try again." : "Choose what to include. You can move and resize it on the canvas.", options.Select(o => o.Name).ToArray());
                if (choice < 0) return;
                layer = new SceneLayer { Kind = kind, Name = options[choice].Name, Device = options[choice].Value, X = 80, Y = 80, Width = 640, Height = 360 };
            }
            else if (kind == LayerKind.Text)
            {
                string? text = StudioDialogs.Prompt(this, "Add text", "What should your overlay say?", "Hello, everyone");
                if (text is null) return;
                layer = TextOverlay.Create(text, Scene);
            }
            else
            {
                var picker = new Microsoft.Win32.OpenFileDialog { Title = "Choose an image overlay", Filter = "Images|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif" };
                if (picker.ShowDialog(this) != true) return;
                layer = new SceneLayer { Kind = kind, Name = Path.GetFileNameWithoutExtension(picker.FileName), Device = picker.FileName, X = 80, Y = 80, Width = 640, Height = 360 };
            }
            RememberUndo();
            Scene.Layers.Add(layer);
            if (kind == LayerKind.Display && Scene.AutoSizeCanvas && session?.IsSharing != true)
            {
                if (layer.X + layer.Width > 7680) CanvasLayout.FitToSources(Scene);
                else
                {
                    Scene.Width = Math.Clamp((int)Math.Ceiling(Scene.Layers.Max(l => l.X + l.Width) / 4) * 4, 640, 7680);
                    Scene.Height = Math.Clamp((int)Math.Ceiling(Scene.Layers.Max(l => l.Y + l.Height) / 2) * 2, 480, 1080);
                }
            }
            selected = layer; RefreshSceneLists(); Rebuild(); SaveSoon();
        }
        catch (Exception error) { Status.Text = error.Message; Program.Log(error.ToString()); }
    }
    void RemoveSource(object sender, W.RoutedEventArgs e)
    {
        if (selected is null) return;
        RememberUndo(); Scene.Layers.Remove(selected); selected = null;
        if (Scene.AutoSizeCanvas && session?.IsSharing != true) CanvasLayout.FitToSources(Scene);
        RefreshSceneLists(); Rebuild(); SaveSoon();
        Status.Text = "Source removed. Ctrl+Z restores it.";
    }
    void MoveSourceUp(object sender, W.RoutedEventArgs e) => Reorder(1);
    void MoveSourceDown(object sender, W.RoutedEventArgs e) => Reorder(-1);
    void Reorder(int step)
    {
        if (selected is null) return;
        int old = Scene.Layers.IndexOf(selected), next = Math.Clamp(old + step, 0, Scene.Layers.Count - 1);
        if (old == next) return;
        RememberUndo(); Scene.Layers.RemoveAt(old); Scene.Layers.Insert(next, selected); RefreshSceneLists(); Rebuild(); SaveSoon();
    }
    void FitSource(object sender, W.RoutedEventArgs e)
    {
        if (selected is null || selected.Locked) return;
        RememberUndo();
        var image = ContentBounds(selected);
        new LayerRectangle(0, 0, Scene.Width, Scene.Height).Contain(image.Width, image.Height, center: true).Apply(selected);
        ApplySelectedTransform(); RefreshInspector(); SaveSoon();
    }
    void CenterSource(object sender, W.RoutedEventArgs e)
    {
        if (selected is null || selected.Locked) return;
        RememberUndo();
        var image = ContentBounds(selected);
        selected.X = (Scene.Width - image.Width) / 2;
        selected.Y = (Scene.Height - image.Height) / 2;
        ApplySelectedTransform(); RefreshInspector(); SaveSoon();
    }

    void BuildTextColors()
    {
        foreach (var (name, hex) in new[] { ("White", "#FFFFFF"), ("Black", "#000000"), ("Red", "#FF455A"),
            ("Orange", "#FF9138"), ("Yellow", "#FFDC42"), ("Green", "#39D887"), ("Cyan", "#36DBEF"),
            ("Blue", "#488BFF"), ("Purple", "#AA79FF"), ("Pink", "#FF68B5") })
        {
            var button = new UI.Button
            {
                Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(hex)!,
                Margin = new W.Thickness(1), Padding = new W.Thickness(0), MinHeight = 28,
                ToolTip = name, Tag = hex
            };
            System.Windows.Automation.AutomationProperties.SetName(button, name);
            button.Click += (_, _) => SetTextColor(hex);
            TextColors.Children.Add(button);
        }
    }
    void SetTextColor(string hex)
    {
        if (selected?.Kind != LayerKind.Text) return;
        LayerColor.Text = hex;
        ApplyInspector(LayerColor, new W.RoutedEventArgs());
    }
    void PickTextColor(object sender, W.RoutedEventArgs e)
    {
        if (selected?.Kind != LayerKind.Text) return;
        using var picker = new Forms.ColorDialog { FullOpen = true, AnyColor = true, Color = ColorTranslator.FromHtml(LayerColor.Text) };
        if (picker.ShowDialog(surface) == Forms.DialogResult.OK)
            SetTextColor($"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}");
    }
    void RefreshInspector()
    {
        refreshing = true;
        Inspector.Visibility = selected is null ? W.Visibility.Collapsed : W.Visibility.Visible;
        InspectorEmpty.Visibility = selected is null ? W.Visibility.Visible : W.Visibility.Collapsed;
        if (selected is not null)
        {
            if (!Equals(LayerName.Tag, selected.Id)) PropertyScroll.ScrollToTop();
            foreach (var input in new[] { LayerName, LayerX, LayerY, LayerWidth, LayerHeight, LayerText, LayerColor }) input.Tag = selected.Id;
            LayerName.Text = selected.Name; LayerX.Text = selected.X.ToString("0", CultureInfo.InvariantCulture); LayerY.Text = selected.Y.ToString("0", CultureInfo.InvariantCulture);
            LayerWidth.Text = selected.Width.ToString("0", CultureInfo.InvariantCulture); LayerHeight.Text = selected.Height.ToString("0", CultureInfo.InvariantCulture);
            LayerVisible.IsChecked = selected.Visible; LayerLocked.IsChecked = selected.Locked;
            TextTools.Visibility = selected.Kind == LayerKind.Text ? W.Visibility.Visible : W.Visibility.Collapsed;
            if (selected.Kind == LayerKind.Text)
            {
                LayerText.Text = selected.Text; TextOutline.IsChecked = selected.TextOutline;
                string hex = TextOverlay.NormalizeColor(selected.Color);
                if (hex.Length == 0) hex = "#FFFFFF";
                LayerColor.Text = hex;
                if (!Equals(ColorSample.Tag, hex))
                {
                    ColorSample.Tag = hex;
                    ColorSample.Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(hex)!;
                    foreach (UI.Button button in TextColors.Children)
                        button.SetResourceReference(UI.Control.BorderBrushProperty, Equals(button.Tag, hex) ? "Focus" : "Line");
                }
            }
        }
        refreshing = false;
    }
    void ApplyInspector(object sender, W.RoutedEventArgs e)
    {
        if (selected is null || refreshing || session?.IsBusy == true) return;
        if (sender is UI.TextBox editor && !Equals(editor.Tag, selected.Id)) return;
        // Commit only the control that was edited. Applying the entire inspector
        // on every focus change can write stale coordinates over a canvas drag.
        string before = JsonSerializer.Serialize(Scene);
        if (sender is UI.TextBox input)
        {
            if (input == LayerName) { if (!string.IsNullOrWhiteSpace(input.Text)) selected.Name = input.Text.Trim(); }
            else if (input == LayerText) selected.Text = input.Text;
            else if (input == LayerColor)
            {
                var hex = TextOverlay.NormalizeColor(input.Text);
                if (hex.Length == 0) { RefreshInspector(); return; }
                selected.Color = hex;
                if (input.Text != hex) input.Text = hex;
            }
            else
            {
                double current = input == LayerX ? selected.X : input == LayerY ? selected.Y : input == LayerWidth ? selected.Width : selected.Height;
                // Focus alone must not commit a rounded preview value.
                if (input.Text == current.ToString("0", CultureInfo.InvariantCulture)) return;
                if (selected.Locked) { Status.Text = "Unlock this source to move or resize it."; RefreshInspector(); return; }
                if (!(double.TryParse(input.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value) ||
                      double.TryParse(input.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) || !double.IsFinite(value))
                { Status.Text = "Enter a valid number for the source position or size."; RefreshInspector(); return; }
                if (input == LayerX) selected.X = Math.Clamp(value, -selected.Width + 24, Scene.Width - 24);
                else if (input == LayerY) selected.Y = Math.Clamp(value, -selected.Height + 24, Scene.Height - 24);
                else if (input == LayerWidth || input == LayerHeight)
                {
                    bool preserve = selected.Kind == LayerKind.Display || !Input.Keyboard.Modifiers.HasFlag(Input.ModifierKeys.Shift);
                    LayerRectangle.From(selected).Resize(input == LayerWidth ? value - selected.Width : 0,
                        input == LayerHeight ? value - selected.Height : 0, 0, preserve, Scene.Width, Scene.Height).Apply(selected);
                }
            }
        }
        else if (sender == LayerVisible) selected.Visible = LayerVisible.IsChecked == true;
        else if (sender == LayerLocked) selected.Locked = LayerLocked.IsChecked == true;
        else if (sender == TextOutline) selected.TextOutline = TextOutline.IsChecked == true;
        if (before == JsonSerializer.Serialize(Scene)) return;
        undoScene = before;
        if (sender != LayerLocked) ApplySelectedTransform();
        if (sender == LayerLocked || sender == LayerVisible || sender == LayerName) SourcesList.Items.Refresh();
        RefreshInspector(); SaveSoon();
    }
    void InspectorKey(object sender, Input.KeyEventArgs e)
    {
        if (e.Key == Input.Key.Enter) { ApplyInspector(sender, e); e.Handled = true; }
        else if (e.Key == Input.Key.Escape) { RefreshInspector(); e.Handled = true; }
    }

    void ApplySelectedTransform()
    {
        if (selected is null) return;
        try { session?.Update(selected); }
        catch (Exception error) { Status.Text = "Could not update this source: " + error.Message; Program.Log(error.ToString()); }
    }

    LayerRectangle ContentBounds(SceneLayer layer) => session?.ContentBounds(layer) ?? LayerRectangle.From(layer);
    (double X, double Y, double Scale) CanvasPoint(int x, int y)
    {
        var viewport = CanvasViewport.Fit(surface.ClientSize.Width, surface.ClientSize.Height, Scene.Width, Scene.Height);
        var point = viewport.ToCanvas(x, y);
        return (point.X, point.Y, viewport.Scale);
    }
    void CanvasMouseDown(object? sender, Forms.MouseEventArgs e)
    {
        if (e.Button != Forms.MouseButtons.Left || session?.IsBusy == true) return;
        EndCanvasDrag();
        var point = CanvasPoint(e.X, e.Y);
        double tolerance = 10 / point.Scale;
        bool nearSelectedCorner = selected is not null && selected.Visible && !selected.Locked && ContentBounds(selected).Corner(point.X, point.Y, tolerance) >= 0;
        var viewport = CanvasViewport.Fit(surface.ClientSize.Width, surface.ClientSize.Height, Scene.Width, Scene.Height);
        var hit = nearSelectedCorner ? selected : viewport.Contains(e.X, e.Y) ? Scene.Layers.LastOrDefault(l => l.Visible && ContentBounds(l).Contains(point.X, point.Y)) : null;
        selected = hit; SourcesList.SelectedItem = selected; session?.Select(selected); RefreshInspector();
        // WPF selection/focus changes must finish before the native HWND captures
        // the mouse. Otherwise focus handoff can end the gesture immediately.
        surface.Focus();
        if (hit is null || hit.Locked) return;
        dragLayer = hit; dragOriginal = LayerRectangle.From(hit);
        dragContent = ContentBounds(hit); dragUndo = null;
        dragX = point.X; dragY = point.Y; dragCorner = dragContent.Corner(point.X, point.Y, tolerance);
        surface.Capture = true; dragging = surface.Capture;
        if (!dragging) dragLayer = null;
    }
    void CanvasMouseMove(object? sender, Forms.MouseEventArgs e)
    {
        var point = CanvasPoint(e.X, e.Y);
        if (!dragging)
        {
            int corner = selected is not null && selected.Visible && !selected.Locked ? ContentBounds(selected).Corner(point.X, point.Y, 10 / point.Scale) : -1;
            bool body = Scene.Layers.LastOrDefault(l => l.Visible && ContentBounds(l).Contains(point.X, point.Y)) is { Locked: false };
            surface.Cursor = corner >= 0 ? (corner is 0 or 3 ? Forms.Cursors.SizeNWSE : Forms.Cursors.SizeNESW) : body ? Forms.Cursors.SizeAll : Forms.Cursors.Default;
            return;
        }
        if (dragLayer is null || dragLayer.Locked || !surface.Capture) { EndCanvasDrag(); return; }
        double snap = (Forms.Control.ModifierKeys & Forms.Keys.Alt) != 0 ? 0 : 8 / point.Scale;
        var rectangle = dragCorner >= 0
            ? dragContent.Resize(point.X - dragX, point.Y - dragY, dragCorner, dragLayer.Kind == LayerKind.Display || (Forms.Control.ModifierKeys & Forms.Keys.Shift) == 0, Scene.Width, Scene.Height, snap)
            : dragOriginal.Move(point.X - dragX, point.Y - dragY, Scene.Width, Scene.Height, snap);
        if (rectangle == LayerRectangle.From(dragLayer)) return;
        dragUndo ??= JsonSerializer.Serialize(Scene);
        rectangle.Apply(dragLayer);
        transformPending = true;
        if (!transformTimer.IsEnabled) transformTimer.Start();
    }
    void FlushCanvasTransform(bool final)
    {
        if (dragLayer is not null && (transformPending || (final && dragCorner >= 0 && dragLayer.Kind == LayerKind.Text)))
        {
            transformPending = false;
            try { session?.Update(dragLayer, interactive: !final); }
            catch (Exception error)
            {
                Status.Text = "Could not move this source: " + error.Message; Program.Log(error.ToString());
                dragging = false; dragLayer = null; surface.Capture = false;
            }
        }
        // Native rendering stays at 60 FPS; coordinate labels need far fewer
        // layout passes. Never serialize settings for every mouse message.
        if (final || Environment.TickCount64 - inspectorUpdated >= 66)
        { inspectorUpdated = Environment.TickCount64; RefreshInspector(); }
        if (final || !transformPending) transformTimer.Stop();
    }
    void EndCanvasDrag(bool cancel = false)
    {
        if (!dragging && dragLayer is null) return;
        if (cancel && dragLayer is not null) { dragOriginal.Apply(dragLayer); transformPending = true; }
        if (!cancel && dragUndo is not null && dragLayer is not null && dragOriginal != LayerRectangle.From(dragLayer))
            undoScene = dragUndo;
        dragUndo = null;
        FlushCanvasTransform(true);
        dragging = false; dragLayer = null; surface.Capture = false;
        SaveSoon();
    }
    void DropImages(object? sender, Forms.DragEventArgs e)
    {
        if (session?.IsBusy == true) return;
        if (e.Data?.GetData(Forms.DataFormats.FileDrop) is not string[] files) return;
        var accepted = files.Where(file => File.Exists(file) && new[] { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp" }.Contains(Path.GetExtension(file).ToLowerInvariant())).Take(8).ToArray();
        if (accepted.Length == 0) { Status.Text = "Drop a PNG, JPG, GIF, WebP or BMP image to add an overlay."; return; }
        var client = surface.PointToClient(new System.Drawing.Point(e.X, e.Y));
        var point = CanvasPoint(client.X, client.Y);
        RememberUndo();
        foreach (string file in accepted)
        {
            var layer = new SceneLayer { Kind = LayerKind.Image, Name = Path.GetFileNameWithoutExtension(file), Device = file, X = Math.Clamp(point.X, 0, Scene.Width - 24), Y = Math.Clamp(point.Y, 0, Scene.Height - 24), Width = Math.Min(640, Scene.Width), Height = Math.Min(360, Scene.Height) };
            Scene.Layers.Add(layer); selected = layer;
        }
        RefreshSceneLists(); Rebuild(); SaveSoon();
        Status.Text = accepted.Length == 1 ? "Image overlay added. Drag its corners to resize." : $"Added {accepted.Length} image overlays.";
    }
    void SurfaceKeyDown(object? sender, Forms.KeyEventArgs e)
    {
        if (session?.IsBusy == true) return;
        if (e.KeyCode == Forms.Keys.Escape && dragging) { EndCanvasDrag(true); e.Handled = true; e.SuppressKeyPress = true; return; }
        EndCanvasDrag();
        if (e.Control && e.KeyCode == Forms.Keys.Z) { Undo(); e.Handled = true; }
        else if (e.Control && e.KeyCode == Forms.Keys.S) { Save(); Status.Text = "Scene saved."; e.Handled = true; }
        else if (e.KeyCode == Forms.Keys.Delete) { RemoveSource(this, new W.RoutedEventArgs()); e.Handled = true; }
        else if (selected is not null && !selected.Locked && e.KeyCode is Forms.Keys.Left or Forms.Keys.Right or Forms.Keys.Up or Forms.Keys.Down)
        {
            RememberUndo(); int amount = e.Shift ? 10 : 1;
            double dx = e.KeyCode == Forms.Keys.Left ? -amount : e.KeyCode == Forms.Keys.Right ? amount : 0;
            double dy = e.KeyCode == Forms.Keys.Up ? -amount : e.KeyCode == Forms.Keys.Down ? amount : 0;
            LayerRectangle.From(selected).Move(dx, dy, Scene.Width, Scene.Height, 0).Apply(selected);
            ApplySelectedTransform(); RefreshInspector(); SaveSoon(); e.Handled = true;
        }
        if (e.Handled) e.SuppressKeyPress = true;
    }
    void WindowKeyDown(object sender, Input.KeyEventArgs e)
    {
        if (e.OriginalSource is UI.TextBox || session?.IsBusy == true) return;
        if (e.Key == Input.Key.Delete) { RemoveSource(this, e); e.Handled = true; }
        if (e.Key == Input.Key.Z && Input.Keyboard.Modifiers.HasFlag(Input.ModifierKeys.Control)) { Undo(); e.Handled = true; }
        if (e.Key == Input.Key.S && Input.Keyboard.Modifiers.HasFlag(Input.ModifierKeys.Control)) { Save(); Status.Text = "Scene saved."; e.Handled = true; }
    }

    async void ToggleSharing(object sender, W.RoutedEventArgs e)
    {
        if (session is null || session.IsBusy) return;
        if (session.IsSharing) { StopSharing(); return; }
        EndCanvasDrag();
        if (!ready)
        {
            Rebuild();
            if (!ready) { StudioDialogs.Notice(this, "Preview unavailable", Status.Text); return; }
        }
        ShareButton.IsEnabled = false; Status.Text = "Approve Windows to prepare your sharing screen. Stop will remove it completely.";
        try
        {
            var start = session.StartAsync(); RefreshStatus();
            await start; Status.Text = $"In Discord, share Screens → {session.OutputName}. Audio stays with Discord.";
        }
        catch (OperationCanceledException) { Status.Text = "Sharing canceled."; }
        catch (Exception error)
        {
            Status.Text = error.Message; Program.Log(error.ToString());
            StudioDialogs.Notice(this, "Couldn't start sharing", error.Message);
        }
        finally { ShareButton.IsEnabled = true; RefreshStatus(); }
    }
    void StopSharing()
    {
        try { session?.Stop(); Status.Text = "Sharing stopped. The virtual screen is removed."; }
        catch (Exception error)
        {
            Program.Log(error.ToString());
            OpenEditor();
            StudioDialogs.Notice(this, "Screen cleanup needs attention", error.Message);
        }
        RefreshStatus();
    }
    void RefreshStatus()
    {
        bool sharing = session?.IsSharing == true;
        bool busy = session?.IsBusy == true;
        RetryPreviewButton.Visibility = !ready && session is not null ? W.Visibility.Visible : W.Visibility.Collapsed;
        ShareButton.IsEnabled = !busy;
        EditingPanels.IsHitTestVisible = PreviewHost.IsHitTestVisible = !busy;
        SettingsButton.IsEnabled = !busy;
        CanvasButton.IsEnabled = !busy && !sharing;
        CanvasButton.ToolTip = sharing ? "Stop sharing to change the canvas" : "Choose the canvas shape";
        ShareLabel.Text = busy ? "Starting…" : sharing ? "Stop sharing" : "Start sharing";
        ShareActionIcon.Kind = sharing ? StudioIconKind.Stop : StudioIconKind.ArrowUpRight;
        SceneHeading.ToolTip = ready
            ? $"{session?.Fps ?? 0:0} FPS · {session?.RenderMilliseconds ?? 0:0.00} ms render time · {session?.MissedFrames ?? 0} missed frames"
            : "Preview unavailable";
        ShareButton.ToolTip = sharing ? $"Sharing on {session?.OutputName}" : "Create a screen for Discord";
    }
    void OpenSettings(object sender, W.RoutedEventArgs e)
    {
        var dialog = new SetupWindow(settings, true) { Owner = this };
        bool pause = session?.IsSharing == false;
        if (pause) session?.EnablePreview(false);
        try { if (dialog.ShowDialog() == true) { Save(); Rebuild(); } }
        finally { if (pause) UpdatePreviewVisibility(); }
    }

    internal async Task CheckRendering(List<string> passed)
    {
        await Task.Delay(400); // Allow Loaded's dispatcher initialization to finish.
        void Check(bool condition, string name) { if (!condition) throw new InvalidOperationException(name); passed.Add(name); }
        var monitors = Native.Displays().Where(display => !display.IsVirtual).ToArray();
        Check(monitors.Length > 0, "A real capture source is available");
        Scene.Layers = monitors.Take(2).Select((monitor, index) => new SceneLayer { Kind = LayerKind.Display, Device = monitor.Id, Name = "Check display " + index, X = index * 1920, Width = 1920, Height = 1080 }).ToList();
        foreach (int width in new[] { 1920, 3840, 5760, 1920 })
        {
            Scene.Width = width; Scene.Height = 1080;
            RefreshSceneLists(); Rebuild();
            Check(ready && surface.GpuOwnsSurface, $"Preview rebuilds at {width} × 1080");
            int before = session!.FrameCount;
            await Task.Delay(350);
            Check(session.FrameCount > before, $"Preview presents fresh frames at {width} × 1080");
            double signal = 0;
            for (int attempt = 0; attempt < 12 && signal < .005; attempt++)
            {
                signal = session.CheckFrameSignal();
                if (signal < .005) await Task.Delay(250);
            }
            Check(signal >= .005, $"Captured image contains real pixels at {width} × 1080 ({signal:P1} non-black samples)");
            double ratio = PreviewHost.ActualWidth / PreviewHost.ActualHeight;
            Check(Math.Abs(ratio / (width / 1080d) - 1) < .015, $"Black canvas matches {width} × 1080 aspect ratio");
        }
        selected = Scene.Layers[0]; SourcesList.SelectedItem = selected; RefreshInspector();
        LayerX.Text = "250"; ApplyInspector(LayerX, new W.RoutedEventArgs());
        Check(selected.X == 250, "Coordinate input commits to the native source");
        selected.X = selected.Y = 0; ApplySelectedTransform(); RefreshInspector();
        var viewport = CanvasViewport.Fit(surface.ClientSize.Width, surface.ClientSize.Height, Scene.Width, Scene.Height);
        int startX = (int)(viewport.Left + viewport.Width * .4), startY = (int)(viewport.Top + viewport.Height * .4);
        CanvasMouseDown(surface, new Forms.MouseEventArgs(Forms.MouseButtons.Left, 1, startX, startY, 0));
        CanvasMouseMove(surface, new Forms.MouseEventArgs(Forms.MouseButtons.Left, 0, startX + 50, startY + 30, 0));
        EndCanvasDrag();
        Check(selected.X > 0 && selected.Y > 0, "Native pointer capture moves the source");
        Check(!surface.Capture, "Pointer capture releases after the gesture");
        selected.X = selected.Y = 100; selected.Width = 640; selected.Height = 360; ApplySelectedTransform(); RefreshInspector();
        int cornerX = (int)(viewport.Left + (selected.X + selected.Width) * viewport.Width / Scene.Width);
        int cornerY = (int)(viewport.Top + (selected.Y + selected.Height) * viewport.Height / Scene.Height);
        CanvasMouseDown(surface, new Forms.MouseEventArgs(Forms.MouseButtons.Left, 1, cornerX, cornerY, 0));
        CanvasMouseMove(surface, new Forms.MouseEventArgs(Forms.MouseButtons.Left, 0, cornerX + 60, cornerY + 15, 0));
        EndCanvasDrag();
        Check(Math.Abs(selected.Width / selected.Height - 16d / 9) < .0001, "Corner resizing preserves aspect ratio by default");
        LayerWidth.Text = "800"; ApplyInspector(LayerWidth, new W.RoutedEventArgs());
        Check(Math.Abs(selected.Width / selected.Height - 16d / 9) < .0001 && Math.Abs(selected.Width - 800) < .001, "Numeric resizing also preserves aspect ratio");
        Scene.Width = 3840; selected.Width = 3840; selected.Height = 1080; selected.X = selected.Y = 0;
        RepairDisplays(monitors); RefreshSceneLists(); Rebuild();
        var source = monitors[0].Bounds;
        Check(ready && Math.Abs(selected.Width / selected.Height - source.Width / (double)source.Height) < .0001, "Legacy display bounds match the physical screen");
        FitSource(this, new W.RoutedEventArgs());
        Check(Math.Abs(selected.X * 2 + selected.Width - Scene.Width) < .01 &&
            Math.Abs(selected.Y * 2 + selected.Height - Scene.Height) < .01 &&
            Math.Abs(selected.Width / selected.Height - source.Width / (double)source.Height) < .0001, "Fit centers one display on a wide canvas without stretching");
        selected.X = 153.38; RefreshInspector(); ApplyInspector(LayerX, new W.RoutedEventArgs());
        Check(selected.X == 153.38, "Focusing an unchanged coordinate preserves subpixel placement");
        Scene.Layers.Clear();
        Scene.Width = 1920;
        var text = TextOverlay.Create("Test", Scene);
        text.Width = 1200; text.Height = 90;
        Scene.Layers.Add(text); selected = text; RefreshSceneLists(); Rebuild();
        await Task.Delay(500);
        var textBox = ContentBounds(text);
        Check(ready && textBox.Width > 0 && textBox.Width < text.Width && !textBox.Contains(text.Width - 1, 30), "Text padding is excluded from hit testing");
        var renderer = session ?? throw new InvalidOperationException("Missing preview session");
        Check(!text.Locked && LayerLocked.IsChecked == false && text.Visible && renderer.CheckFrameSignal() > 0, "New text renders before any lock or visibility click");
        LayerLocked.IsChecked = true; ApplyInspector(LayerLocked, new W.RoutedEventArgs());
        await Task.Delay(200);
        Check(text.Locked && selected == text && text.Visible && renderer.CheckFrameSignal() > 0, "Position lock keeps the text visible");
        SetTextColor("#ff455a");
        Check(text.Color == "#FF455A" && text.Locked && Equals(ColorSample.Tag, text.Color), "Color selection works while position is locked");
        LayerLocked.IsChecked = false; ApplyInspector(LayerLocked, new W.RoutedEventArgs());
        FitSource(this, new W.RoutedEventArgs());
        await Task.Delay(500);
        var signalAfterFit = renderer.CheckFrameSignal();
        var textureWidth = renderer.TextTextureWidth(text);
        Check(!text.Locked && signalAfterFit > .01 && textureWidth >= ContentBounds(text).Width,
            $"Enlarged text texture {textureWidth}px covers {ContentBounds(text).Width:0}px with {signalAfterFit:P1} lit pixels");
        LayerVisible.IsChecked = false; ApplyInspector(LayerVisible, new W.RoutedEventArgs());
        await Task.Delay(500);
        Check(!text.Visible && renderer.CheckFrameSignal() == 0, "Only the visibility switch hides text");
        Check(!session!.IsSharing, "Render checks never create a sharing display");
        renderer.EnablePreview(false);
        var setup = new SetupWindow(settings, true) { Owner = this };
        setup.Show();
        try { setup.CheckSetup(); passed.Add("Setup detects capture libraries and keeps navigation visible"); }
        finally { setup.Close(); renderer.EnablePreview(true); }
        settings.CloseToTray = true;
        try
        {
            LayerVisible.IsChecked = true; ApplyInspector(LayerVisible, new W.RoutedEventArgs());
            await renderer.CheckHiddenOutput(Close, OpenEditor);
            Check(IsVisible && !renderer.IsSharing, "Second GPU target continues drawing in tray and detaches on restore");
            for (int i = 0; i < 3; i++)
            {
                WindowState = W.WindowState.Minimized;
                await Task.Delay(200);
                Check(!IsVisible && tray.Visible, "Minimize hides the editor in the tray");
                OpenEditor();
                int frames = renderer.FrameCount;
                await Task.Delay(350);
                Check(IsVisible && WindowState == W.WindowState.Normal && renderer.FrameCount > frames, "Restore resumes GPU preview");
            }
        }
        finally { settings.CloseToTray = false; }
    }
}

