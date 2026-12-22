using System.Runtime.InteropServices;

namespace LagTech.Providers;

public sealed record AudioDevice(string Id, string Name, bool IsOutput, bool IsDefault);

[ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMNotificationClient
{
    [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, uint state);
    [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
    [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
    [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string? id);
    [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, PropKey key);
}

[StructLayout(LayoutKind.Sequential)] internal struct PropKey { public Guid Id; public int Pid; }

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out IMMDeviceCollection c);
    [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice d);
    [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice d);
    [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient c);
    [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient c);
}
[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceCollection { [PreserveSig] int GetCount(out uint n); [PreserveSig] int Item(uint i, out IMMDevice d); }
[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    [PreserveSig] int Activate(in Guid iid, uint ctx, nint p, out nint o);
    [PreserveSig] int OpenPropertyStore(uint mode, out IPropertyStore s);
    [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
}
[ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    [PreserveSig] int GetCount(out uint n);
    [PreserveSig] int GetAt(uint i, out PropKey k);
    [PreserveSig] int GetValue(in PropKey k, out PropVariant v);
}
[StructLayout(LayoutKind.Sequential)] internal struct PropVariant { public ushort Vt, R1, R2, R3; public nint P, P2; }

/// <summary>非公開 API。Windows の更新で使えなくなる可能性があるため、失敗を前提に扱う。</summary>
[ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPolicyConfig
{
    void R1(); void R2(); void R3(); void R4(); void R5(); void R6(); void R7(); void R8(); void R9(); void R10();
    [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
}

/// <summary>既定の音声デバイスの監視と切替。変化はイベントで受け取り、定期確認はしない。</summary>
public sealed class AudioProvider : IMMNotificationClient, IDisposable
{
    private static readonly PropKey FriendlyName = new() { Id = new("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 14 };
    private IMMDeviceEnumerator? _enum;
    private int _disposed;
    /// <summary>既定デバイスの変化や抜き差し。別スレッドから呼ばれる。</summary>
    public event Action? Changed;

    public AudioProvider()
    {
        try
        {
            _enum = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!;
            _enum.RegisterEndpointNotificationCallback(this);
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { _enum = null; }
    }

    public List<AudioDevice> Read()
    {
        var list = new List<AudioDevice>();
        var en = _enum;
        if (en is null || Volatile.Read(ref _disposed) != 0) return list;
        for (int flow = 0; flow < 2; flow++)
        {
            string? def = null;
            if (en.GetDefaultAudioEndpoint(flow, 0, out var defDev) == 0 && defDev is not null)
            {
                try { if (defDev.GetId(out var id) == 0) def = id; }
                finally { Marshal.ReleaseComObject(defDev); }
            }
            if (en.EnumAudioEndpoints(flow, 1, out var col) != 0 || col is null) continue;
            try
            {
                col.GetCount(out uint n);
                for (uint i = 0; i < n; i++)
                {
                    if (col.Item(i, out var dev) != 0 || dev is null) continue;
                    try { if (dev.GetId(out var did) == 0) list.Add(new(did, NameOf(dev), flow == 0, did == def)); }
                    finally { Marshal.ReleaseComObject(dev); }
                }
            }
            finally { Marshal.ReleaseComObject(col); }
        }
        return list;
    }

    private static string NameOf(IMMDevice d)
    {
        if (d.OpenPropertyStore(0, out var s) != 0 || s is null) return "不明なデバイス";
        try
        {
            if (s.GetValue(FriendlyName, out var v) != 0) return "不明なデバイス";
            string? r = v.Vt == 31 ? Marshal.PtrToStringUni(v.P) : null;
            PropVariantClear(ref v);
            return r ?? "不明なデバイス";
        }
        finally { Marshal.ReleaseComObject(s); }
    }

    public static bool SetDefault(string id, int roles = 3)
    {
        IPolicyConfig? o = null;
        try
        {
            o = (IPolicyConfig)Activator.CreateInstance(Type.GetTypeFromCLSID(new("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9"))!)!;
            bool ok = true;
            for (int role = 0; role < roles; role++) ok &= o.SetDefaultEndpoint(id, role) == 0;
            return ok;
        }
        catch (Exception e) when (e is COMException or InvalidCastException or ArgumentNullException) { return false; }
        finally { if (o is not null) Marshal.ReleaseComObject(o); }
    }

    int IMMNotificationClient.OnDeviceStateChanged(string id, uint state) { Changed?.Invoke(); return 0; }
    int IMMNotificationClient.OnDeviceAdded(string id) => 0;
    int IMMNotificationClient.OnDeviceRemoved(string id) => 0;
    int IMMNotificationClient.OnDefaultDeviceChanged(int flow, int role, string? id) { if (role == 0) Changed?.Invoke(); return 0; }
    int IMMNotificationClient.OnPropertyValueChanged(string id, PropKey key) => 0;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_enum is not null)
        {
            try { _enum.UnregisterEndpointNotificationCallback(this); } catch (COMException) { }
            Marshal.ReleaseComObject(_enum);
            _enum = null;
        }
    }
    [DllImport("ole32")] private static extern int PropVariantClear(ref PropVariant v);
}
