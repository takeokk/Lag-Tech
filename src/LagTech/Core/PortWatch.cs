using LagTech.Providers;

namespace LagTech.Core;

/// <summary>
/// 同じ USB ポートで、同じ機器の切断と再接続が続いていないかを見る。
/// 大会では対戦者の交代で抜き差しが多いため、すぐにつながり直したものだけを数える。
/// </summary>
public sealed class PortWatch
{
    private const long ReturnMs = 10_000, WindowMs = 10 * 60_000; private const int WarnCount = 3;
    private readonly Dictionary<(string port, int vid, int pid), long> _gone = [];
    private readonly List<(string port, long at)> _returns = [];

    /// <summary>機器の一覧が変わるたびに呼ぶ。続いているポートがあれば、その説明を返す。</summary>
    public List<string> Step(long now, IReadOnlyList<ControllerInfo> before, IReadOnlyList<ControllerInfo> after)
    {
        // 1つの機器が複数の項目（ゲームパッドとキーボードなど）として見えるため、機器ごとにまとめる
        static HashSet<(string, int, int)> Keys(IReadOnlyList<ControllerInfo> l) => [.. l.Where(c => c.Port.Length > 0).Select(c => (c.Port, c.Vid, c.Pid))];
        var old = Keys(before); var cur = Keys(after); var r = new List<string>();
        foreach (var k in old.Except(cur)) _gone[k] = now;
        if (_gone.Count > 0)
            foreach (var k in _gone.Where(x => now - x.Value > ReturnMs).Select(x => x.Key).ToList()) _gone.Remove(k);
        _returns.RemoveAll(x => now - x.at > WindowMs);
        foreach (var k in cur.Except(old))
        {
            if (!_gone.Remove(k, out long at) || now - at > ReturnMs) continue;
            string port = k.Item1; _returns.Add((port, now)); int n = _returns.Count(x => x.port == port);
            if (n >= WarnCount) r.Add($"USB ポート {port} で、切断と再接続が続いています（10分間に{n}回）。別のポートで試してください");
        }
        return r;
    }
}
