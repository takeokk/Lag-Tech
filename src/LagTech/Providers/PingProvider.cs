using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace LagTech.Providers;

/// <param name="Replied">一度でも応答があったか。応答しない機器を「異常」と取り違えないために使う。</param>
public sealed record PingStats(int Count, bool Replied, float LastMs, float AvgMs, float JitterMs, int Lost60, float LossPercent)
{
    /// <param name="history">古い順。損失は NaN</param>
    public static PingStats From(IReadOnlyList<float> history)
    {
        if (history.Count == 0) return new(0, false, float.NaN, float.NaN, float.NaN, 0, 0);
        int start = Math.Max(0, history.Count - 60), lost60 = 0, n = 0, pairs = 0; double sum = 0, diff = 0; float prev = float.NaN;
        for (int i = start; i < history.Count; i++)
        {
            float v = history[i];
            if (float.IsNaN(v)) { lost60++; continue; }
            sum += v; n++;
            if (!float.IsNaN(prev)) { diff += Math.Abs(v - prev); pairs++; }
            prev = v;
        }
        return new(history.Count, history.Any(v => !float.IsNaN(v)), history[^1], n > 0 ? (float)(sum / n) : float.NaN, pairs > 0 ? (float)(diff / pairs) : 0,
            lost60, 100f * history.Count(float.IsNaN) / history.Count);
    }

    /// <summary>1回だけの損失は偶然と区別できないため、2回以上で判断する。</summary>
    public bool LossBad(double warnPercent) => Replied && (Lost60 >= 2 && 100.0 * Lost60 / Math.Min(60, Count) >= warnPercent || Count >= 200 && LossPercent >= warnPercent);
}

/// <summary>
/// ルーターと利用者が指定した宛先へ毎秒1回 ping を送る。Lag-Tech で通信を発生させるのはここだけ。
/// 有効にしない限り何も送らない。
/// </summary>
public sealed class PingProvider : IDisposable
{
    private static readonly byte[] Payload = new byte[8];

    private sealed class Target
    {
        public readonly Core.RingBuffer<float> History = new(300);
        public volatile float Last = float.NaN; public volatile bool Lost; public volatile bool HasReplied; public int Seq;
    }

    private readonly CancellationTokenSource _cts = new();
    private volatile Target _gw = new(), _ext = new();
    private volatile bool _enabled; private volatile IPAddress? _gateway; private volatile string _external = "";
    private Task? _loop;
    private int _disposed;
    public int SentCount;

    public PingStats Gateway => PingStats.From(_gw.History.Latest());
    public PingStats External => PingStats.From(_ext.History.Latest());
    public bool ExternalSet => _enabled && _external.Length > 0;

    public static bool IsValidTarget(string s) => s.Length == 0 || (s.Length <= 253 && Uri.CheckHostName(s) is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6);

    public void Configure(bool enabled, IPAddress? gateway, string external)
    {
        external = external.Trim();
        if (!enabled) { gateway = null; external = ""; }
        if (!IsValidTarget(external)) external = "";
        if (!Equals(gateway, _gateway)) { _gw = new(); _gateway = gateway; }
        if (external != _external) { _ext = new(); _external = external; }
        _enabled = enabled;
        if (enabled) _loop ??= Task.Run(() => LoopAsync(_cts.Token));
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        IPAddress? resolved = null; string resolvedFor = ""; long retryAt = 0;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                if (!_enabled) continue;
                var ext = _external;
                if (ext != resolvedFor) { resolvedFor = ext; resolved = null; retryAt = 0; }
                if (ext.Length > 0 && resolved is null && Environment.TickCount64 >= retryAt)
                {
                    retryAt = Environment.TickCount64 + 30_000;
                    try { resolved = IPAddress.TryParse(ext, out var ip) ? ip : (await Dns.GetHostAddressesAsync(ext, ct)).OrderBy(a => a.AddressFamily != AddressFamily.InterNetwork).FirstOrDefault(); }
                    catch (SocketException) { }
                }
                var g = _gateway;
                await Task.WhenAll(g is null ? Task.CompletedTask : SendAsync(g, _gw), ext.Length == 0 ? Task.CompletedTask : SendAsync(resolved, _ext));
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task SendAsync(IPAddress? to, Target t)
    {
        float ms = float.NaN;
        if (to is not null)
            try
            {
                using var p = new Ping(); Interlocked.Increment(ref SentCount);
                var r = await p.SendPingAsync(to, 900, Payload);
                if (r.Status == IPStatus.Success) ms = Math.Max(r.RoundtripTime, 0.5f); // 1ms 未満は 0 と返る
            }
            catch (Exception e) when (e is PingException or InvalidOperationException) { }
        if (!float.IsNaN(ms)) t.HasReplied = true;
        t.Last = ms; t.Lost = float.IsNaN(ms); t.History.Add(ms); Interlocked.Increment(ref t.Seq);
    }

    private int _gwSeen, _extSeen;
    /// <summary>前回から新しい結果があれば記録に入れる。</summary>
    public void Read(ref Core.Sample s)
    {
        var g = _gw; var e = _ext;
        if (g.Seq != _gwSeen) { _gwSeen = g.Seq; s.GatewayMs = g.Last; s.GatewayLost = g.Lost && g.HasReplied; }
        if (e.Seq != _extSeen) { _extSeen = e.Seq; s.ExternalMs = e.Last; s.ExternalLost = e.Lost && e.HasReplied; }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _enabled = false; _cts.Cancel(); try { _loop?.Wait(1500); } catch (AggregateException) { } _cts.Dispose();
    }
}
