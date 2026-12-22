namespace LagTech.Core;

/// <summary>
/// スタッフが確認済みにした注意・異常。画面の表示だけに使い、記録や開場前チェックの結果は変えない。
/// 直ってから再発したとき、悪化したとき、確認した後に新しく起きたときは、確認済みを外してまた知らせる。
/// </summary>
public sealed class AckBook
{
    // 温度や負荷のように境目を行き来する値は、しばらく収まってから「直った」とみなす
    private const long SettleMs = 60_000;
    private sealed class Ack { public Level Level; public long At, LastSeen; }
    private readonly Dictionary<(string, string), Ack> _acks = [];

    public bool Any { get { lock (_acks) return _acks.Count > 0; } }
    public bool Has(CheckResult r) { lock (_acks) return r.Level >= Level.Warn && _acks.ContainsKey((r.Category, r.Item)); }
    public void Add(CheckResult r, long now) { if (r.Level < Level.Warn) return; lock (_acks) _acks[(r.Category, r.Item)] = new() { Level = r.Level, At = now, LastSeen = now }; }
    public void Remove(CheckResult r) { lock (_acks) _acks.Remove((r.Category, r.Item)); }
    public void Clear() { lock (_acks) _acks.Clear(); }

    /// <summary>毎秒呼ぶ。画面を閉じている間の再発も見逃さないよう、監視側で行う。</summary>
    public void Update(IReadOnlyList<CheckResult> results, long now)
    {
        lock (_acks)
            foreach (var (key, a) in _acks.ToList())
            {
                var r = results.FirstOrDefault(x => (x.Category, x.Item) == key);
                if (r is null || r.Level < Level.Warn) { if (now - a.LastSeen > (key.Item1 is "GPU" or "CPU" or "ネットワーク" ? SettleMs : 0)) _acks.Remove(key); }
                else if (r.Level > a.Level || r.EventAt > a.At) _acks.Remove(key);
                else a.LastSeen = now;
            }
    }
}
