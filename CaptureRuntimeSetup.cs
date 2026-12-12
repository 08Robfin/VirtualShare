using System.Diagnostics;
using System.Net.Http;
using Microsoft.Win32;

namespace SharePrototype;

internal static class CaptureRuntimeSetup
{
    internal static bool IsInstalled()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64");
        if (key?.GetValue("Installed") is int value && value == 1) return true;
        // The UMDF display driver also needs the shared runtime. An app-local
        // copy used by the capture DLLs alone does not satisfy driver setup.
        string shared = Environment.GetFolderPath(Environment.SpecialFolder.System);
        return File.Exists(Path.Combine(shared, "vcruntime140.dll")) && File.Exists(Path.Combine(shared, "msvcp140.dll"));
    }
    internal static async Task EnsureAsync(IProgress<SetupProgress> progress, CancellationToken cancellation)
    {
        if (IsInstalled()) return;
        string bundled = Path.Combine(AppContext.BaseDirectory, "dependencies", "vc_redist.x64.exe");
        string installer = File.Exists(bundled) ? bundled : Path.Combine(StudioStorage.Root, "downloads", "vc_redist.x64.exe");
        if (!File.Exists(installer))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(installer)!);
            progress.Report(new("Downloading the Microsoft graphics runtime…", null));
            using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            using var response = await client.GetAsync("https://aka.ms/vs/17/release/vc_redist.x64.exe", HttpCompletionOption.ResponseHeadersRead, cancellation);
            response.EnsureSuccessStatusCode();
            string temporary = installer + ".download";
            try
            {
                await using var input = await response.Content.ReadAsStreamAsync(cancellation);
                await using (var file = File.Create(temporary))
                {
                    byte[] buffer = new byte[64 * 1024]; long received = 0; int count;
                    while ((count = await input.ReadAsync(buffer, cancellation)) > 0)
                    {
                        received += count;
                        if (received > 100 * 1024 * 1024) throw new InvalidOperationException("The runtime download exceeded its size limit.");
                        await file.WriteAsync(buffer.AsMemory(0, count), cancellation);
                    }
                }
                NativeSignature.VerifyMicrosoftInstaller(temporary);
                File.Move(temporary, installer, true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        try { NativeSignature.VerifyMicrosoftInstaller(installer); }
        catch
        {
            if (!installer.Equals(bundled, StringComparison.OrdinalIgnoreCase) && File.Exists(installer)) File.Delete(installer);
            throw;
        }
        cancellation.ThrowIfCancellationRequested();
        progress.Report(new("Approve Windows to install the Microsoft graphics runtime…", null));
        var start = new ProcessStartInfo(installer) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        start.ArgumentList.Add("/install"); start.ArgumentList.Add("/quiet"); start.ArgumentList.Add("/norestart");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Windows could not start the runtime installer.");
        await process.WaitForExitAsync();
        if (process.ExitCode is not (0 or 3010 or 1638)) throw new InvalidOperationException("The Microsoft graphics runtime could not be installed. Try setup again later.");
    }
}
