using System.Runtime.InteropServices;

namespace LagTech.Providers;

/// <summary>接続中の Wi-Fi の電波強度（dBm）だけを読む。周囲のスキャンはラグの原因になるため行わない。SSID は扱わない。</summary>
public sealed unsafe class WifiProvider : IDisposable
{
    private nint _h; private Guid _if; private bool _found;

    public float ReadDbm()
    {
        if (_h == 0 && WlanOpenHandle(2, 0, out _, out _h) != 0) { _h = 0; return float.NaN; }
        if (!_found && !(_found = Find())) return float.NaN;
        const uint Rssi = 0x10000102;
        if (WlanQueryInterface(_h, _if, Rssi, 0, out uint size, out int* data, 0) != 0) { _found = false; return float.NaN; }
        int v = size >= 4 ? *data : 0; WlanFreeMemory(data);
        return v is < 0 and > -120 ? v : float.NaN;
    }

    private bool Find()
    {
        if (WlanEnumInterfaces(_h, 0, out byte* list) != 0) return false;
        uint n = *(uint*)list; bool ok = false;
        for (int i = 0; i < n && !ok; i++)
        {
            byte* p = list + 8 + i * 532; // GUID 16 + 説明 512 + 状態 4
            if (*(int*)(p + 528) == 1) { _if = *(Guid*)p; ok = true; }
        }
        WlanFreeMemory(list); return ok;
    }

    public void Dispose() { if (_h != 0) { WlanCloseHandle(_h, 0); _h = 0; } }
    [DllImport("wlanapi")] private static extern uint WlanOpenHandle(uint v, nint r, out uint nv, out nint h);
    [DllImport("wlanapi")] private static extern uint WlanCloseHandle(nint h, nint r);
    [DllImport("wlanapi")] private static extern uint WlanEnumInterfaces(nint h, nint r, out byte* list);
    [DllImport("wlanapi")] private static extern uint WlanQueryInterface(nint h, in Guid i, uint op, nint r, out uint size, out int* data, nint t);
    [DllImport("wlanapi")] private static extern void WlanFreeMemory(void* p);
}
