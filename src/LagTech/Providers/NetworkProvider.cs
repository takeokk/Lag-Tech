using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace LagTech.Providers;

public sealed record NetworkState(bool Connected, bool Wifi, double LinkMbps, bool Vpn)
{
    public static readonly NetworkState None = new(false, false, 0, false);
}

/// <summary>Windows の統計を読むだけで、通信は発生させない。IP アドレスや SSID は扱わない。</summary>
public sealed unsafe class NetworkProvider : IDisposable
{
    /// <summary>ping の宛先にだけ使う。表示や保存はしない。</summary>
    internal System.Net.IPAddress? Gateway { get; private set; }
    private int _index = -1; private bool _wifi, _vpn;
    private long _in, _out, _err, _dis; private long _tick;
    private volatile bool _dirty = true;
    public NetworkState State { get; private set; } = NetworkState.None;

    public NetworkProvider()
    {
        NetworkChange.NetworkAddressChanged += OnChange;
        NetworkChange.NetworkAvailabilityChanged += OnAvail;
    }

    private void OnChange(object? s, EventArgs e) => _dirty = true;
    private void OnAvail(object? s, NetworkAvailabilityEventArgs e) => _dirty = true;

    private void Rescan()
    {
        _index = -1; _wifi = _vpn = false; _tick = 0; Gateway = null;
        try
        {
            var up = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up).ToArray();
            _vpn = up.Any(n => n.NetworkInterfaceType is NetworkInterfaceType.Ppp || (n.NetworkInterfaceType is NetworkInterfaceType.Tunnel or (NetworkInterfaceType)53 && HasGateway(n)));
            // ゲートウェイを持つ物理アダプターを優先。LAN 対戦ではゲートウェイが無いこともある
            var phys = up.Where(n => n.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet)
                .Where(n => !IsVirtual(n.Description)).OrderByDescending(HasGateway).ThenBy(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211).FirstOrDefault();
            if (phys is null) return;
            _wifi = phys.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
            Gateway = phys.GetIPProperties().GatewayAddresses.Select(g => g.Address).Where(a => !a.Equals(System.Net.IPAddress.Any))
                .OrderBy(a => a.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork).FirstOrDefault();
            _index = phys.GetIPProperties().GetIPv4Properties()?.Index ?? -1;
        }
        catch (NetworkInformationException) { }
    }

    private static readonly string[] VirtualKeywords = ["Hyper-V", "Virtual", "VMware", "VirtualBox", "TAP-", "Bluetooth"];
    private static bool HasGateway(NetworkInterface n) => n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(System.Net.IPAddress.Any));
    private static bool IsVirtual(string d) => VirtualKeywords.Any(k => d.Contains(k, StringComparison.OrdinalIgnoreCase));

    public void Read(ref Core.Sample s)
    {
        if (_dirty) { _dirty = false; Rescan(); }
        if (_index < 0) { State = NetworkState.None; return; }
        byte* r = stackalloc byte[1352];
        new Span<byte>(r, 1352).Clear();
        *(uint*)(r + 8) = (uint)_index;
        if (GetIfEntry2(r) != 0) { _dirty = true; State = NetworkState.None; return; }
        bool up = *(int*)(r + 1156) == 1;
        long i = *(long*)(r + 1208), o = *(long*)(r + 1280), e = *(long*)(r + 1240) + *(long*)(r + 1312), d = *(long*)(r + 1232) + *(long*)(r + 1304);
        long now = Environment.TickCount64;
        if (_tick != 0 && now > _tick)
        {
            double sec = (now - _tick) / 1000.0;
            s.NetInMbps = (float)((i - _in) * 8 / 1e6 / sec); s.NetOutMbps = (float)((o - _out) * 8 / 1e6 / sec);
            s.NetErrors = Math.Max(0, e - _err); s.NetDiscards = Math.Max(0, d - _dis);
        }
        _in = i; _out = o; _err = e; _dis = d; _tick = now;
        State = new(up, _wifi, *(ulong*)(r + 1200) / 1e6, _vpn);
    }

    public void Dispose() { NetworkChange.NetworkAddressChanged -= OnChange; NetworkChange.NetworkAvailabilityChanged -= OnAvail; }
    [DllImport("iphlpapi")] private static extern uint GetIfEntry2(byte* row);
}
