using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace ConfigPad;

/// <summary>What ConfigPad needs from a driver that hides devices from other programs.</summary>
public interface IHideDriver
{
    /// <summary>Runs one short session with the driver. False when it isn't installed.</summary>
    bool Try(Action<IHideSession> work);
}

public interface IHideSession
{
    List<string> Apps { get; set; }
    List<string> Devices { get; set; }
    bool Active { get; set; }
    /// <summary>When set, the listed apps are the blocked ones instead of the allowed ones.</summary>
    bool AppsAreBlocked { get; }
}

public enum Hiding { Off, NoDriver, Failed, Hidden }

/// <summary>Hides the real pads while remapping, and puts HidHide back as it was afterwards.
/// HidHide remembers its lists across restarts, so what we added is written down first; a crash
/// is then cleaned up the next time ConfigPad starts.</summary>
public sealed class Hider(IHideDriver driver, string recordPath, string appPath)
{
    public sealed record Record(List<string> Devices, bool WasActive);

    public string? Error { get; private set; }
    Record? _record;

    public Hiding Hide(IReadOnlyCollection<string> ids)
    {
        try
        {
            bool found = driver.Try(s =>
            {
                var apps = s.Apps;
                if (!s.AppsAreBlocked && !Has(apps, appPath)) s.Apps = [.. apps, appPath];

                var devices = s.Devices;
                bool active = s.Active;
                var add = ids.Where(id => !Has(devices, id)).ToList();
                if (add.Count == 0 && active) return;
                var record = new Record([.. (_record?.Devices ?? []).Union(add, StringComparer.OrdinalIgnoreCase)], _record?.WasActive ?? active);
                File.WriteAllText(recordPath, JsonSerializer.Serialize(record));
                _record = record;
                if (add.Count > 0) s.Devices = [.. devices, .. add];
                if (!active) s.Active = true;
            });
            Error = null;
            return found ? Hiding.Hidden : Hiding.NoDriver;
        }
        catch (Exception e) when (Expected(e)) { Error = e.Message; return Hiding.Failed; }
    }

    /// <summary>Undoes <see cref="Hide"/>, including one left over from a run that never finished.</summary>
    public void Release()
    {
        try
        {
            if (_record == null && File.Exists(recordPath))
                _record = JsonSerializer.Deserialize<Record>(File.ReadAllText(recordPath));
            if (_record is not { Devices: not null } r) return;
            driver.Try(s =>
            {
                s.Devices = [.. s.Devices.Where(d => !Has(r.Devices, d))];
                if (!r.WasActive) s.Active = false;
            });
            File.Delete(recordPath);
            _record = null;
            Error = null;
        }
        catch (Exception e) when (Expected(e)) { Error = e.Message; }
    }

    static bool Has(List<string> list, string s) => list.Contains(s, StringComparer.OrdinalIgnoreCase);
    static bool Expected(Exception e) => e is IOException or UnauthorizedAccessException or Win32Exception or JsonException;
}

/// <summary>Talks to HidHide (github.com/nefarius/HidHide) directly. Needs no admin rights.</summary>
public sealed class HidHideDriver : IHideDriver
{
    public static string AppPath
    {
        get
        {
            // HidHide names programs by volume device, such as \Device\HarddiskVolume3\Apps\ConfigPad.exe.
            var exe = Environment.ProcessPath!;
            var target = new char[1024];
            if (exe[1] != ':' || QueryDosDeviceW(exe[..2], target, target.Length) == 0) return exe;
            return new string(target, 0, Array.IndexOf(target, '\0')) + exe[2..];
        }
    }

    public bool Try(Action<IHideSession> work)
    {
        // Only one program can have HidHide open at a time, so keep it brief and wait out a busy moment.
        for (int attempt = 0; ; attempt++)
        {
            using var h = CreateFileW(@"\\.\HidHide", 0x80000000, 7, 0, 3, 0, 0);
            if (!h.IsInvalid) { work(new Session(h)); return true; }
            int error = Marshal.GetLastWin32Error();
            if (error is 2 or 3) return false;
            if (attempt == 4) throw new IOException("HidHide is busy. Close the HidHide window if it is open.", new Win32Exception(error));
            Thread.Sleep(40);
        }
    }

