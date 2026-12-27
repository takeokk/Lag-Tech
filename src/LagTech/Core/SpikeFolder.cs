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
    // 60fps で2コマ続けて抜けると 50ms になり、対戦中は1回でも体感できる。わずかな揺れの分だけ低くする。
    // それより小さいものは、続いたときだけ「異常」とする
    public const double HugeMs = 48;
    private const long BigWindowMs = 60_000, BigCooldownMs = 5 * 60_000; private const int BigCount = 3;
    private const long StartupMs = 30_000, PlayGapMs = 10_000, LoadGapMs = 30_000, CauseAfterMs = 60_000; private const int MaxCauses = 60;

    private sealed class Group { public bool Loading; public long Start, Last; public int Count, Seconds; public double Max; public bool Huge; public readonly List<(long at, double ms)> Reds = []; public int RedCount, Asked; }
    private readonly Queue<(long at, int count, double max)> _waiting = [];
    private readonly Queue<long> _loadAt = [], _sceneAt = []; private readonly List<(long at, double ms)> _big = []; private long _alertAt = long.MinValue / 2;
    private long _firstFrame; private Group? _group;

    public double CritMs { get; set; } = critMs;

    /// <summary>ゲームが使う CPU と読み込み量から、シェーダーのコンパイルやローディングの最中かを推定する。</summary>
    /// <param name="gameCpu">PC 全体に対する割合（%）</param>
    public static bool LooksLoading(float gameCpu, float gameReadMBps, float gpuUtil) =>
        gameReadMBps >= 50 || (gameCpu >= 50 && !(gpuUtil >= 60)); // 対戦中は GPU も働くので、CPU だけが高いときに限る

    /// <summary>場面の切り替わりなど、少しでも読み込んでいるか。読み込み中とは扱わないが、「続いている」には数えない。</summary>
    public static bool LooksScene(float gameReadMBps) => gameReadMBps >= 5;

    /// <summary>毎秒1回呼ぶ。</summary>
    public List<Output> Step(long now, bool hasFrames, bool loading, IReadOnlyList<(long at, double ms)> spikes, bool scene = false)
    {
        var r = new List<Output>();
        StepCore(now, hasFrames, loading, spikes.Count > 0 ? (spikes[0].at, spikes.Count, spikes.Max(x => x.ms)) : null, r, scene);
        return r;
    }

    /// <summary>監視ループ用。出力リストを再利用して毎秒のメモリ確保を避ける。</summary>
    public void Step(long now, bool hasFrames, bool loading, IReadOnlyList<Providers.FrameSpike> spikes, List<Output> output, bool scene)
    {
        output.Clear();
        (long, int, double)? batch = null;
        if (spikes.Count > 0)
        {
            double max = spikes[0].Ms;
            for (int i = 1; i < spikes.Count; i++) if (spikes[i].Ms > max) max = spikes[i].Ms;
            batch = (spikes[0].UnixMs, spikes.Count, max);
        }
        StepCore(now, hasFrames, loading, batch, output, scene);
    }

    private void StepCore(long now, bool hasFrames, bool loading, (long at, int count, double max)? batch, List<Output> r, bool scene)
    {
        if (hasFrames && _firstFrame == 0) _firstFrame = now;
        if (loading) _loadAt.Enqueue(now);
        if (scene) _sceneAt.Enqueue(now);
        while (_sceneAt.TryPeek(out long st) && st < now - 20_000) _sceneAt.Dequeue();
        while (_loadAt.TryPeek(out long lt) && lt < now - LoadWindowMs) _loadAt.Dequeue();
        if (batch is { } b) _waiting.Enqueue(b);
        while (_waiting.TryPeek(out var w) && now - w.at >= DelayMs) { _waiting.Dequeue(); Add(w, r); }
        if (_group is { Asked: 0 } c && now - c.Start >= CauseAfterMs) AskCause(c, r); // 長く続くときは、収まるのを待たない
        if (_group is { } g && now - g.Last > (g.Loading ? LoadGapMs : PlayGapMs) + DelayMs) Close(r);
    }

    public bool IsLoading(long at) => (_firstFrame != 0 && at < _firstFrame + StartupMs)
        || (_loadAt.Count <= MaxLoadSeconds && HasNear(_loadAt, at));

    private static bool HasNear(Queue<long> q, long at)
    {
        long min = at - BeforeMs, max = at + AfterMs;
        foreach (long t in q) if (t >= min && t <= max) return true;
        return false;
    }

    /// <summary>ゲームの終了や Lag-Tech の終了時に、残りを書き出す。</summary>
    public List<Output> Finish()
    {
        var r = new List<Output>();
        while (_waiting.TryDequeue(out var w)) Add(w, r);
        Close(r); _firstFrame = 0; _loadAt.Clear(); _sceneAt.Clear(); _big.Clear();
        return r;
    }

    private void Add((long at, int count, double max) w, List<Output> r)
    {
        bool loading = IsLoading(w.at), huge = !loading && w.max >= HugeMs && !IsScene(w.at);
        if (_group is { } g && (g.Loading != loading || w.at - g.Last > (loading ? LoadGapMs : PlayGapMs))) Close(r);
        if (_group is null)
        {
            _group = new() { Loading = loading, Start = w.at };
            // プレイ中の最初の1回はすぐ知らせる
            if (!loading && !huge) r.Add(new(w.at, Level.Warn, $"カクつき 最大 {w.max:0.0}ms（{w.count}回）"));
        }
        // 一続きのカクつきの中では、最初の1回だけを赤で知らせる
        if (huge && !_group.Huge) { _group.Huge = true; r.Add(new(w.at, Level.Bad, $"大きなカクつき 最大 {w.max:0.0}ms（{w.count}回）")); }
        _group.Last = Math.Max(_group.Last, w.at); _group.Count += w.count; _group.Seconds++;
        _group.Max = Math.Max(_group.Max, w.max);
        if (w.max <= CritMs) return;
        if (!loading) CountBig(w.at, w.max, r);
        _group.RedCount++; _group.Reds.Add((w.at, w.max));
        if (_group.Reds.Count > MaxCauses) _group.Reds.Remove(_group.Reds.MinBy(x => x.ms));
    }

    private bool IsScene(long at) => HasNear(_sceneAt, at);

    /// <summary>大きなカクつきが1分に3回以上続いたら「異常」を出す。同じ知らせは5分に1回まで。</summary>
    private void CountBig(long at, double ms, List<Output> r)
    {
        if (IsScene(at)) return;
        _big.Add((at, ms)); _big.RemoveAll(x => at - x.at > BigWindowMs);
        if (_big.Count < BigCount || at - _alertAt < BigCooldownMs) return;
        _alertAt = at; r.Add(new(at, Level.Bad, $"大きなカクつきが続いています（1分以内に{_big.Count}回、最大 {_big.Max(x => x.ms):0.0}ms）"));
    }

    private void Close(List<Output> r)
    {
        if (_group is not { } g) return;
        _group = null;
        string span = g.Last - g.Start < 1000 ? $"{Time(g.Start)}" : $"{Time(g.Start)}〜{Time(g.Last)}";
        if (g.Loading) r.Add(new(g.Last, Level.Info, $"読み込み・準備中のカクつき 計{g.Count}回 最大 {g.Max:0.0}ms（{span}）"));
        else if (g.Seconds > 1) r.Add(new(g.Last, Level.Warn, $"続いたカクつきのまとめ 計{g.Count}回 最大 {g.Max:0.0}ms（{span}）"));
        AskCause(g, r);
    }

    /// <summary>大きなカクつきが起きた時刻すべての原因を調べるよう頼む。前に調べてから増えていなければ、二度は調べない。</summary>
    private void AskCause(Group g, List<Output> r)
    {
        if (g.Loading || g.Asked == g.RedCount) return;
        g.Asked = g.RedCount;
        long from = g.Reds.Min(x => x.at), to = g.Reds.Max(x => x.at); var times = g.Reds.OrderByDescending(x => x.ms).Select(x => x.at).ToArray();
        string span = to - from < 1000 ? Time(from) : $"{Time(from)}〜{Time(to)}";
        r.Add(new(times[0], Level.Info, $"{span} の{(times.Length > 1 ? "大きな" : "")}カクつき（{(times.Length > 1 ? "最大 " : "")}{g.Max:0.0}ms）の原因候補: ", times));
    }

    private static string Time(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime.ToString("HH:mm:ss");
}
