namespace LagTech.Core;

/// <summary>
/// カクつきを「読み込み中」と「プレイ中」に分け、続いたものを1つにまとめる。
/// 読み込み中のものも捨てずに回数と最大値を残し、判定を誤っても後から分かるようにする。
/// </summary>
public sealed class SpikeFolder(double critMs)
{
    /// <param name="CauseTimes">原因候補を調べる時刻（ひどい順）。結果を Message の後ろに付ける。null なら調べない</param>
    public readonly record struct Output(long At, Level Level, string Message, long[]? CauseTimes = null) { public bool FindCause => CauseTimes is not null; }

    // 負荷の計測は2秒おきなので、カクつきの判定を少し遅らせ、前後の負荷を見てから決める
    private const long DelayMs = 3000, BeforeMs = 5000, AfterMs = 3000;
    // 性能の低いPCでは対戦中も CPU が高いままになる。3分のうち2分を超えて続くなら、読み込みではなく普段の状態とみなす
    private const long LoadWindowMs = 180_000; private const int MaxLoadSeconds = 120;
    private const long StartupMs = 30_000, PlayGapMs = 10_000, LoadGapMs = 30_000, CauseAfterMs = 60_000; private const int MaxCauses = 60;

    private sealed class Group { public bool Loading; public long Start, Last; public int Count, Seconds; public double Max; public readonly List<(long at, double ms)> Reds = []; public int RedCount, Asked; }
    private readonly Queue<(long at, int count, double max)> _waiting = [];
    private readonly List<long> _loadAt = [];
    private long _firstFrame; private Group? _group;

    public double CritMs { get; set; } = critMs;

    /// <summary>ゲームが使う CPU と読み込み量から、シェーダーのコンパイルやローディングの最中かを推定する。</summary>
    /// <param name="gameCpu">PC 全体に対する割合（%）</param>
    public static bool LooksLoading(float gameCpu, float gameReadMBps, float gpuUtil) =>
        gameReadMBps >= 50 || (gameCpu >= 50 && !(gpuUtil >= 60)); // 対戦中は GPU も働くので、CPU だけが高いときに限る

    /// <summary>毎秒1回呼ぶ。</summary>
    public List<Output> Step(long now, bool hasFrames, bool loading, IReadOnlyList<(long at, double ms)> spikes)
    {
        var r = new List<Output>();
        StepCore(now, hasFrames, loading, spikes.Count > 0 ? (spikes[0].at, spikes.Count, spikes.Max(x => x.ms)) : null, r);
        return r;
    }

    /// <summary>監視ループ用。出力リストを再利用して毎秒のメモリ確保を避ける。</summary>
    public void Step(long now, bool hasFrames, bool loading, IReadOnlyList<Providers.FrameSpike> spikes, List<Output> output)
    {
        output.Clear();
        (long, int, double)? batch = null;
        if (spikes.Count > 0)
        {
            double max = spikes[0].Ms;
            for (int i = 1; i < spikes.Count; i++) if (spikes[i].Ms > max) max = spikes[i].Ms;
            batch = (spikes[0].UnixMs, spikes.Count, max);
        }
        StepCore(now, hasFrames, loading, batch, output);
    }

    private void StepCore(long now, bool hasFrames, bool loading, (long at, int count, double max)? batch, List<Output> r)
    {
        if (hasFrames && _firstFrame == 0) _firstFrame = now;
        if (loading) _loadAt.Add(now);
        _loadAt.RemoveAll(t => t < now - LoadWindowMs);
        if (batch is { } b) _waiting.Enqueue(b);
        while (_waiting.TryPeek(out var w) && now - w.at >= DelayMs) { _waiting.Dequeue(); Add(w, r); }
        if (_group is { Asked: 0 } c && now - c.Start >= CauseAfterMs) AskCause(c, r); // 長く続くときは、収まるのを待たない
        if (_group is { } g && now - g.Last > (g.Loading ? LoadGapMs : PlayGapMs) + DelayMs) Close(r);
    }

    public bool IsLoading(long at) => (_firstFrame != 0 && at < _firstFrame + StartupMs) 
        || (_loadAt.Count <= MaxLoadSeconds && _loadAt.Any(t => t >= at - BeforeMs && t <= at + AfterMs));

    /// <summary>ゲームの終了や Lag-Tech の終了時に、残りを書き出す。</summary>
    public List<Output> Finish()
    {
        var r = new List<Output>();
        while (_waiting.TryDequeue(out var w)) Add(w, r);
        Close(r); _firstFrame = 0; _loadAt.Clear();
        return r;
    }

    private void Add((long at, int count, double max) w, List<Output> r)
    {
        bool loading = IsLoading(w.at);
        if (_group is { } g && (g.Loading != loading || w.at - g.Last > (loading ? LoadGapMs : PlayGapMs))) Close(r);
        if (_group is null)
        {
            _group = new() { Loading = loading, Start = w.at };
            // プレイ中の最初の1回はすぐ知らせる
            if (!loading) r.Add(new(w.at, LevelOf(w.max), $"カクつき 最大 {w.max:0.0}ms（{w.count}回）"));
        }
        _group.Last = Math.Max(_group.Last, w.at); _group.Count += w.count; _group.Seconds++;
        _group.Max = Math.Max(_group.Max, w.max);
        if (LevelOf(w.max) != Level.Bad) return;
        _group.RedCount++; _group.Reds.Add((w.at, w.max));
        if (_group.Reds.Count > MaxCauses) _group.Reds.Remove(_group.Reds.MinBy(x => x.ms));
    }

    private void Close(List<Output> r)
    {
        if (_group is not { } g) return;
        _group = null;
        string span = g.Last - g.Start < 1000 ? $"{Time(g.Start)}" : $"{Time(g.Start)}〜{Time(g.Last)}";
        if (g.Loading) r.Add(new(g.Last, Level.Info, $"読み込み・準備中のカクつき 計{g.Count}回 最大 {g.Max:0.0}ms（{span}）"));
        else if (g.Seconds > 1) r.Add(new(g.Last, LevelOf(g.Max), $"続いたカクつきのまとめ 計{g.Count}回 最大 {g.Max:0.0}ms（{span}）"));
        AskCause(g, r);
    }

    /// <summary>「異常」のカクつきが起きた時刻すべての原因を調べるよう頼む。前に調べてから増えていなければ、二度は調べない。</summary>
    private void AskCause(Group g, List<Output> r)
    {
        if (g.Loading || g.Asked == g.RedCount) return;
        g.Asked = g.RedCount;
        long from = g.Reds.Min(x => x.at), to = g.Reds.Max(x => x.at); var times = g.Reds.OrderByDescending(x => x.ms).Select(x => x.at).ToArray();
        string span = to - from < 1000 ? Time(from) : $"{Time(from)}〜{Time(to)}";
        r.Add(new(times[0], Level.Info, $"{span} の{(times.Length > 1 ? "赤い" : "")}カクつき（{(times.Length > 1 ? "最大 " : "")}{g.Max:0.0}ms）の原因候補: ", times));
    }

    private Level LevelOf(double ms) => ms > CritMs ? Level.Bad : Level.Warn;
    private static string Time(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime.ToString("HH:mm:ss");
}
