using System.Runtime.InteropServices;
using FogBackup.Models;

namespace FogBackup.Services;

// The PC's screen: which connector (HDMI, DisplayPort...) and which graphics
// card Windows displays on. Read-only, no administrator rights needed
// (QueryDisplayConfig API).
//
// Why (0.6.6): the FOS Linux kernel took over the display with its own driver
// and could switch off the connector the BIOS used (a PC with HDMI and
// DisplayPort, KVM on HDMI: "no signal" for the whole backup). FOG now starts
// FOS with "nomodeset" (FOG_KERNEL_ARGS): the screen stays the one the
// firmware chose. This check tells on which screen to watch the backup, and
// warns when the firmware may pick another one than Windows. Never blocking.
public static class DisplayInspector
{
    public sealed record Display(string Connector, string Gpu, string Monitor, bool Physical);

    // The connector is in the title: the home screen shows the detail only for
    // an orange or red check (otherwise as a tooltip)
    public static ReadinessCheck Check()
    {
        const string note = "The backup screens appear where the BIOS appears";
        List<Display> displays;
        try
        {
            displays = ReadActiveDisplays();
        }
        catch (Exception e)
        {
            return new("display", "Screen", CheckState.Unknown, e.Message);
        }

        var physical = displays.Where(d => d.Physical).ToList();
        if (physical.Count == 0)
            return new("display", "Screen", CheckState.Warning,
                displays.Count == 0
                    ? "No screen detected: the backup screens cannot be watched on this PC"
                    : "Only a virtual or wireless screen: the backup screens appear only on a cable-connected screen");

        // "HDMI on Intel(R) UHD Graphics 630"
        if (physical.Count == 1)
            return new("display", $"Screen: {OnGpu(physical[0])}", CheckState.Ok, $"{WithMonitor(physical[0])}. {note}");

        var list = string.Join("; ", physical.Select(d => WithMonitor(d)));
        var gpus = physical.Select(d => d.Gpu).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (gpus.Count == 1)
            return new("display", $"Screens: {physical.Count} on {GpuName(gpus[0])}", CheckState.Ok,
                $"{list}. {note}, often a single one");

        // Screens on two graphics cards: the firmware may display on another
        // one than expected
        return new("display", $"Screens: {physical.Count} on {gpus.Count} graphics cards", CheckState.Warning,
            $"{list}. {note}: check which one shows the BIOS");
    }

    static string GpuName(string gpu) => string.IsNullOrEmpty(gpu) ? "an unknown graphics card" : gpu;

    static string OnGpu(Display d) => string.IsNullOrEmpty(d.Gpu) ? d.Connector : $"{d.Connector} on {d.Gpu}";

    // "HDMI on Intel(R) UHD Graphics 630 (NanoKVM)"
    static string WithMonitor(Display d) =>
        string.IsNullOrWhiteSpace(d.Monitor) ? OnGpu(d) : $"{OnGpu(d)} ({d.Monitor.Trim()})";

    // One item per active source → screen path
    public static List<Display> ReadActiveDisplays()
    {
        const uint QdcOnlyActivePaths = 2;
        int err;
        DisplayConfigPathInfo[] paths;
        uint pathCount, modeCount;
        // ERROR_INSUFFICIENT_BUFFER (122): the configuration changed between
        // the two calls, try again
        do
        {
            err = GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out pathCount, out modeCount);
            if (err != 0) throw new InvalidOperationException($"GetDisplayConfigBufferSizes failed ({err})");
            paths = new DisplayConfigPathInfo[pathCount];
            var modes = new DisplayConfigModeInfo[modeCount];
            err = QueryDisplayConfig(QdcOnlyActivePaths, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
        } while (err == 122);
        if (err != 0) throw new InvalidOperationException($"QueryDisplayConfig failed ({err})");

        var gpuByDevice = ReadGpuNames();
        var result = new List<Display>();
        for (var i = 0; i < pathCount; i++)
        {
            var p = paths[i];
            var target = new DisplayConfigTargetDeviceName();
            target.Header.Type = 2; // DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME
            target.Header.Size = (uint)Marshal.SizeOf<DisplayConfigTargetDeviceName>();
            target.Header.AdapterId = p.TargetInfo.AdapterId;
            target.Header.Id = p.TargetInfo.Id;
            var monitor = DisplayConfigGetDeviceInfo(ref target) == 0 ? target.MonitorFriendlyDeviceName ?? "" : "";

            var source = new DisplayConfigSourceDeviceName();
            source.Header.Type = 1; // DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME
            source.Header.Size = (uint)Marshal.SizeOf<DisplayConfigSourceDeviceName>();
            source.Header.AdapterId = p.SourceInfo.AdapterId;
            source.Header.Id = p.SourceInfo.Id;
            var gpu = DisplayConfigGetDeviceInfo(ref source) == 0
                && source.ViewGdiDeviceName is { } gdi
                && gpuByDevice.TryGetValue(gdi, out var name) ? name : "";

            var (connector, physical) = ConnectorName(p.TargetInfo.OutputTechnology);
            result.Add(new Display(connector, gpu, monitor, physical));
        }
        return result;
    }

    // DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY → connector name, and whether it is
    // a real video connector (one a firmware can light up)
    static (string, bool) ConnectorName(uint tech) => tech switch
    {
        0 => ("VGA", true),
        4 => ("DVI", true),
        5 => ("HDMI", true),
        10 => ("DisplayPort", true),
        11 => ("built-in screen (eDP)", true),
        6 => ("built-in screen (LVDS)", true),
        0x80000000 => ("built-in screen", true),
        1 or 2 or 3 or 8 or 9 => ("analog TV output", true),
        18 => ("DisplayPort over USB-C", true),
        12 or 13 => ("UDI", true),
        15 => ("wireless screen (Miracast)", false),
        16 => ("USB screen", false),
        17 => ("virtual screen", false),
        _ => ("unknown output", false),
    };

    // "\\.\DISPLAY1" → "Intel(R) UHD Graphics 630"
    static Dictionary<string, string> ReadGpuNames()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var dd = new DisplayDevice { Cb = Marshal.SizeOf<DisplayDevice>() };
        for (uint i = 0; EnumDisplayDevices(null, i, ref dd, 0); i++)
        {
            if (!string.IsNullOrEmpty(dd.DeviceName))
                map[dd.DeviceName] = (dd.DeviceString ?? "").Trim();
            dd = new DisplayDevice { Cb = Marshal.SizeOf<DisplayDevice>() };
        }
        return map;
    }

    // ------------------------------------------------------------ interop

    [StructLayout(LayoutKind.Sequential)]
    struct Luid { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    struct DisplayConfigPathSourceInfo
    {
        public Luid AdapterId;
        public uint Id;
        public uint ModeInfoIdx;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DisplayConfigPathTargetInfo
    {
        public Luid AdapterId;
        public uint Id;
        public uint ModeInfoIdx;
        public uint OutputTechnology;
        public uint Rotation;
        public uint Scaling;
        public uint RefreshNumerator;
        public uint RefreshDenominator;
        public uint ScanLineOrdering;
        public int TargetAvailable;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DisplayConfigPathInfo
    {
        public DisplayConfigPathSourceInfo SourceInfo;
        public DisplayConfigPathTargetInfo TargetInfo;
        public uint Flags;
    }

    // Content not needed here: only the size (64 bytes) matters
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    struct DisplayConfigModeInfo { public uint InfoType; }

    [StructLayout(LayoutKind.Sequential)]
    struct DisplayConfigDeviceInfoHeader
    {
        public uint Type;
        public uint Size;
        public Luid AdapterId;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DisplayConfigSourceDeviceName
    {
        public DisplayConfigDeviceInfoHeader Header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string ViewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DisplayConfigTargetDeviceName
    {
        public DisplayConfigDeviceInfoHeader Header;
        public uint Flags;
        public uint OutputTechnology;
        public ushort EdidManufactureId;
        public ushort EdidProductCodeId;
        public uint ConnectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string MonitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string MonitorDevicePath;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DisplayDevice
    {
        public int Cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [DllImport("user32.dll")]
    static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, [Out] DisplayConfigPathInfo[] pathArray,
        ref uint numModeInfoArrayElements, [Out] DisplayConfigModeInfo[] modeInfoArray, IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    static extern int DisplayConfigGetDeviceInfo(ref DisplayConfigSourceDeviceName requestPacket);

    [DllImport("user32.dll")]
    static extern int DisplayConfigGetDeviceInfo(ref DisplayConfigTargetDeviceName requestPacket);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DisplayDevice lpDisplayDevice, uint dwFlags);
}
