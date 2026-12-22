using System.Buffers.Binary;

namespace LagTech.Providers;

public readonly record struct FlowGap(long UnixMs, float Ms);
/// <summary>対戦中とみなした UDP の、直前1秒の受信数と最大の間隔。対戦中でなければ Active は false。</summary>
public readonly record struct FlowStats(bool Active, int Packets, float MaxGapMs);

/// <summary>
/// ゲームが受け取る UDP の間隔を見て、相手からの受信の途切れを探す。通信内容は見ない。
/// 相手の区別には一時的なハッシュだけを使い、IP アドレスは残さない。
/// </summary>
public static class FlowProvider
{
    private const int SteadyPackets = 20, SteadySeconds = 5, IdleSeconds = 5, MaxFlows = 512;
    private const double EndMs = 5000; // これより長い空白は、途切れではなく対戦の終了とみなす

    private sealed class Flow { public long Last; public int Packets, Steady, Idle; public double Max; }
    private static readonly Lock Gate = new();
    private static readonly Dictionary<int, Flow> Flows = [];
    private static readonly List<int> Dead = [];
    private static readonly List<FlowGap> Gaps = new(64);
    private static readonly Dictionary<int, long> Bytes = [];
    private static int _target; private static double _warnMs = 100; private static bool _countBytes;

    public static void SetTarget(int pid, double warnMs)
    {
        lock (Gate) { if (pid != _target) { Flows.Clear(); Gaps.Clear(); } _target = pid; _warnMs = warnMs; }
    }

    internal static void Record(ushort id, ReadOnlySpan<byte> p, long fileTime)
    {
        if (p.Length < 20) return;
        int pid = BinaryPrimitives.ReadInt32LittleEndian(p);
        lock (Gate)
        {
            if (_countBytes)
            {
                System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(Bytes, pid, out _) += BinaryPrimitives.ReadUInt32LittleEndian(p[4..]);
            }
            if (id is not (43 or 59) || pid != _target || pid == 0) return;
            int addr = id == 43 ? 12 : 36; // 宛先と送信元のアドレス・ポートをまとめてハッシュにする
            if (p.Length < 8 + addr) return;
            var h = new HashCode(); h.AddBytes(p.Slice(8, addr)); int key = h.ToHashCode();
            if (!Flows.TryGetValue(key, out var f)) { if (Flows.Count >= MaxFlows) return; Flows[key] = f = new(); }
            if (f.Last != 0)
            {
                double ms = (fileTime - f.Last) / 10_000.0;
                if (ms is > 0 and < EndMs)
                {
                    if (ms > f.Max) f.Max = ms;
                    if (f.Steady >= SteadySeconds && ms >= _warnMs && Gaps.Count < 64) Gaps.Add(new(DateTimeOffset.FromFileTime(fileTime).ToUnixTimeMilliseconds(), (float)ms));
                }
            }
            f.Last = fileTime; f.Packets++;
        }
    }

    /// <summary>1秒ごとに呼ぶ。毎秒20個以上の受信が5秒続いた流れを「対戦中」とみなす。</summary>
    public static FlowStats Take(List<FlowGap> gaps)
    {
        lock (Gate)
        {
            gaps.Clear(); gaps.AddRange(Gaps); Gaps.Clear(); Dead.Clear();
            Flow? best = null; FlowStats r = default;
            foreach (var (k, f) in Flows)
            {
                if (f.Packets >= SteadyPackets) f.Steady++;
                f.Idle = f.Packets == 0 ? f.Idle + 1 : 0;
                if (f.Idle >= IdleSeconds) { Dead.Add(k); continue; }
                if (f.Steady >= SteadySeconds && (best is null || f.Packets > best.Packets)) { best = f; r = new(true, f.Packets, (float)f.Max); }
            }
            foreach (var f in Flows.Values) { f.Packets = 0; f.Max = 0; }
            foreach (var k in Dead) Flows.Remove(k);
            return r;
        }
    }

    public static void BeginBytes() { lock (Gate) { Bytes.Clear(); _countBytes = true; } }

    /// <summary>計測中に最も通信したプロセス（ゲームを除く）。</summary>
    public static (int pid, long bytes) EndBytes()
    {
        lock (Gate)
        {
            _countBytes = false; (int, long) top = default;
            foreach (var (pid, n) in Bytes) if (pid != _target && n > top.Item2) top = (pid, n);
            Bytes.Clear(); return top;
        }
    }
}
