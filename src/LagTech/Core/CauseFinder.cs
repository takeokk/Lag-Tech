using LagTech.Profiles;

namespace LagTech.Core;

/// <summary>「今ラグった」の前後のデータから原因候補を並べる。断定はしない。</summary>
public static class CauseFinder
{
    public static List<string> Find(IReadOnlyList<Sample> samples, IReadOnlyList<LagEvent> events, long atMs, Profile profile, long windowMs = 30_000)
    {
        var s = samples.Where(x => Math.Abs(x.UnixMs - atMs) <= windowMs).ToList();
        var e = events.Where(x => Math.Abs(x.UnixMs - atMs) <= windowMs && x.Kind != EventKind.Marker && x.Kind != EventKind.Settings).ToList();
        var r = new List<string>();
        foreach (var g in e.Where(x => x.Kind != EventKind.FrameSpike && x.Level >= Level.Warn).GroupBy(x => x.Kind).OrderByDescending(g => g.Max(x => x.Level)))
        {
            var near = g.MinBy(x => Math.Abs(x.UnixMs - atMs))!;
            double d = (near.UnixMs - atMs) / 1000.0;
            r.Add($"{near.Message}（{(d >= 0 ? "+" : "−")}{Math.Abs(d):0}秒）");
        }
        if (s.Any(x => x.CpuMaxCore >= 98) && !e.Any(x => x.Kind == EventKind.ProcessSpike)) r.Add("CPU の1コアが上限に達していました");
        if (s.Any(x => x.GpuUtil >= 98)) r.Add("GPU 使用率が上限に達していました");
        if (s.Any(x => x.DiskMs >= 50)) r.Add($"ディスクの応答が遅くなっていました（最大 {s.Where(x => !float.IsNaN(x.DiskMs)).Max(x => x.DiskMs):0}ms）");
        if (s.Any(x => x.Dpc >= 10)) r.Add("ドライバーの割り込み処理が増えていました");
        if (s.Any(x => x.Loading)) r.Add("ゲームの読み込み・準備と重なっています");
        int spikes = s.Sum(x => x.Spikes);
        if (r.Count == 0) r.Add(spikes > 0 ? $"カクつきを{spikes}回検知しましたが、PC側に原因は見当たりません" : "PC側に異常は見当たりません。モニター・コントローラー・通信も確認してください");
        else if (spikes > 0) r.Insert(0, $"カクつき {spikes}回を検知");
        var (place, text) = NetLocator.Locate(s, profile);
        if (place != LagPlace.None) { r.RemoveAll(x => x.StartsWith("PC側に異常は", StringComparison.Ordinal)); r.Insert(0, "疑わしい場所: " + text); }
        return r;
    }
}
