using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace LagTech.Providers;

/// <param name="Port">挿した USB ポート。分からないとき（Bluetooth など）は空</param>
public sealed record ControllerInfo(string Name, int Vid, int Pid, string Connection, string Mode, bool Virtual, string Path, string Port = "")
{
    public string IdText => $"{Vid:X4}:{Pid:X4}";
}

/// <summary>コントローラーの一覧。接続の変化があったときだけ読む。入力は読まない。</summary>
public static unsafe partial class ControllerProvider
{
    [StructLayout(LayoutKind.Sequential)] private struct RIDL { public nint Handle; public uint Type; }

    [GeneratedRegex(@"VID[_&](?:[0-9A-F]{4})?([0-9A-F]{4}).{0,1}&?PID[_&]([0-9A-F]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex VidPidRegex();

    public static List<ControllerInfo> Read()
    {
        var list = new List<ControllerInfo>();
        uint n = 0;
        if (GetRawInputDeviceList(null, ref n, (uint)sizeof(RIDL)) != 0 || n == 0) return list;
        var devs = new RIDL[n + 8]; n = (uint)devs.Length;
        fixed (RIDL* p = devs)
        {
            uint got = GetRawInputDeviceList(p, ref n, (uint)sizeof(RIDL));
            if (got == uint.MaxValue) return list;
            byte* info = stackalloc byte[32]; char* buf = stackalloc char[1025];
            for (int i = 0; i < got; i++)
            {
                if (p[i].Type == 1) { AddKeyboard(list, p[i].Handle, buf); continue; }
                if (p[i].Type != 2) continue;
                uint sz = 32; *(uint*)info = 32;
                if (GetRawInputDeviceInfoW(p[i].Handle, 0x2000000b, info, ref sz) is 0 or uint.MaxValue) continue;
                int vid = *(int*)(info + 8), pid = *(int*)(info + 12); ushort page = *(ushort*)(info + 20), usage = *(ushort*)(info + 22);
                if (page != 1 || usage is not (4 or 5 or 8)) continue;
                if (ReadDevicePath(p[i].Handle, buf) is not { } path) continue;
                list.Add(new(ProductName(path) ?? KnownName(vid, pid) ?? "ゲームコントローラー", vid, pid, ConnectionOf(path), ModeOf(path, vid, pid), IsVirtual(path), path, PortOf(path)));
            }
        }
        return list;
    }

    /// <summary>キーボードモードのレバーレス等も見えるように、キーボードも VID:PID ごとに1件載せる。</summary>
    private static void AddKeyboard(List<ControllerInfo> list, nint h, char* buf)
    {
        if (ReadDevicePath(h, buf) is not { } path) return;
        var m = VidPidRegex().Match(path);
        if (!m.Success) return;
        int vid = Convert.ToInt32(m.Groups[1].Value, 16), pid = Convert.ToInt32(m.Groups[2].Value, 16);
        if (list.Any(c => c.Mode == "Keyboard" && c.Vid == vid && c.Pid == pid)) return;
        list.Add(new(ProductName(path) ?? "キーボード", vid, pid, ConnectionOf(path), "Keyboard", false, path, PortOf(path)));
    }

    private static string? ReadDevicePath(nint h, char* buf)
    {
        uint len = 0; GetRawInputDeviceInfoW(h, 0x20000007, null, ref len);
        if (len is 0 or > 1024) return null;
        buf[len] = '\0';
        return GetRawInputDeviceInfoW(h, 0x20000007, buf, ref len) == uint.MaxValue ? null : new string(buf);
    }

    internal static string ConnectionOf(string path) =>
        path.Contains("{00001124-", StringComparison.OrdinalIgnoreCase) || path.Contains("{00001812-", StringComparison.OrdinalIgnoreCase) ? "Bluetooth" : "USB";

    internal static string ModeOf(string path, int vid, int pid)
    {
        if (path.Contains("IG_", StringComparison.OrdinalIgnoreCase)) return "XInput";
        return (vid, pid) switch
        {
            (0x054C, 0x0CE6 or 0x0DF2) => "PS5",
            (0x054C, 0x05C4 or 0x09CC or 0x0BA0) => "PS4",
            (0x054C, 0x0268) => "PS3",
            (0x057E, _) => "Switch",
            _ => "DirectInput(HID)",
        };
    }

    private static string? KnownName(int vid, int pid) => (vid, pid) switch
    {
        (0x054C, 0x0CE6) => "DualSense", (0x054C, 0x0DF2) => "DualSense Edge", (0x054C, 0x05C4 or 0x09CC) => "DualShock 4",
        (0x057E, 0x2009) => "Switch Pro コントローラー", (0x045E, _) => "Xbox コントローラー", _ => null,
    };

    private static string? ProductName(string path)
    {
        // アクセス権 0 で開くので、ゲームや他のソフトの利用を妨げない
        nint h = CreateFileW(path, 0, 3, 0, 3, 0, 0);
        if (h == -1) return null;
        try
        {
            char* b = stackalloc char[128];
            return HidD_GetProductString(h, b, 254) ? new string(b).Trim() is { Length: > 0 } s ? s : null : null;
        }
        finally { CloseHandle(h); }
    }

    /// <summary>挿した USB ポート。親をたどり、場所の情報を持つ機器を探す。</summary>
    private static string PortOf(string path)
    {
        if (ConnectionOf(path) != "USB" || !TryLocateDevNode(path, out uint node)) return "";
        var key = new DEVPROPKEY { Fmt = new("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 37 }; // DEVPKEY_Device_LocationPaths
        char* buf = stackalloc char[1024];
        for (int i = 0; i < 6; i++)
        {
            uint size = 2046;
            if (CM_Get_DevNode_PropertyW(node, in key, out _, buf, ref size, 0) == 0 && size > 2)
            {
                buf[size / 2] = '\0'; // 複数の表記が並ぶ。最初のものを使う
                if (PortLabel(new string(buf)) is { Length: > 0 } label) return label;
            }
            if (CM_Get_Parent(out node, node, 0) != 0) break;
        }
        return "";
    }

    /// <summary>
    /// 例: PCIROOT(0)#PCI(1400)#USBROOT(0)#USB(3)#USB(2) → 「3-2（1400）」。ハブを通すと数字が増える。
    /// かっこの中は USB コントローラーの場所で、同じ番号のポートを区別するために付ける。本体に印刷された番号とは一致しない。
    /// </summary>
    internal static string PortLabel(string location)
    {
        var parts = location.Split('#');
        string Join(string head, char by) => string.Join(by, parts.Where(p => p.StartsWith(head, StringComparison.Ordinal) && p.EndsWith(')')).Select(p => p[head.Length..^1]));
        string port = Join("USB(", '-'), bus = Join("PCI(", '.');
        return port.Length == 0 || bus.Length == 0 ? port : $"{port}（{bus}）";
    }

    /// <summary>親をたどり、実際のバス（PCI 等）より先にソフトウェア由来の ROOT\ に着けば仮想コントローラー。</summary>
    private static bool IsVirtual(string path)
    {
        if (!TryLocateDevNode(path, out uint node)) return false;
        char* id = stackalloc char[256];
        for (int i = 0; i < 12 && CM_Get_Parent(out uint parent, node, 0) == 0; i++, node = parent)
        {
            if (CM_Get_Device_IDW(parent, id, 256, 0) != 0) return false;
            string s = new(id);
            if (s.StartsWith(@"PCI\", true, CultureInfo.InvariantCulture) || s.StartsWith(@"ACPI\", true, CultureInfo.InvariantCulture)) return false;
            if (s.StartsWith(@"ROOT\", true, CultureInfo.InvariantCulture)) return true;
        }
        return false;
    }

    private static bool TryLocateDevNode(string path, out uint node)
    {
        node = 0;
        var parts = path.Replace(@"\\?\", "").Split('#');
        return parts.Length >= 3 && CM_Locate_DevNodeW(out node, $@"{parts[0]}\{parts[1]}\{parts[2]}", 0) == 0;
    }

    [DllImport("user32")] private static extern uint GetRawInputDeviceList(RIDL* l, ref uint n, uint size);
    [DllImport("user32")] private static extern uint GetRawInputDeviceInfoW(nint h, uint cmd, void* d, ref uint size);
    [DllImport("hid")] private static extern bool HidD_GetProductString(nint h, void* b, uint n);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern nint CreateFileW(string p, uint a, uint s, nint sec, uint c, uint f, nint t);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint h);
    [StructLayout(LayoutKind.Sequential)] private struct DEVPROPKEY { public Guid Fmt; public uint Pid; }
    [DllImport("cfgmgr32")] private static extern int CM_Get_DevNode_PropertyW(uint n, in DEVPROPKEY key, out uint type, void* buf, ref uint size, uint f);
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)] private static extern int CM_Locate_DevNodeW(out uint n, string id, uint f);
    [DllImport("cfgmgr32")] private static extern int CM_Get_Parent(out uint p, uint n, uint f);
    [DllImport("cfgmgr32")] private static extern int CM_Get_Device_IDW(uint n, char* b, uint len, uint f);
}
