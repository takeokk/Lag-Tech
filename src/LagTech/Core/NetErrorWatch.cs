namespace LagTech.Core;

/// <summary>
/// 有線の通信エラーと破棄を、直近1分のうち何秒で起きたかで判定する。続けて起きたかは問わない（接触不良は途切れ途切れに出るため）。
/// エラーはケーブルや端子の不良で出るので少なくても拾い、破棄は大きなダウンロードの直後などにも出るので多いときだけ拾う。
/// </summary>
internal sealed class NetErrorWatch
{
    private const long WindowMs = 60_000, ErrorsPerSec = 1, DiscardsPerSec = 10;
    private const int ErrorSec = 3, DiscardSec = 5;
    private readonly Queue<(long at, long count)> _errors = [], _discards = [];

    /// <summary>毎秒1回呼ぶ。</summary>
    /// <param name="wired">有線でつながっているか。Wi-Fi では破棄が日常的に起きるため、数えない</param>
    public (string? Errors, string? Discards) Step(long now, bool wired, long errors, long discards)
    {
        if (!wired) { _errors.Clear(); _discards.Clear(); return default; }
        return (
            Add(_errors, now, errors, ErrorsPerSec) >= ErrorSec ? $"有線の通信でエラーが出ています（{Text(_errors)}）。LANケーブルや端子を確認してください" : null,
            Add(_discards, now, discards, DiscardsPerSec) >= DiscardSec ? $"有線の通信で破棄が増えています（{Text(_discards)}）。大きな通信が重なっていないか確認してください" : null);
    }

    private static int Add(Queue<(long at, long count)> q, long now, long count, long min)
    {
        while (q.TryPeek(out var x) && now - x.at >= WindowMs) q.Dequeue();
        if (count >= min) q.Enqueue((now, count));
        return q.Count;
    }

    private static string Text(Queue<(long at, long count)> q) => $"直近1分のうち{q.Count}秒、計{q.Sum(x => x.count)}件";
}
