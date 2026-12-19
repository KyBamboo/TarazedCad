using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace TarazedCad.Platform.Win32;

/// <summary>Which graphics card Windows should run a program on, on a computer with more than one.</summary>
public enum GraphicsCardChoice
{
    /// <summary>Windows decides (the default: nothing is asked for).</summary>
    Any,
    /// <summary>The one Windows counts as power saving: the processor's own graphics, usually.</summary>
    PowerSaving,
    /// <summary>The one Windows counts as high performance: the separate graphics card, usually.</summary>
    HighPerformance,
}

/// <summary>
/// Asking Windows to run this program on one graphics card or the other (Settings → Graphics card).
/// </summary>
/// <remarks>
/// <para>
/// TarazedCad draws with OpenGL, and OpenGL has no way for a program to pick a graphics card: it is given the one
/// Windows and the drivers put the program on when it starts. What Windows offers is a preference kept per program,
/// the same one its own Settings → System → Display → Graphics page writes: a text value named after the program's
/// full path under HKEY_CURRENT_USER\Software\Microsoft\DirectX\UserGpuPreferences, "GpuPreference=1;" for power
/// saving, "2" for high performance, "0" (or no value) for Windows' own choice. It is read when the program starts,
/// so a change takes a restart; <see cref="Store"/> writes it and the program starts itself again.
/// </para>
/// <para>
/// Only those two are on offer, whatever the number of cards: which card is "power saving" and which "high
/// performance" is Windows' own judgement (<see cref="ByPreference"/> asks it for their names). Whether a program
/// that draws with OpenGL is moved is up to the drivers: on a laptop whose screen can be driven by either card it
/// is; on a desktop with a monitor on each card OpenGL runs on the card the window's monitor is plugged into,
/// whatever is asked. So the card TarazedCad is running on is shown beside the choice.
/// </para>
/// <para>
/// Nothing here has been run on a computer with two graphics cards (none was to hand). The registry value is the
/// documented one. The names of the cards by preference come from DXGI through raw interface calls, which a mistake
/// in would crash the process: so they are asked for in a separate short-lived process (TarazedCad.exe --gpu-names),
/// and if that fails the choices are shown without names.
/// </para>
/// </remarks>
public static unsafe class GraphicsCards
{
    public static bool IsSupported => OperatingSystem.IsWindows();

    private const string KeyPath = @"Software\Microsoft\DirectX\UserGpuPreferences";
    private static readonly IntPtr CurrentUser = unchecked((IntPtr)(int)0x80000001);
    private const int KeyRead = 0x20019, KeyWrite = 0x20006, Text = 1;

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int RegCreateKeyExW(IntPtr key, string subKey, int reserved, IntPtr cls, int options, int access, IntPtr security, out IntPtr result, out int disposition);
    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int RegOpenKeyExW(IntPtr key, string subKey, int options, int access, out IntPtr result);
    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int RegQueryValueExW(IntPtr key, string name, IntPtr reserved, out int type, byte[]? data, ref int size);
    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int RegSetValueExW(IntPtr key, string name, int reserved, int type, byte[] data, int size);
    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern int RegCloseKey(IntPtr key);

    /// <summary>The whole text Windows keeps for a program ("GpuPreference=2;AutoHDREnable=1;"), or null when it keeps none.</summary>
    private static string? Read(string program)
    {
        if (!IsSupported || RegOpenKeyExW(CurrentUser, KeyPath, 0, KeyRead, out var key) != 0) return null;
        try
        {
            int size = 0;
            if (RegQueryValueExW(key, program, IntPtr.Zero, out int type, null, ref size) != 0 || type != Text || size <= 0) return null;
            var data = new byte[size];
            if (RegQueryValueExW(key, program, IntPtr.Zero, out _, data, ref size) != 0) return null;
            return Encoding.Unicode.GetString(data, 0, size).TrimEnd('\0');
        }
        finally { RegCloseKey(key); }
    }

