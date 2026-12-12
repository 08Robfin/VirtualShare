using System.Text.Json;
using W = System.Windows;
using UI = System.Windows.Controls;
using Media = System.Windows.Media;

namespace SharePrototype;

public partial class SetupWindow : W.Window
{
    readonly StudioSettings original, draft;
    readonly bool editing;
    int page;
    bool initializing = true, installing, committed;
    readonly CancellationTokenSource cancellation = new();
    internal SetupWindow(StudioSettings settings, bool editing)
    {
        original = settings; this.editing = editing;
        draft = JsonSerializer.Deserialize<StudioSettings>(JsonSerializer.Serialize(settings))!;
        InitializeComponent();
        Width = Math.Min(Width, W.SystemParameters.WorkArea.Width - 24);
        Height = Math.Min(Height, W.SystemParameters.WorkArea.Height - 24);
        foreach (string color in new[] { "#68ACFF", "#8D7BFA", "#E978AC", "#50C8B2", "#E7B455", "#E47765" })
        {
            var button = new UI.Button { Width = 48, Height = 48, Margin = new W.Thickness(0, 0, 10, 8), Background = new Media.SolidColorBrush((Media.Color)Media.ColorConverter.ConvertFromString(color)), Tag = color, Padding = new W.Thickness(0), ToolTip = color };
            System.Windows.Automation.AutomationProperties.SetName(button, "Accent " + color);
            button.Click += (_, _) => { draft.Accent = color; ApplyAppearance(); };
            AccentChoices.Children.Add(button);
        }
        Fps60.IsChecked = draft.Fps == 60; Fps30.IsChecked = draft.Fps == 30;
        CaptureCursor.IsChecked = draft.CaptureCursor; CloseToTray.IsChecked = draft.CloseToTray;
        UseSystemTheme.IsChecked = draft.Theme == "System";
        SkipButton.Content = editing ? "Cancel" : "Set up later";
        Title = editing ? "Settings · Virtual Share" : "Welcome · Virtual Share";
        page = editing ? 1 : 0; initializing = false; ApplyAppearance(); ShowPage();
        SourceInitialized += (_, _) => StudioTheme.Apply(draft);
        Closed += (_, _) => { cancellation.Cancel(); cancellation.Dispose(); if (!committed) StudioTheme.Apply(original); };
        Closing += (_, e) => { if (installing) { e.Cancel = true; DriverDescription.Text = "Wait for Windows to finish the driver step before closing setup."; } };
    }
    void ApplyAppearance()
    {
        StudioTheme.Apply(draft);
        AccentHex.Text = draft.Accent;
        DarkButton.BorderBrush = (Media.Brush)FindResource(draft.Theme == "Dark" ? "Focus" : "Line");
        LightButton.BorderBrush = (Media.Brush)FindResource(draft.Theme == "Light" ? "Focus" : "Line");
        DarkButton.BorderThickness = new W.Thickness(draft.Theme == "Dark" ? 2 : 1);
        LightButton.BorderThickness = new W.Thickness(draft.Theme == "Light" ? 2 : 1);
        foreach (UI.Button button in AccentChoices.Children)
        { button.BorderThickness = new W.Thickness((string)button.Tag == draft.Accent ? 3 : 1); button.BorderBrush = (Media.Brush)FindResource((string)button.Tag == draft.Accent ? "Focus" : "Line"); }
    }
    void ChooseTheme(object sender, W.RoutedEventArgs e) { draft.Theme = (string)((UI.Button)sender).Tag; UseSystemTheme.IsChecked = false; ApplyAppearance(); }
    void CustomAccentChanged(object sender, W.RoutedEventArgs e)
    {
        if (initializing) return;
        string value = AccentHex.Text.Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(value, "^#[0-9a-fA-F]{6}$")) { AccentError.Text = "Use a six-digit color, such as #68ACFF."; return; }
        draft.Accent = value.ToUpperInvariant(); AccentError.Text = ""; ApplyAppearance();
    }
    void SystemThemeChanged(object sender, W.RoutedEventArgs e) { if (initializing) return; draft.Theme = UseSystemTheme.IsChecked == true ? "System" : "Dark"; ApplyAppearance(); }
    void ShowPage()
    {
        PageScroll.ScrollToTop();
        W.FrameworkElement[] pages = [WelcomePage, AppearancePage, DefaultsPage, DriverPage];
        UI.TextBlock[] steps = [Step0, Step1, Step2, Step3];
        for (int i = 0; i < pages.Length; i++) { pages[i].Visibility = i == page ? W.Visibility.Visible : W.Visibility.Collapsed; steps[i].Foreground = (Media.Brush)FindResource(i == page ? "AccentText" : "Muted"); }
        BackButton.Visibility = page == 0 ? W.Visibility.Hidden : W.Visibility.Visible;
        NextButton.Content = page == 3 ? editing ? "Save settings" : "Open editor" : page == 0 ? "Let’s go" : "Continue";
        if (page == 3) RefreshDriver();
    }
    void GoBack(object sender, W.RoutedEventArgs e) { if (page > 0 && !installing) { page--; ShowPage(); } }
    internal void CheckSetup()
    {
        for (page = 0; page < 4; page++)
        {
            ShowPage();
            UpdateLayout();
            if (NextButton.ActualWidth <= 0 || NextButton.TranslatePoint(new W.Point(0, NextButton.ActualHeight), this).Y > ActualHeight)
                throw new InvalidOperationException("Setup navigation was clipped.");
        }
        if (Browse.IsVisible || !EngineStatus.Text.Contains("Found")) throw new InvalidOperationException("Engine not detected.");
    }
    void GoNext(object sender, W.RoutedEventArgs e)
    {
        if (installing) return;
        if (page < 3) { page++; ShowPage(); }
        else Commit();
    }
    void SkipSetup(object sender, W.RoutedEventArgs e) { if (installing) return; if (editing) DialogResult = false; else Commit(); }
    void Commit()
    {
        original.Theme = draft.Theme; original.Accent = draft.Accent;
        original.Fps = Fps30.IsChecked == true ? 30 : 60;
        original.CaptureCursor = CaptureCursor.IsChecked == true; original.CloseToTray = CloseToTray.IsChecked == true;
        original.OnboardingComplete = true;
        original.EnginePath = draft.EnginePath;
        try { StudioStorage.Save(original); committed = true; StudioTheme.Apply(original); DialogResult = true; }
        catch (Exception error) { DriverDescription.Text = "Could not save settings: " + error.Message; page = 3; ShowPage(); }
    }
    void LocateEngine(object sender, W.RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFolderDialog { Title = "Select a trusted OBS Studio 32.0.1 x64 folder containing bin, data and obs-plugins" };
        if (picker.ShowDialog(this) != true) return;
        if (!EngineSetup.Valid(picker.FolderName)) { DriverDescription.Text = "Choose the OBS Studio 32.0.1 installation folder or download the libraries."; return; }
        draft.EnginePath = picker.FolderName;
        RefreshDriver();
        if (editing) DriverDescription.Text += " Restart after saving to switch libraries.";
    }
    void RefreshDriver()
    {
        var state = SetupDependencies.DriverState();
        bool runtimeReady = CaptureRuntimeSetup.IsInstalled();
        bool installed = state != DisplayDriverState.Missing;
        string? engine = EngineSetup.Find(draft.EnginePath);
        EngineStatus.Text = engine is null ? "OBS capture libraries · Download needed" : "OBS capture libraries · Found 32.0.1";
        EngineDetail.Text = engine is null ? "Setup downloads the official OBS archive (184 MB). You can also choose a trusted OBS 32.0.1 folder." : $"Captures and combines your sources. OBS can stay closed.\n{engine}";
        DisplayStatus.Text = "Virtual Display Driver · " + (installed ? "Installed" : "Needed for sharing");
        RuntimeStatus.Text = "Microsoft Visual C++ · " + (runtimeReady ? "Installed" : "Download needed");
        bool ready = installed && runtimeReady && engine is not null;
        DriverHeading.Text = ready ? "Ready to share" : "Finish setup";
        DriverDescription.Text = ready ? "Everything is installed. You can continue." : "Choose Download and install, then approve any Windows prompts.";
        DriverButton.Content = "Download and install";
        DriverButton.Visibility = ready ? W.Visibility.Collapsed : W.Visibility.Visible;
        Browse.Visibility = engine is null ? W.Visibility.Visible : W.Visibility.Collapsed;
        NextButton.IsEnabled = ready || editing;
    }
    async void SetupDriver(object sender, W.RoutedEventArgs e)
    {
        if (installing) return;
        installing = true; Browse.IsEnabled = DriverButton.IsEnabled = BackButton.IsEnabled = NextButton.IsEnabled = SkipButton.IsEnabled = false;
        DriverProgress.Visibility = W.Visibility.Visible;
        try
        {
            var progress = new Progress<SetupProgress>(value => { if (!installing) return; DriverDescription.Text = value.Message; DriverProgress.IsIndeterminate = value.Percent is null; if (value.Percent is double percent) DriverProgress.Value = percent; });
            if (EngineSetup.Find(draft.EnginePath) is null)
                await EngineSetup.Download(progress, cancellation.Token);
            await SetupDependencies.EnsureDriverAsync(progress, cancellation.Token);
            RefreshDriver();
        }
        catch (OperationCanceledException) { DriverDescription.Text = "Setup canceled. You can try again when you’re ready."; }
        catch (Exception error) { DriverDescription.Text = error.Message; DriverButton.Content = "Try again"; }
        finally { installing = false; Browse.IsEnabled = DriverButton.IsEnabled = BackButton.IsEnabled = NextButton.IsEnabled = SkipButton.IsEnabled = true; DriverProgress.Visibility = W.Visibility.Collapsed; }
    }
}
