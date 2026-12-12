using System.Windows;

namespace SharePrototype;

internal static class StudioEntry
{
    static System.Windows.Application CreateApplication()
    {
        var application = new System.Windows.Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        application.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/SharePrototype;component/src/Editor/StudioStyles.xaml", UriKind.Relative) });
        return application;
    }
    internal static int Run()
    {
        var application = CreateApplication();
        application.DispatcherUnhandledException += (_, e) =>
        {
            Program.Log(e.Exception.ToString());
            System.Windows.MessageBox.Show(e.Exception.Message, "Virtual Share", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        };
        return application.Run(new StudioWindow());
    }
    internal static int RunRenderTest()
    {
        // Exercise the real WPF/native host with an isolated settings directory.
        // Never start sharing or enable/install a virtual-display device.
        string directory = Path.Combine(AppContext.BaseDirectory, "checks", "studio-render");
        Environment.SetEnvironmentVariable("VIRTUAL_SHARE_DATA_DIR", directory);
        StudioStorage.Save(new StudioSettings { OnboardingComplete = true, CloseToTray = false });
        var application = CreateApplication();
        var window = new StudioWindow();
        int result = 1;
        window.Loaded += async (_, _) =>
        {
            var passed = new List<string>();
            try { await window.CheckRendering(passed); result = 0; }
            catch (Exception error) { Program.Log(error.ToString()); passed.Add("FAILED: " + error); }
            finally
            {
                File.WriteAllText(Path.Combine(directory, "result.json"), System.Text.Json.JsonSerializer.Serialize(new { Success = result == 0, Checks = passed }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                window.Close();
            }
        };
        application.Run(window);
        return result;
    }
}