    /// <summary>What a preference text asks for.</summary>
    public static GraphicsCardChoice Parse(string? text)
    {
        foreach (var part in (text ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pair = part.Split('=', 2);
            if (pair.Length == 2 && pair[0].Trim().Equals("GpuPreference", StringComparison.OrdinalIgnoreCase))
                return pair[1].Trim() switch { "1" => GraphicsCardChoice.PowerSaving, "2" => GraphicsCardChoice.HighPerformance, _ => GraphicsCardChoice.Any };
        }
        return GraphicsCardChoice.Any;
    }

    /// <summary>A preference text with the graphics card part set and everything else in it (Auto HDR and the like) left as it was.</summary>
    public static string With(string? text, GraphicsCardChoice choice)
    {
        var parts = (text ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => !p.Split('=', 2)[0].Trim().Equals("GpuPreference", StringComparison.OrdinalIgnoreCase)).ToList();
        parts.Add("GpuPreference=" + (int)choice);
        return string.Join(";", parts) + ";";
    }

    /// <summary>What Windows has been asked for this program (by this setting or in Windows' own settings).</summary>
    public static GraphicsCardChoice Stored(string program) => Parse(Read(program));

    /// <summary>
    /// Asks Windows to run the program on that card from its next start. "Any" is written only over a preference
    /// that is there: a program nobody has chosen a card for is left out of Windows' list. False when it could not
    /// be written.
    /// </summary>
    public static bool Store(string program, GraphicsCardChoice choice)
    {
        if (!IsSupported) return false;
        string? had = Read(program);
        if (choice == GraphicsCardChoice.Any && had == null) return true;
        if (RegCreateKeyExW(CurrentUser, KeyPath, 0, IntPtr.Zero, 0, KeyRead | KeyWrite, IntPtr.Zero, out var key, out _) != 0) return false;
        try
        {
            var data = Encoding.Unicode.GetBytes(With(had, choice) + "\0");
            return RegSetValueExW(key, program, 0, Text, data, data.Length) == 0;
        }
        finally { RegCloseKey(key); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int EnumDisplayDevicesW(string? device, int index, ref DisplayDevice info, int flags);

    /// <summary>The graphics cards Windows lists, by name, each once (a card is listed once for every screen it can drive).</summary>
    public static List<string> Names()
    {
        var names = new List<string>();
        if (!IsSupported) return names;
        for (int i = 0; i < 64; i++)
        {
            var info = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            if (EnumDisplayDevicesW(null, i, ref info, 0) == 0) break;
            // (0x8: a mirroring driver, a remote-desktop or screen-capture pseudo card.)
            if ((info.StateFlags & 0x8) != 0 || string.IsNullOrWhiteSpace(info.DeviceString)) continue;
            if (!names.Contains(info.DeviceString)) names.Add(info.DeviceString);
        }
        return names;
    }

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(Guid* iid, void** factory);

    /// <summary>
    /// The card Windows would give a program that asks for power saving, and the one for high performance, by
    /// name (DXGI: IDXGIFactory6.EnumAdapterByGpuPreference; Windows 10 of spring 2018 and later). Null where it
    /// cannot say. Called only in a process of its own (see the class remarks).
    /// </summary>
    public static (string? PowerSaving, string? HighPerformance) ByPreference()
    {
        if (!IsSupported) return (null, null);
        // IDXGIFactory6 and IDXGIAdapter1.
        var factoryId = new Guid(0xc1b6694f, 0xff09, 0x44a9, 0xb0, 0x3c, 0x77, 0x90, 0x0a, 0x0a, 0x1d, 0x17);
        var adapterId = new Guid(0x29038f61, 0x3839, 0x4626, 0x91, 0xfd, 0x08, 0x68, 0x79, 0x01, 0x1a, 0x05);
        void* made = null;
        if (CreateDXGIFactory1(&factoryId, &made) < 0 || made == null) return (null, null);
        IntPtr factory = (IntPtr)made;
        try { return (Named(factory, 1, adapterId), Named(factory, 2, adapterId)); }
        finally { ((delegate* unmanaged[Stdcall]<void*, uint>)(*(void***)factory)[2])((void*)factory); }
    }

    /// <summary>The name of the first card DXGI lists for a preference (1 power saving, 2 high performance).</summary>
    private static string? Named(IntPtr factory, int preference, Guid adapterId)
    {
        void* adapter = null;
        // Slot 29 of the factory's table: EnumAdapterByGpuPreference(index, preference, interface, out adapter).
        var enumerate = (delegate* unmanaged[Stdcall]<void*, uint, int, Guid*, void**, int>)(*(void***)factory)[29];
        if (enumerate((void*)factory, 0, preference, &adapterId, &adapter) < 0 || adapter == null) return null;
        try
        {
            // Slot 10 of the adapter's table: GetDesc1. The description starts with the name, 128 UTF-16 units.
            byte* description = stackalloc byte[512];
            var describe = (delegate* unmanaged[Stdcall]<void*, void*, int>)(*(void***)adapter)[10];
            if (describe(adapter, description) < 0) return null;
            string name = new string((char*)description, 0, 128);
            int end = name.IndexOf('\0');
            if (end >= 0) name = name[..end];
            return name.Length > 0 ? name : null;
        }
        finally { ((delegate* unmanaged[Stdcall]<void*, uint>)(*(void***)adapter)[2])(adapter); }
    }

    /// <summary>What a process started with --gpu-names prints: two lines.</summary>
    public static string Report()
    {
        var (saving, performance) = ByPreference();
        return $"power-saving={saving}\nhigh-performance={performance}\n";
    }

    /// <summary>
    /// The names by preference, asked of a second process of this program (TarazedCad --gpu-names), which is given
    /// three seconds. (Null, null) when it does not answer.
    /// </summary>
    public static (string? PowerSaving, string? HighPerformance) AskByPreference()
    {
        if (!IsSupported || Environment.ProcessPath is not { } program) return (null, null);
        try
        {
            using var process = Process.Start(new ProcessStartInfo(program, "--gpu-names") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true });
            if (process == null) return (null, null);
            var reading = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(3000)) { try { process.Kill(); } catch (InvalidOperationException) { } return (null, null); }
            if (!reading.Wait(1000) || process.ExitCode != 0) return (null, null);
            string? saving = null, performance = null;
            foreach (var line in reading.Result.Split('\n'))
            {
                var pair = line.Trim().Split('=', 2);
                if (pair.Length != 2 || pair[1].Length == 0) continue;
                if (pair[0] == "power-saving") saving = pair[1]; else if (pair[0] == "high-performance") performance = pair[1];
            }
            return (saving, performance);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return (null, null); }
    }

    /// <summary>Starts this program again with the same arguments; the caller then exits. False when it could not be started.</summary>
    /// <param name="args">The arguments this process was started with.</param>
    /// <param name="mark">An environment variable set to "1" in the new process, so that it does not start itself again in turn.</param>
    public static bool StartAgain(string[] args, string? mark = null)
    {
        if (Environment.ProcessPath is not { } program) return false;
        try
        {
            var start = new ProcessStartInfo(program) { UseShellExecute = false };
            foreach (var a in args) start.ArgumentList.Add(a);
            if (mark != null) start.Environment[mark] = "1";
            using var started = Process.Start(start);
            return started != null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }
}
