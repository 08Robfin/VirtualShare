using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace SharePrototype;

// A narrowly scoped, per-sharing-session helper owns the enabled device.
// Only the verified Root\MttVDD hardware ID can be changed by DriverSetup.
// No service, scheduled task, startup entry, or arbitrary-command IPC is created.
// The elevated process disables the device when Stop is signaled OR the editor
// exits unexpectedly. These paths must be tested before claiming full removal.
internal sealed class DisplayDeviceLease : IDisposable
{
    internal sealed record Status(bool Ready, int ExitCode, string Message);
    readonly string id = Guid.NewGuid().ToString("N");
    readonly EventWaitHandle stop;
    Process? helper;
    bool disposed;
    string StatusPath => Path.Combine(StudioStorage.Root, "display-leases", id + ".json");
    static string EventName(string id) => @"Local\VirtualShare-DisplayStop-" + id;

    DisplayDeviceLease() => stop = new EventWaitHandle(false, EventResetMode.ManualReset, EventName(id));
    internal static async Task<DisplayDeviceLease> BeginAsync(CancellationToken cancellation)
    {
        var lease = new DisplayDeviceLease();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(lease.StatusPath)!);
            using var owner = Process.GetCurrentProcess();
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            start.ArgumentList.Add("--display-lease"); start.ArgumentList.Add(lease.id);
            start.ArgumentList.Add("--owner-pid"); start.ArgumentList.Add(owner.Id.ToString(CultureInfo.InvariantCulture));
            start.ArgumentList.Add("--owner-start"); start.ArgumentList.Add(owner.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture));
            // Process.Start may wait for the UAC choice. It does not block the
            // WPF dispatcher, and a canceled startup still signals cleanup.
            lease.helper = await Task.Run(() => Process.Start(start), CancellationToken.None)
                ?? throw new InvalidOperationException("Windows did not start virtual-screen control.");
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed.TotalSeconds < 45)
            {
                cancellation.ThrowIfCancellationRequested();
                if (File.Exists(lease.StatusPath))
                {
                    Status? status;
                    try { status = JsonSerializer.Deserialize<Status>(await File.ReadAllTextAsync(lease.StatusPath, cancellation)); }
                    catch (IOException) { status = null; }
                    if (status?.Ready == true) return lease;
                    if (status is not null && status.ExitCode != 0) throw new InvalidOperationException(status.Message);
                }
                if (lease.helper.HasExited) throw new InvalidOperationException("Windows could not enable the virtual-screen device. Check setup in Settings.");
                await Task.Delay(150, cancellation);
            }
            throw new TimeoutException("Windows took too long to prepare the virtual screen. Stop sharing and try again.");
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        { lease.Dispose(); throw new OperationCanceledException("Windows approval was canceled.", error, cancellation); }
        catch
        {
            try { lease.Dispose(); } catch (Exception cleanup) { Program.Log(cleanup.ToString()); }
            throw;
        }
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try
        {
            stop.Set();
            if (helper is not null)
            {
                if (!helper.WaitForExit(15000)) throw new InvalidOperationException("Windows is still removing the virtual screen. Its cleanup helper remains active.");
                if (helper.ExitCode != 0) throw new InvalidOperationException("The virtual-screen device could not be fully disabled. Check the driver-setup log.");
            }
        }
        finally
        {
            helper?.Dispose(); stop.Dispose();
            try { if (File.Exists(StatusPath)) File.Delete(StatusPath); } catch (IOException) { }
        }
    }

    internal static int RunHelper(string[] args)
    {
        string? id = null; string? statusPath = null;
        bool deviceTouched = false;
        int result = 1;
        try
        {
            string Argument(string name)
            {
                int index = Array.IndexOf(args, name);
                if (index < 0 || index + 1 >= args.Length) throw new InvalidOperationException("Missing display-control argument.");
                return args[index + 1];
            }
            id = Argument("--display-lease");
            if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidOperationException("Invalid display-control session.");
            int ownerId = int.Parse(Argument("--owner-pid"), CultureInfo.InvariantCulture);
            long startTicks = long.Parse(Argument("--owner-start"), CultureInfo.InvariantCulture);
            using var owner = Process.GetProcessById(ownerId);
            if (owner.HasExited || owner.StartTime.ToUniversalTime().Ticks != startTicks ||
                !string.Equals(owner.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The requesting editor is no longer running.");
            using var stop = EventWaitHandle.OpenExisting(EventName(id));
            statusPath = Path.Combine(StudioStorage.Root, "display-leases", id + ".json");
            Directory.CreateDirectory(Path.GetDirectoryName(statusPath)!);
            if (stop.WaitOne(0) || owner.HasExited) return 0;
            deviceTouched = true;
            int enabled = DriverSetup.EnableInstalled();
            if (enabled != 0) throw new InvalidOperationException("Windows could not enable the sharing-screen device. Check setup in Settings.");
            WriteStatus(statusPath, new Status(true, 0, "Ready"));
            while (!stop.WaitOne(300) && !owner.HasExited) { }
            result = 0;
        }
        catch (Exception error)
        {
            Program.Log(error.ToString());
            if (statusPath is not null) { try { WriteStatus(statusPath, new Status(false, 1, error.Message)); } catch { } }
        }
        finally
        {
            if (deviceTouched && DriverSetup.DisableInstalled() != 0) result = 1;
        }
        return result;
    }
    static void WriteStatus(string path, Status status)
    {
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(status));
        File.Move(temporary, path, true);
    }
}
