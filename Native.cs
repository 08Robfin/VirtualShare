using System.Runtime.InteropServices;
using System.ComponentModel;

namespace SharePrototype;

internal static class Native
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct Device
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct Mode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string name;
        public ushort specVersion, driverVersion, size, extra;
        public uint fields;
        public int x, y;
        public uint orientation, fixedOutput;
        public short color, duplex, yResolution, ttOption, collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string formName;
        public ushort logPixels;
        public uint bits, width, height, flags, frequency, icmMethod, icmIntent, mediaType, ditherType, reserved1, reserved2, panningWidth, panningHeight;
    }

    [StructLayout(LayoutKind.Sequential)] internal struct Point { public int x, y; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern bool EnumDisplayDevices(string? device, uint index, ref Device info, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern bool EnumDisplaySettings(string device, int index, ref Mode mode);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int ChangeDisplaySettingsEx(string device, ref Mode mode, IntPtr hwnd, uint flags, IntPtr parameter);
    [DllImport("user32.dll", EntryPoint = "ChangeDisplaySettingsExW", CharSet = CharSet.Unicode)] internal static extern int ApplyDisplaySettings(string? device, IntPtr mode, IntPtr hwnd, uint flags, IntPtr parameter);
    [DllImport("user32.dll")] internal static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll")] internal static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("dwmapi.dll")] internal static extern int DwmGetWindowAttribute(IntPtr hwnd, uint attribute, out uint value, uint size);
    [DllImport("dwmapi.dll")] internal static extern int DwmSetWindowAttribute(IntPtr hwnd, uint attribute, ref int value, uint size);
    [DllImport("user32.dll")] internal static extern IntPtr WindowFromPoint(Point point);

    internal sealed record Display(string Id, string Adapter, Rectangle Bounds, bool Primary)
    {
        public bool IsVirtual => Adapter.Contains("Virtual Display", StringComparison.OrdinalIgnoreCase) || Adapter.Contains("MttVDD", StringComparison.OrdinalIgnoreCase);
        public override string ToString() => $"{Id.Replace(@"\\.\", "")} — {Bounds.Width} × {Bounds.Height}{(Primary ? " (primary)" : "")}{(IsVirtual ? " [VIRTUAL]" : "")}";
    }

    internal static List<Display> Displays()
    {
        return Adapters().Where(d => (d.StateFlags & 1) != 0).Select(d =>
        {
            var mode = CurrentMode(d.DeviceName);
            return new Display(d.DeviceName, d.DeviceString, new Rectangle(mode.x, mode.y, (int)mode.width, (int)mode.height), (d.StateFlags & 4) != 0);
        }).Where(d => d.Bounds.Width > 0 && d.Bounds.Height > 0).ToList();
    }

    internal static List<Device> Adapters()
    {
        var adapters = new List<Device>();
        for (uint i = 0; ; i++)
        {
            var d = new Device { cb = Marshal.SizeOf<Device>() };
            if (!EnumDisplayDevices(null, i, ref d, 0)) break;
            if ((d.StateFlags & 8) == 0) adapters.Add(d); // Skip mirroring pseudo devices.
        }
        return adapters;
    }

    // Other drivers (Parsec, usbmmidd) also use "Virtual Display" in their friendly
    // names and expose many empty source slots. Only manage our installed driver.
    internal static bool IsVirtualAdapter(Device d) => string.Equals(d.DeviceID, @"Root\MttVDD", StringComparison.OrdinalIgnoreCase) || string.Equals(d.DeviceID, "MttVDD", StringComparison.OrdinalIgnoreCase);
    internal static List<Device> VirtualMonitors() => Adapters().Where(IsVirtualAdapter).Where(d => Monitors(d.DeviceName).Count > 0).ToList();
    internal static List<Device> Monitors(string adapter)
    {
        var monitors = new List<Device>();
        for (uint i = 0; ; i++)
        {
            var monitor = new Device { cb = Marshal.SizeOf<Device>() };
            if (!EnumDisplayDevices(adapter, i, ref monitor, 0)) break;
            monitors.Add(monitor);
        }
        return monitors;
    }

    internal static Rectangle CornerPlacement(IEnumerable<Rectangle> physical, Size output)
    {
        var screens = physical.ToArray();
        if (screens.Length == 0) throw new InvalidOperationException("No physical monitors found.");
        return new Rectangle(screens.Max(s => s.Right), screens.Min(s => s.Top) - output.Height, output.Width, output.Height);
    }

    internal static string ConnectVirtual(int width, int height)
    {
        var virtuals = VirtualMonitors().ToArray();
        if (virtuals.Length != 1) throw new InvalidOperationException(virtuals.Length == 0 ? "Install the virtual-display driver first." : "Multiple virtual displays found; this prototype requires exactly one.");
        var adapter = virtuals[0];
        var physical = Displays().Where(d => !d.IsVirtual).Select(d => d.Bounds).ToArray();
        var bounds = CornerPlacement(physical, new Size(width, height));
        Mode? supported = null;
        for (int index = 0; ; index++)
        {
            var candidate = new Mode { size = (ushort)Marshal.SizeOf<Mode>() };
            if (!EnumDisplaySettings(adapter.DeviceName, index, ref candidate)) break;
            if (candidate.width == width && candidate.height == height && candidate.frequency == 60) { supported = candidate; break; }
        }
        if (supported is null) throw new InvalidOperationException($"The driver has no {width} × {height} @ 60Hz mode.");
        var mode = supported.Value; mode.x = bounds.X; mode.y = bounds.Y;
        mode.fields = 0x20 | 0x40000 | 0x80000 | 0x100000 | 0x400000;
        // A disabled source must first be staged in the desktop topology, then
        // committed. CDS_TEST alone can reject an otherwise supported mode here.
        Program.Log($"Connecting {adapter.DeviceName}: {width}x{height} at {mode.x},{mode.y}, {mode.bits}bpp/{mode.frequency}Hz.");
        int result = ChangeDisplaySettingsEx(adapter.DeviceName, ref mode, IntPtr.Zero, 0x10000001, IntPtr.Zero);
        if (result != 0) throw new InvalidOperationException($"Could not prepare virtual screen (code {result}).");
        result = ApplyDisplaySettings(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
        if (result != 0) throw new InvalidOperationException($"Could not connect virtual screen (code {result}).");
        return adapter.DeviceName;
    }

    internal static Size ChooseVirtualResolution(Size requested)
    {
        var adapter = VirtualMonitors().FirstOrDefault();
        if (string.IsNullOrEmpty(adapter.DeviceName)) return requested;
        var available = new List<Size>();
        for (int index = 0; ; index++)
        {
            var mode = new Mode { size = (ushort)Marshal.SizeOf<Mode>() };
            if (!EnumDisplaySettings(adapter.DeviceName, index, ref mode)) break;
            if (mode.frequency == 60 && mode.width > 0 && mode.height > 0 && mode.height <= 1080)
                available.Add(new Size((int)mode.width, (int)mode.height));
        }
        if (available.Contains(requested) || available.Count == 0) return requested;
        // Existing installed drivers advertise a finite mode list. Choose the
        // closest shape automatically; the scene fits inside it without cropping.
        return available.Distinct().OrderBy(s => Math.Abs(Math.Log(((double)s.Width / s.Height) / ((double)requested.Width / requested.Height))))
            .ThenBy(s => Math.Abs((long)s.Width * s.Height - (long)requested.Width * requested.Height)).First();
    }

    internal static void DisconnectVirtual(string? id = null)
    {
        foreach (var adapter in Adapters().Where(d => IsVirtualAdapter(d) && (d.StateFlags & 1) != 0 && (id is null || d.DeviceName == id)))
        {
            var mode = new Mode { size = (ushort)Marshal.SizeOf<Mode>(), fields = 0x20 | 0x80000 | 0x100000 };
            int result = ChangeDisplaySettingsEx(adapter.DeviceName, ref mode, IntPtr.Zero, 1, IntPtr.Zero);
            if (result != 0) throw new InvalidOperationException($"Could not disconnect virtual screen (code {result}).");
        }
    }

    internal static Mode CurrentMode(string id)
    {
        var mode = new Mode { size = (ushort)Marshal.SizeOf<Mode>() };
        if (!EnumDisplaySettings(id, -1, ref mode)) throw new Win32Exception("Cannot read the display mode.");
        return mode;
    }

    internal static void SetResolution(string id, int width, int height)
    {
        var m = CurrentMode(id);
        m.width = (uint)width; m.height = (uint)height;
        m.fields = 0x80000 | 0x100000;
        int result = ChangeDisplaySettingsEx(id, ref m, IntPtr.Zero, 2, IntPtr.Zero); // CDS_TEST
        if (result != 0) throw new InvalidOperationException($"Driver does not accept {width} × {height} (code {result}). Run the driver setup or choose an available mode.");
        result = ChangeDisplaySettingsEx(id, ref m, IntPtr.Zero, 0, IntPtr.Zero);
        if (result != 0) throw new InvalidOperationException($"Display mode change failed (code {result}).");
    }

    internal static Point ClosestPhysical(Point p, IReadOnlyList<Rectangle> physical)
    {
        var best = p; long distance = long.MaxValue;
        foreach (var b in physical)
        {
            int x = Math.Clamp(p.x, b.Left, b.Right - 1), y = Math.Clamp(p.y, b.Top, b.Bottom - 1);
            long dx = (long)x - p.x, dy = (long)y - p.y, d = dx * dx + dy * dy;
            if (d < distance) { distance = d; best = new Point { x = x, y = y }; }
        }
        return best;
    }
}
