using System.Runtime.InteropServices;

namespace LagTech.Providers;

public sealed record DisplayInfo(string Name, string Adapter, int Width, int Height, double Hz, double MaxHz, bool Primary, bool Hdr, bool Cloned);

/// <summary>メインモニターの、今の解像度で選べるリフレッシュレート（高い順）。</summary>
public sealed record RefreshRates(string Device, int Now, IReadOnlyList<int> Choices);
/// <summary>リフレッシュレートの変更。解像度は変えない。</summary>
public sealed record RateChange(string Device, int Before, int Hz);

public static unsafe class DisplayProvider
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    // DEVMODEW（220バイト）。使う項目だけ位置を指定する
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private struct DEVMODE
    {
        [FieldOffset(68)] public ushort dmSize;
        [FieldOffset(72)] public uint Fields;
        [FieldOffset(172)] public int Width;
        [FieldOffset(176)] public int Height;
        [FieldOffset(180)] public uint Flags;
        [FieldOffset(184)] public int Frequency;
    }

    public static List<string> AdapterNames()
    {
        var set = new List<string>();
        foreach (var d in Devices()) if (!set.Contains(d.DeviceString)) set.Add(d.DeviceString);
        return set;
    }

    private static IEnumerable<DISPLAY_DEVICE> Devices()
    {
        for (uint i = 0; ; i++)
        {
            var d = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            if (!EnumDisplayDevicesW(null, i, ref d, 0)) yield break;
            yield return d;
        }
    }

    public static List<DisplayInfo> Read()
    {
        var cfg = ReadConfig();
        var list = new List<DisplayInfo>();
        foreach (var d in Devices())
        {
            if ((d.StateFlags & 1) == 0) continue;
            var m = new DEVMODE { dmSize = 220 };
            if (!EnumDisplaySettingsExW(d.DeviceName, -1, &m, 0)) continue;
            double max = m.Frequency;
            for (int i = 0; ; i++)
            {
                var e = new DEVMODE { dmSize = 220 };
                if (!EnumDisplaySettingsExW(d.DeviceName, i, &e, 0)) break;
                if (e.Width == m.Width && e.Height == m.Height) max = Math.Max(max, e.Frequency);
            }
            cfg.TryGetValue(d.DeviceName, out var c);
            list.Add(new(d.DeviceName.Replace(@"\\.\", ""), d.DeviceString, m.Width, m.Height, c.hz > 1 ? c.hz : m.Frequency, max,
                (d.StateFlags & 4) != 0, c.hdr, c.targets > 1));
        }
        return list;
    }

    // ── リフレッシュレートの変更 ──
    private const uint Interlaced = 2, FieldFrequency = 0x400000, FieldSize = 0x180000, UpdateRegistry = 1, TestOnly = 2;

    public static RefreshRates? ReadRates()
    {
        foreach (var d in Devices())
        {
            if ((d.StateFlags & 5) != 5) continue; // 使用中のメインモニター
            return ReadRates(d.DeviceName);
        }
        return null;
    }

    public static RefreshRates? ReadRates(string device)
    {
        var m = new DEVMODE { dmSize = 220 };
        if (!EnumDisplaySettingsExW(device, -1, &m, 0)) return null;
        var all = new HashSet<int>();
        for (int i = 0; ; i++)
        {
            var e = new DEVMODE { dmSize = 220 };
            if (!EnumDisplaySettingsExW(device, i, &e, 0)) break;
            if (e.Width == m.Width && e.Height == m.Height && (e.Flags & Interlaced) == 0 && e.Frequency > 1) all.Add(e.Frequency);
        }
        return new(device, m.Frequency, Selectable(all, m.Frequency));
    }

    /// <summary>59 と 60（59.94Hz と 60Hz）のように1違いで並ぶものは、今の値か、大きい方だけを残す。</summary>
    public static List<int> Selectable(IReadOnlySet<int> all, int now) =>
        [.. all.Where(h => h == now || (!all.Contains(h + 1) && h + 1 != now && h - 1 != now)).OrderDescending()];

    /// <param name="save">false なら、再起動すると元に戻る一時的な変更</param>
    /// <param name="testOnly">変更できるかを確かめるだけで、画面は変えない</param>
    public static bool SetRate(string device, int hz, bool save, bool testOnly = false)
    {
        var m = new DEVMODE { dmSize = 220 };
        if (!EnumDisplaySettingsExW(device, -1, &m, 0)) return false;
        m.Frequency = hz; m.Fields = FieldFrequency | FieldSize;
        if (ChangeDisplaySettingsExW(device, &m, 0, TestOnly, 0) != 0) return false;
        return testOnly || ChangeDisplaySettingsExW(device, &m, 0, save ? UpdateRegistry : 0, 0) == 0;
    }

    /// <summary>GPU スケジューリングに対応しているか、今効いているか。読めなければ null</summary>
    public static (bool supported, bool enabled)? ReadGpuScheduling()
    {
        const int Wddm27Caps = 70;
        foreach (var d in Devices())
        {
            if ((d.StateFlags & 5) != 5) continue;
            byte* open = stackalloc byte[80]; new Span<byte>(open, 80).Clear(); // 名前64バイト、アダプター +64
            d.DeviceName.AsSpan().CopyTo(new Span<char>(open, 31));
            if (D3DKMTOpenAdapterFromGdiDisplayName(open) != 0) return null;
            uint adapter = *(uint*)(open + 64), caps = 0;
            byte* q = stackalloc byte[24]; new Span<byte>(q, 24).Clear();
            *(uint*)q = adapter; *(int*)(q + 4) = Wddm27Caps; *(nint*)(q + 8) = (nint)(&caps); *(uint*)(q + 16) = 4;
            bool ok = D3DKMTQueryAdapterInfo(q) == 0;
            D3DKMTCloseAdapter(&adapter);
            return ok ? ((caps & 1) != 0, (caps & 2) != 0) : null;
        }
        return null;
    }

    /// <summary>正確なリフレッシュレート・HDR・複製表示。キーは \\.\DISPLAYn。</summary>
    private static Dictionary<string, (double hz, bool hdr, int targets)> ReadConfig()
    {
        const int PathSize = 72, ModeSize = 64;
        var r = new Dictionary<string, (double, bool, int)>();
        if (GetDisplayConfigBufferSizes(2, out uint np, out uint nm) != 0) return r;
        var pb = new byte[np * PathSize]; var mb = new byte[nm * ModeSize];
        fixed (byte* p = pb, m = mb)
        {
            if (QueryDisplayConfig(2, ref np, p, ref nm, m, 0) != 0) return r;
            byte* src = stackalloc byte[84]; byte* col = stackalloc byte[32];
            for (int i = 0; i < np; i++)
            {
                byte* path = p + i * PathSize; // sourceInfo 20バイト、targetInfo は +20 から
                long adapter = *(long*)path; uint sid = *(uint*)(path + 8);
                long tAdapter = *(long*)(path + 20); uint tid = *(uint*)(path + 28);
                uint num = *(uint*)(path + 48), den = *(uint*)(path + 52);
                new Span<byte>(src, 84).Clear();
                *(int*)src = 1; *(int*)(src + 4) = 84; *(long*)(src + 8) = adapter; *(uint*)(src + 16) = sid;
                if (DisplayConfigGetDeviceInfo(src) != 0) continue;
                string name = new((char*)(src + 20));
                new Span<byte>(col, 32).Clear();
                *(int*)col = 9; *(int*)(col + 4) = 32; *(long*)(col + 8) = tAdapter; *(uint*)(col + 16) = tid;
                bool hdr = DisplayConfigGetDeviceInfo(col) == 0 && (*(uint*)(col + 20) & 2) != 0;
                double hz = den == 0 ? 0 : (double)num / den;
                r[name] = r.TryGetValue(name, out var o) ? (Math.Min(o.Item1, hz), o.Item2 || hdr, o.Item3 + 1) : (hz, hdr, 1);
            }
        }
        return r;
    }

    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevicesW(string? dev, uint i, ref DISPLAY_DEVICE d, uint f);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettingsExW(string dev, int mode, DEVMODE* m, uint f);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int ChangeDisplaySettingsExW(string dev, DEVMODE* m, nint hwnd, uint f, nint p);
    [DllImport("gdi32")] private static extern int D3DKMTOpenAdapterFromGdiDisplayName(byte* p);
    [DllImport("gdi32")] private static extern int D3DKMTQueryAdapterInfo(byte* p);
    [DllImport("gdi32")] private static extern int D3DKMTCloseAdapter(uint* p);
    [DllImport("user32")] private static extern int GetDisplayConfigBufferSizes(uint f, out uint np, out uint nm);
    [DllImport("user32")] private static extern int QueryDisplayConfig(uint f, ref uint np, byte* p, ref uint nm, byte* m, nint topo);
    [DllImport("user32")] private static extern int DisplayConfigGetDeviceInfo(byte* h);
}
