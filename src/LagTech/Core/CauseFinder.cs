using LagTech.Profiles;
using LagTech.Providers;

using System.Text.RegularExpressions;

namespace LagTech.Core;

/// <summary>「今ラグった」の前後のデータから原因候補を並べる。断定はしない。</summary>
public static partial class CauseFinder
{
    public static List<string> Find(IReadOnlyList<Sample> samples, IReadOnlyList<LagEvent> events, long atMs, Profile profile, long windowMs = 30_000, IReadOnlyList<PastFault>? faults = null)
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
        AddCorrected(faults, t => Math.Abs(t - atMs) <= windowMs, r);
        AddLoads(s, e.Any(x => x.Kind == EventKind.ProcessSpike), r);
        if (s.Any(x => x.Loading)) r.Add("ゲームの読み込み・準備と重なっています");
        int spikes = s.Sum(x => x.Spikes);
        if (r.Count == 0) r.Add(spikes > 0 ? $"カクつきを{spikes}回検知しましたが、PC側に原因は見当たりません" : "PC側に異常は見当たりません。モニター・コントローラー・通信も確認してください");
        else if (spikes > 0) r.Insert(0, $"カクつき {spikes}回を検知");
        var (place, text) = NetLocator.Locate(s, profile);
        if (place != LagPlace.None) { r.RemoveAll(x => x.StartsWith("PC側に異常は", StringComparison.Ordinal)); r.Insert(0, "疑わしい場所: " + text); }
        return r;
    }

    // 訂正済みのエラーはイベントでは間引いているため、元の記録から数える
    private static void AddCorrected(IReadOnlyList<PastFault>? faults, Func<long, bool> near, List<string> r)
    {
        foreach (var g in (faults ?? []).Where(f => f.Corrected && near(new DateTimeOffset(f.LocalTime).ToUnixTimeMilliseconds())).GroupBy(f => f.Message))
            r.Add($"ハードウェアエラーの訂正が{g.Count()}件ありました: {g.Key}");
    }

    private static void AddLoads(List<Sample> s, bool processKnown, List<string> r)
    {
        if (s.Any(x => x.CpuMaxCore >= 98) && !processKnown) r.Add("CPU の1コアが上限に達していました");
        if (s.Any(x => x.GpuUtil >= 98)) r.Add("GPU 使用率が上限に達していました");
        if (s.Any(x => x.DiskMs >= 50)) r.Add($"ディスクの応答が遅くなっていました（最大 {s.Where(x => !float.IsNaN(x.DiskMs)).Max(x => x.DiskMs):0}ms）");
        if (s.Any(x => x.Dpc >= 10)) r.Add("ドライバーの割り込み処理が増えていました");
    }

    private const long SpikeBeforeMs = 5000, SpikeAfterMs = 3000, UsualMs = 30_000;
    private const float ReadMBps = 20; // 記録では、赤いカクつきの前後の6割以上、普段の3割ほどがこれを超える
    private const string NoLoad = "PC 側に目立った負荷はありません";

    [GeneratedRegex(@"[\d.]+")] private static partial Regex Numbers();

    /// <summary>続いた大きなカクつきをすべて調べ、同じ原因は1つにまとめて、何か所に当てはまるかを付ける。</summary>
    /// <param name="times">ひどい順の時刻。文中の数値は、当てはまるうち一番ひどかった所のもの</param>
    public static List<string> ForSpikes(IReadOnlyList<Sample> samples, IReadOnlyList<LagEvent> events, IReadOnlyList<long> times, string? game, IReadOnlyList<PastFault>? faults = null)
    {
        if (times.Count == 0) return [];
        var each = times.Select(t => ForSpike(samples, events, t, game, faults)).ToList();
        if (each.Count == 1) return each[0];
        int none = each.Count(x => x[0].StartsWith(NoLoad, StringComparison.Ordinal));
        if (none == each.Count) return each[0];
        var r = each.Where(x => !x[0].StartsWith(NoLoad, StringComparison.Ordinal)).SelectMany(x => x.DistinctBy(Key)).GroupBy(Key)
            .OrderByDescending(g => g.Count()).Select(g => $"{g.First()}［{each.Count}か所中{g.Count()}か所］").ToList();
        if (none > 0) r.Add($"残り{none}か所は、{NoLoad}");
        return r;
        static string Key(string text) => Numbers().Replace(text, "");
    }

    /// <summary>
    /// 1つのカクつきの原因候補。押した時刻がずれる「今ラグった」と違い、起きた時刻が分かっているので、直前と直後だけを見る。
    /// 通信はカクつき（描画の遅れ）の原因になりにくいため、含めない。
    /// </summary>
    /// <param name="game">ゲームのプロセス名（拡張子なし）</param>
    public static List<string> ForSpike(IReadOnlyList<Sample> samples, IReadOnlyList<LagEvent> events, long atMs, string? game, IReadOnlyList<PastFault>? faults = null)
    {
        bool Near(long t) => t >= atMs - SpikeBeforeMs && t <= atMs + SpikeAfterMs;
        bool IsGame(string text) => game is not null && text.StartsWith(game, StringComparison.OrdinalIgnoreCase);
        var s = samples.Where(x => Near(x.UnixMs)).ToList(); var r = new List<string>();
        var e = events.Where(x => Near(x.UnixMs) && x.Level >= Level.Warn && !IsGame(x.Message)
            && x.Kind is not (EventKind.FrameSpike or EventKind.Marker or EventKind.Settings or EventKind.Network or EventKind.Receive)).ToList();
        r.AddRange(e.OrderByDescending(x => x.Level).Select(x => x.Message).Distinct());

        AddCorrected(faults, Near, r);

        // 同じ知らせは間隔を空けて出すため、イベントになかったものを計測値で補う
        bool process = e.Any(x => x.Kind == EventKind.ProcessSpike), gpu = e.Any(x => x.Kind == EventKind.GpuThrottle);
        if (!gpu && s.Any(x => (x.GpuReasons & GpuReason.PowerBrake) != 0)) r.Add(Diagnosis.PowerBrakeText);
        if (!gpu && (s.Any(x => (x.GpuReasons & GpuReason.HwThermal) != 0) || s.Count(x => (x.GpuReasons & GpuReason.SwThermal) != 0) >= 3)) r.Add("GPU が温度の制限で性能を下げていました");
        if (!process && s.Where(x => x.TopProcess is { } n && !IsGame(n)).OrderByDescending(x => x.TopProcessCpu).FirstOrDefault() is { TopProcessCpu: >= 10 } top)
        { r.Add($"{Monitor.Friendly(top.TopProcess)} が CPU を {top.TopProcessCpu:0}% 使用"); process = true; }
        AddLoads(s, process, r);
        if (s.Any(x => x.Mem >= 95)) r.Add("メモリの空きがほとんどありませんでした");
        if (s.Count > 0)
        {
            float read = s.Max(x => x.GameReadMBps), cpu = s.Max(x => x.GameCpu);
            if (read >= ReadMBps) r.Add($"場面の切り替わり・読み込みの可能性（ゲームが {read:0}MB/秒 で読み込み）");
            var usual = samples.Where(x => x.UnixMs < atMs - SpikeBeforeMs && x.UnixMs >= atMs - SpikeBeforeMs - UsualMs).ToList();
            if (usual.Count >= 10 && usual.Average(x => x.GameCpu) is var normal && cpu >= normal + 10 && cpu >= normal * 1.5) r.Add($"ゲーム自身の処理が急に増えていました（CPU {normal:0}% → {cpu:0}%）");
        }
        if (r.Count == 0) r.Add(NoLoad + "。ゲーム側の処理の可能性があります");
        return r;
    }
}