    sealed class Session(SafeFileHandle h) : IHideSession
    {
        public List<string> Apps { get => Parse(Get(0, null)); set => Set(1, Format(value)); }
        public List<string> Devices { get => Parse(Get(2, null)); set => Set(3, Format(value)); }
        public bool Active { get => Get(4, 1)[0] != 0; set => Set(5, [(byte)(value ? 1 : 0)]); }
        public bool AppsAreBlocked => Get(6, 1)[0] != 0;

        static uint Code(uint n) => 0x80016000 + 4 * n;

        byte[] Get(uint n, int? size)
        {
            if (size == null)
            {
                if (!DeviceIoControl(h, Code(n), null, 0, null, 0, out int need, 0)) throw new Win32Exception();
                size = need;
            }
            var b = new byte[size.Value];
            if (b.Length > 0 && !DeviceIoControl(h, Code(n), null, 0, b, b.Length, out _, 0)) throw new Win32Exception();
            return b;
        }

        void Set(uint n, byte[] b)
        {
            if (!DeviceIoControl(h, Code(n), b, b.Length, null, 0, out _, 0)) throw new Win32Exception();
        }
    }

    public static List<string> Parse(byte[] b) => [.. Encoding.Unicode.GetString(b).Split('\0', StringSplitOptions.RemoveEmptyEntries)];
    public static byte[] Format(List<string> list) =>
        Encoding.Unicode.GetBytes(list.Count == 0 ? "\0\0" : string.Concat(list.Select(s => s + "\0")) + "\0");

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[]? input, int inputSize, byte[]? output, int outputSize, out int returned, nint overlapped);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern int QueryDosDeviceW(string name, [Out] char[] target, int max);
}

/// <summary>Windows' own names for pads, which stay the same while a pad uses the same port.</summary>
public static class DeviceId
{
    /// <summary>\\?\HID#VID_0810&amp;PID_0001#6&amp;2d#{guid} is device HID\VID_0810&amp;PID_0001\6&amp;2d.</summary>
    public static string? FromPath(string? path)
    {
        if (path == null || !path.StartsWith(@"\\?\")) return null;
        int end = path.LastIndexOf("#{", StringComparison.Ordinal);
        return path[4..(end < 0 ? path.Length : end)].Replace('#', '\\').ToUpperInvariant();
    }

    /// <summary>Xbox pads are often reported by slot number only, so find the devices by model.</summary>
    public static List<string> XboxPads(ushort vid, ushort pid)
    {
        var hid = new Guid("4d1e55b2-f16f-11cf-88cb-001111000030");
        if (CM_Get_Device_Interface_List_SizeW(out int size, ref hid, null, 0) != 0) return [];
        var list = new char[size];
        if (CM_Get_Device_Interface_ListW(ref hid, null, list, size, 0) != 0) return [];
        return [.. new string(list).Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(FromPath).OfType<string>()
            .Where(id => id.Contains($"VID_{vid:X4}&PID_{pid:X4}") && id.Contains("&IG_")).Order(StringComparer.Ordinal)];
    }

    /// <summary>Games reach Xbox pads through the device above the HID one, so that needs hiding too.</summary>
    public static IEnumerable<string> ToHide(string id)
    {
        yield return id;
        if (!id.Contains("&IG_") || CM_Locate_DevNodeW(out uint node, id, 0) != 0 || CM_Get_Parent(out uint parent, node, 0) != 0) yield break;
        var name = new char[256];
        if (CM_Get_Device_IDW(parent, name, name.Length, 0) == 0) yield return new string(name, 0, Array.IndexOf(name, '\0')).ToUpperInvariant();
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_List_SizeW(out int size, ref Guid cls, string? device, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_ListW(ref Guid cls, string? device, [Out] char[] list, int size, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32.dll")] static extern int CM_Get_Parent(out uint parent, uint node, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_IDW(uint node, [Out] char[] id, int length, uint flags);
}
