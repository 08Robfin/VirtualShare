using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace SharePrototype;

internal enum DisplayDriverState { Missing, Disabled, Ready }
internal sealed record SetupProgress(string Message, double? Percent);
internal static class SetupDependencies
{
    internal const string DriverVersion = "26.12.3";
    const string DownloadUrl = "https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/download/26.12.3/VirtualDisplayDriver-x64.Driver.Only.zip";
    internal static readonly IReadOnlyDictionary<string, string> DriverHashes = new Dictionary<string, string>
    {
        ["MttVDD.inf"] = "2CB2BBF71A3174BC37E5E12BE245EB8B767B6B3AAC0AB2B36DA55CCC61F943B9",
        ["MttVDD.cat"] = "EE3501E3120210E16CF198B57CAC55B23F4AD41A58F597199D99C47D6A5F5AC8",
        ["MttVDD.dll"] = "B0E39E6EA01171F1DCA7B047D09100400F40883CE6A4FE1B37EB80AC095D7828"
    };
    internal static DisplayDriverState DriverState()
    {
        if (Native.Adapters().Any(Native.IsVirtualAdapter)) return DisplayDriverState.Ready;
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\MikeTheTech\VirtualDisplayDriver");
        return key?.GetValue("VDDPATH") is string ? DisplayDriverState.Disabled : DisplayDriverState.Missing;
    }
    internal static void VerifyPackage(string directory)
    {
        foreach (var (file, expected) in DriverHashes)
        {
            string path = Path.Combine(directory, file);
            if (!File.Exists(path) || Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) != expected)
                throw new InvalidOperationException("The virtual-display download did not pass verification. Please try downloading it again.");
        }
        if (!File.Exists(Path.Combine(directory, "vdd_settings.xml"))) throw new InvalidOperationException("The driver settings template is missing.");
    }
    internal static async Task EnsureDriverAsync(IProgress<SetupProgress> progress, CancellationToken cancellation)
    {
        await CaptureRuntimeSetup.EnsureAsync(progress, cancellation);
        var state = DriverState();
        if (state is DisplayDriverState.Ready or DisplayDriverState.Disabled)
        {
            progress.Report(new("The driver is installed. Start sharing will prepare the screen when you need it.", 100));
            return;
        }
        string? package = null;
        if (state == DisplayDriverState.Missing)
        {
            package = Path.Combine(StudioStorage.Root, "downloads", "driver-" + DriverVersion);
            Directory.CreateDirectory(package);
            string bundled = Path.Combine(AppContext.BaseDirectory, "driver", "package");
            if (Directory.Exists(bundled))
            {
                VerifyPackage(bundled);
                foreach (string name in DriverHashes.Keys.Append("vdd_settings.xml")) File.Copy(Path.Combine(bundled, name), Path.Combine(package, name), true);
            }
            bool cached;
            try { VerifyPackage(package); cached = true; } catch { cached = false; }
            if (!cached)
            {
                progress.Report(new("Downloading the virtual-display driver…", 0));
                using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
                client.DefaultRequestHeaders.UserAgent.ParseAdd("VirtualShare-Setup/0.2");
                using var response = await client.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellation);
                response.EnsureSuccessStatusCode();
                long? total = response.Content.Headers.ContentLength;
                if (total > 20 * 1024 * 1024) throw new InvalidOperationException("The driver package was unexpectedly large.");
                using var memory = new MemoryStream();
                await using var input = await response.Content.ReadAsStreamAsync(cancellation);
                byte[] buffer = new byte[32 * 1024]; int read; long received = 0;
                while ((read = await input.ReadAsync(buffer, cancellation)) != 0)
                {
                    received += read;
                    if (received > 20 * 1024 * 1024) throw new InvalidOperationException("The driver package exceeded its size limit.");
                    await memory.WriteAsync(buffer.AsMemory(0, read), cancellation);
                    progress.Report(new("Downloading the virtual-display driver…", total > 0 ? 100.0 * received / total.Value : null));
                }
                memory.Position = 0;
                using var archive = new ZipArchive(memory, ZipArchiveMode.Read);
                // Extract only known filenames, never arbitrary ZIP paths.
                foreach (string name in DriverHashes.Keys.Append("vdd_settings.xml"))
                {
                    var entry = archive.Entries.SingleOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidOperationException("The driver package is incomplete.");
                    if (entry.Length > 10 * 1024 * 1024) throw new InvalidOperationException("A driver file exceeded its size limit.");
                    entry.ExtractToFile(Path.Combine(package, name), true);
                }
                VerifyPackage(package);
            }
            else progress.Report(new("Using the verified driver download…", 100));
        }
        cancellation.ThrowIfCancellationRequested();
        progress.Report(new("Approve the Windows administrator prompt to continue…", null));
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        start.ArgumentList.Add("--install-driver");
        start.ArgumentList.Add("--quiet-setup");
        if (package is not null) { start.ArgumentList.Add("--driver-package"); start.ArgumentList.Add(package); }
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Windows did not start the driver installer.");
        // Once installation starts, let the elevated helper finish its own cleanup.
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new InvalidOperationException("Windows could not finish driver setup. Details are in the driver-setup log. Try again or continue setup later.");
        if (DriverState() == DisplayDriverState.Missing) throw new InvalidOperationException("The driver is installed, but Windows may need a restart before it becomes available.");
        progress.Report(new("Your sharing screen is ready.", 100));
    }
}
