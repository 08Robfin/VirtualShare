using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Microsoft.Win32;

namespace SharePrototype;

internal static class DriverSetup
{
    [StructLayout(LayoutKind.Sequential)] struct DeviceInfo { public uint size; public Guid classGuid; public uint instance; public UIntPtr reserved; }
    [StructLayout(LayoutKind.Sequential)] struct PropertyChange { public uint HeaderSize, Function, State, Scope, Profile; }
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] static extern bool SetupDiSetClassInstallParams(IntPtr set, ref DeviceInfo device, ref PropertyChange parameters, uint size);
    [DllImport("cfgmgr32.dll")] static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint instance, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiCreateDeviceInfoList(ref Guid guid, IntPtr parent);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetupDiCreateDeviceInfo(IntPtr set, string name, ref Guid guid, string description, IntPtr parent, uint flags, ref DeviceInfo info);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetupDiSetDeviceRegistryProperty(IntPtr set, ref DeviceInfo info, uint property, byte[] buffer, uint size);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiCallClassInstaller(uint function, IntPtr set, ref DeviceInfo info);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr SetupDiGetClassDevs(ref Guid guid, string? enumerator, IntPtr parent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref DeviceInfo info);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetupDiGetDeviceRegistryProperty(IntPtr set, ref DeviceInfo info, uint property, out uint type, byte[] buffer, uint size, out uint required);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetupDiGetDeviceInstanceId(IntPtr set, ref DeviceInfo info, StringBuilder value, uint size, out uint required);
    [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool UpdateDriverForPlugAndPlayDevices(IntPtr parent, string hardwareId, string inf, uint flags, out bool reboot);
    internal static int Install()
    {
        Directory.CreateDirectory(StudioStorage.Root);
        string logPath = Path.Combine(StudioStorage.Root, "driver-setup.log");
        bool quiet = Environment.GetCommandLineArgs().Contains("--quiet-setup");
        void Log(string message) => File.AppendAllText(logPath, $"{DateTimeOffset.Now:O} {message}\n");
        IntPtr set = (IntPtr)(-1); DeviceInfo info = new() { size = (uint)Marshal.SizeOf<DeviceInfo>() }; bool registered = false, installed = false, configCreated = false;
        try
        {
            Log("Starting driver setup.");
            using var identity = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) throw new InvalidOperationException("Run driver setup as administrator.");
            string package = FindPackage(), inf = Path.Combine(package, "MttVDD.inf");
            if (!File.Exists(inf)) throw new FileNotFoundException("Official driver package is missing.", inf);
            foreach (var (file, expected) in new[] {
                ("MttVDD.inf", "2CB2BBF71A3174BC37E5E12BE245EB8B767B6B3AAC0AB2B36DA55CCC61F943B9"),
                ("MttVDD.cat", "EE3501E3120210E16CF198B57CAC55B23F4AD41A58F597199D99C47D6A5F5AC8"),
                ("MttVDD.dll", "B0E39E6EA01171F1DCA7B047D09100400F40883CE6A4FE1B37EB80AC095D7828") })
                if (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(package, file)))) != expected)
                    throw new InvalidOperationException("Official package checksum mismatch: " + file);
            var signature = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            signature.ArgumentList.Add("-NoProfile"); signature.ArgumentList.Add("-NonInteractive"); signature.ArgumentList.Add("-Command");
            signature.ArgumentList.Add("$ErrorActionPreference='Stop'; foreach ($f in @($env:SHARE_DRIVER_CAT,$env:SHARE_DRIVER_DLL)) { $s=Get-AuthenticodeSignature -LiteralPath $f; if ($s.Status -ne 'Valid' -or $s.SignerCertificate.Thumbprint -ne '3CF8CF26D8BA266C3A483AB7D26D4A818E317D76') { throw 'Official driver signature check failed' } }");
            signature.Environment["SHARE_DRIVER_CAT"] = Path.Combine(package, "MttVDD.cat"); signature.Environment["SHARE_DRIVER_DLL"] = Path.Combine(package, "MttVDD.dll");
            using (var p = Process.Start(signature)!) { string stdout = p.StandardOutput.ReadToEnd(), stderr = p.StandardError.ReadToEnd(); p.WaitForExit(); if (p.ExitCode != 0) throw new InvalidOperationException(stdout + stderr); }
            // Never replace a pre-existing installation/configuration owned by another app.
            using (var existing = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\MikeTheTech\VirtualDisplayDriver"))
                if (existing is not null) throw new InvalidOperationException("A driver configuration already exists. Use its own control app to add a display and 3840 × 1080 mode; this setup will not overwrite it.");
            if (Native.Displays().Any(d => d.IsVirtual)) throw new InvalidOperationException("A virtual display already exists. Refresh the prototype's display list instead.");
            string configDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "VirtualShare", "DisplayDriver");
            Directory.CreateDirectory(configDir);
            var xml = XDocument.Load(Path.Combine(package, "vdd_settings.xml"));
            xml.Root!.Element("monitors")!.Element("count")!.Value = "1";
            var modes = xml.Root.Element("resolutions")!; modes.RemoveNodes();
            foreach (var dimensions in new[] { (1280, 720), (1920, 1080), (2560, 1080), (2880, 1080), (3840, 1080), (5760, 1080), (7680, 1080), (3840, 2160) })
                modes.Add(new XElement("resolution", new XElement("width", dimensions.Item1), new XElement("height", dimensions.Item2), new XElement("refresh_rate", 60)));
            xml.Root.Element("global")!.ReplaceNodes(new XElement("g_refresh_rate", 60));
            xml.Save(Path.Combine(configDir, "vdd_settings.xml"));
            using (var key = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\MikeTheTech\VirtualDisplayDriver")) key.SetValue("VDDPATH", configDir, RegistryValueKind.String);
            configCreated = true;
            Log("Verified signatures; configured one display with 1920×1080, 2560×1080, 3840×1080 and 3840×2160 modes.");
            var guid = new Guid("4d36e968-e325-11ce-bfc1-08002be10318"); set = SetupDiCreateDeviceInfoList(ref guid, IntPtr.Zero);
            Check(set != (IntPtr)(-1), "Create device list");
            Check(SetupDiCreateDeviceInfo(set, "Display", ref guid, "Virtual Share Prototype Display", IntPtr.Zero, 1, ref info), "Create device");
            byte[] ids = Encoding.Unicode.GetBytes("Root\\MttVDD\0\0");
            Check(SetupDiSetDeviceRegistryProperty(set, ref info, 1, ids, (uint)ids.Length), "Set hardware ID");
            Check(SetupDiCallClassInstaller(0x19, set, ref info), "Register display device"); registered = true;
            Check(UpdateDriverForPlugAndPlayDevices(IntPtr.Zero, "Root\\MttVDD", inf, 0, out bool reboot), "Install signed driver"); installed = true;
            Log("Driver installed. Reboot requested: " + reboot);
            // Installation may connect the initial monitor. Leave it disconnected
            // until the user chooses Start sharing in the editor.
            Native.DisconnectVirtual();
            if (DisableInstalled() != 0) throw new InvalidOperationException("The driver was installed, but Windows could not finish removing the setup screen. Check the driver-setup log.");
            if (!quiet) MessageBox.Show("Virtual-display driver installed.\n\nReturn to the editor to start sharing.\n\n" + (reboot ? "Windows requests a restart before use." : "No restart was requested."), "Driver setup");
            return 0;
        }
        catch (Exception e)
        {
            Log(e.ToString());
            if (registered && !installed) { SetupDiCallClassInstaller(5, set, ref info); Log("Removed the incomplete device."); }
            if (configCreated && !installed) Registry.LocalMachine.DeleteSubKey(@"SOFTWARE\MikeTheTech\VirtualDisplayDriver", false);
            if (!quiet) MessageBox.Show(e.Message + "\n\nDetails: " + logPath, "Driver setup failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        finally { if (set != (IntPtr)(-1)) SetupDiDestroyDeviceInfoList(set); }
    }
    static string FindPackage()
    {
        string[] args = Environment.GetCommandLineArgs();
        int option = Array.IndexOf(args, "--driver-package");
        if (option >= 0)
        {
            if (option + 1 >= args.Length) throw new InvalidOperationException("A driver package path is required.");
            string chosen = Path.GetFullPath(args[option + 1]); SetupDependencies.VerifyPackage(chosen); return chosen;
        }
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            string candidate = Path.Combine(directory.FullName, "driver", "package");
            if (File.Exists(Path.Combine(candidate, "MttVDD.inf"))) return candidate;
        }
        throw new FileNotFoundException("The virtual-display driver is missing. Download it from the app's setup screen.");
    }
    internal static int EnableInstalled() => SetInstalledEnabled(true);
    internal static int DisableInstalled() => SetInstalledEnabled(false);
    static int SetInstalledEnabled(bool enabled)
    {
        Directory.CreateDirectory(StudioStorage.Root);
        string log = Path.Combine(StudioStorage.Root, "driver-setup.log");
        IntPtr devices = (IntPtr)(-1);
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) throw new InvalidOperationException("Administrator approval is required to change the display device state.");
            var guid = new Guid("4d36e968-e325-11ce-bfc1-08002be10318");
            devices = SetupDiGetClassDevs(ref guid, null, IntPtr.Zero, 2);
            Check(devices != (IntPtr)(-1), "Find installed display driver");
            string? instance = null;
            DeviceInfo selectedDevice = default;
            for (uint index = 0; ; index++)
            {
                var info = new DeviceInfo { size = (uint)Marshal.SizeOf<DeviceInfo>() };
                if (!SetupDiEnumDeviceInfo(devices, index, ref info)) break;
                byte[] ids = new byte[4096];
                if (!SetupDiGetDeviceRegistryProperty(devices, ref info, 1, out _, ids, (uint)ids.Length, out _)) continue;
                if (!Encoding.Unicode.GetString(ids).Split('\0').Any(s => s.Equals(@"Root\MttVDD", StringComparison.OrdinalIgnoreCase))) continue;
                var id = new StringBuilder(512);
                Check(SetupDiGetDeviceInstanceId(devices, ref info, id, 512, out _), "Read display device identity");
                if (instance is not null) throw new InvalidOperationException("More than one MttVDD device is installed. Resolve the duplicate installation in Device Manager first.");
                instance = id.ToString();
                selectedDevice = info;
            }
            if (instance is null)
            {
                if (!enabled) return 0;
                throw new InvalidOperationException("The installed virtual-display device could not be found.");
            }
            uint stateResult = CM_Get_DevNode_Status(out _, out uint problem, selectedDevice.instance, 0);
            bool alreadyDisabled = stateResult == 0 && problem == 22;
            void Change(uint scope)
            {
                var change = new PropertyChange { HeaderSize = 8, Function = 0x12, State = enabled ? 1u : 2u, Scope = scope, Profile = 0 };
                Check(SetupDiSetClassInstallParams(devices, ref selectedDevice, ref change, (uint)Marshal.SizeOf<PropertyChange>()), "Prepare virtual-screen device state");
                Check(SetupDiCallClassInstaller(0x12, devices, ref selectedDevice), enabled ? "Enable virtual-screen device" : "Disable virtual-screen device");
            }
            if (enabled || !alreadyDisabled)
            {
                // Follow the device class/co-installer path on the hardware-ID
                // verified node. Do not interpret command-line utility output.
                if (enabled) Change(1); // DICS_FLAG_GLOBAL
                Change(2); // DICS_FLAG_CONFIGSPECIFIC, current profile
            }
            var stateTimer = Stopwatch.StartNew();
            bool stateReady;
            do
            {
                stateResult = CM_Get_DevNode_Status(out _, out problem, selectedDevice.instance, 0);
                stateReady = stateResult == 0 && (enabled ? problem == 0 : problem == 22);
                if (!stateReady) Thread.Sleep(75);
            } while (!stateReady && stateTimer.Elapsed.TotalSeconds < 6);
            File.AppendAllText(log, $"{DateTimeOffset.Now:O} {(enabled ? "Enable" : "Disable")} {instance}: CM result={stateResult}, problem={problem}\n");
            if (!stateReady) throw new InvalidOperationException(problem == 14 ? "Windows needs a restart before the sharing screen can be used." : "Windows did not finish changing the sharing-screen device state.");
            if (!enabled)
            {
                var timer = Stopwatch.StartNew();
                while (Native.Adapters().Any(Native.IsVirtualAdapter) && timer.Elapsed.TotalSeconds < 3) Thread.Sleep(75);
                if (Native.Adapters().Any(Native.IsVirtualAdapter)) throw new InvalidOperationException("Windows still exposes the virtual-display device after disabling it.");
            }
            return 0;
        }
        catch (Exception error) { File.AppendAllText(log, error + "\n"); return 1; }
        finally { if (devices != (IntPtr)(-1)) SetupDiDestroyDeviceInfoList(devices); }
    }
    internal static int CheckDeviceCycle()
    {
        bool enabled = false, disabled = false;
        try { enabled = EnableInstalled() == 0; }
        finally
        {
            disabled = DisableInstalled() == 0;
            string directory = Path.Combine(AppContext.BaseDirectory, "checks"); Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "device-cycle.json"), System.Text.Json.JsonSerializer.Serialize(new { Enabled = enabled, Disabled = disabled, Success = enabled && disabled }));
        }
        return enabled && disabled ? 0 : 1;
    }
    static void Check(bool result, string action)
    {
        if (!result) { int code = Marshal.GetLastWin32Error(); throw new Win32Exception(code, $"{action}: {new Win32Exception(code).Message} (code {code})"); }
    }
}
