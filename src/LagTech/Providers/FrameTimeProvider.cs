namespace LagTech.Providers;

public readonly record struct FrameSpike(long UnixMs, float Ms);
/// <param name="Fps">描画時刻の間隔から求めた値。イベントはまとめて届くため、1秒間に届いた数では正しく測れない</param>
public readonly record struct FrameStats(int Frames, float MaxMs, float Fps);

/// <summary>DXGI の Present の時刻からフレーム間隔を集計する。OpenGL / Vulkan のゲームは対象外。</summary>
public static class FrameTimeProvider
{
    // 1秒を超える停止は fps の平均から外す。10秒を超える停止は、最小化や中断とみなして数えない
    private const double LongGapMs = 1000, IgnoreGapMs = 10_000;

    private sealed class PidState { public long Last; public int Frames; public double Max, Sum; }
    private static readonly Lock Gate = new();
    private static readonly Dictionary<int, PidState> States = [];
    private static readonly List<FrameSpike> Spikes = new(64);
    private static int _target; private static double _warnMs = 20;

    /// <param name="fileTime">100ナノ秒単位の時刻</param>
    internal static void Record(int pid, long fileTime)
    {
        lock (Gate)
        {
            if (!States.TryGetValue(pid, out var s)) States[pid] = s = new();
            if (s.Last != 0)
            {
                double ms = (fileTime - s.Last) / 10_000.0;
                if (ms is > 0 and < IgnoreGapMs)
                {
                    if (ms < LongGapMs) { s.Frames++; s.Sum += ms; }
                    if (ms > s.Max) s.Max = ms;
                    if (pid == _target && ms > _warnMs && Spikes.Count < 64)
                        Spikes.Add(new(DateTimeOffset.FromFileTime(fileTime).ToUnixTimeMilliseconds(), (float)ms));
                }
            }
            s.Last = fileTime;
        }
    }

    public static void SetTarget(int pid, double warnMs)
    {
        lock (Gate) { if (_target != pid) Spikes.Clear(); _target = pid; _warnMs = warnMs; }
    }

    /// <summary>直前の1周期分を取り出してリセットする。</summary>
    public static FrameStats Take(List<FrameSpike> spikes)
    {
        lock (Gate)
        {
            spikes.Clear(); spikes.AddRange(Spikes); Spikes.Clear();
            var r = States.TryGetValue(_target, out var t) ? new FrameStats(t.Frames, (float)t.Max, t.Sum > 0 ? (float)(t.Frames * 1000 / t.Sum) : 0) : default;
            foreach (var s in States.Values) { s.Frames = 0; s.Max = 0; s.Sum = 0; }
            if (States.Count > 256) States.Clear();
            return r;
        }
    }
}
