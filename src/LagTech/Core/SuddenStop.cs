using LagTech.Providers;

namespace LagTech.Core;

/// <summary>前回、Lag-Tech が記録している途中で PC が突然止まったこと。</summary>
/// <param name="Last">止まる直前の計測値。突然の電源断では、最大1分ほど前のもの</param>
/// <param name="Text">ブルースクリーンの番号など</param>
/// <param name="Count">14日間の「予期しない再起動」の件数</param>
public sealed record SuddenStop(StopCause Cause, LastSample Last, string Text, int Count)
{
    /// <summary>
    /// Windows の「予期しない再起動」と、途切れた記録の両方があるときだけ返す。
    /// 記録が途切れただけなら、普通のシャットダウンや Lag-Tech だけの終了かもしれない。
    /// </summary>
    public static SuddenStop? Find(IReadOnlyList<PastSession> past, BootInfo boot, IReadOnlyList<PastFault> faults)
    {
        if (past.FirstOrDefault(p => p.BootId != boot.BootId) is not { CleanExit: false, Last: { } last }) return null;
        // 再起動の記録は、起動した直後に書かれる
        var f = faults.FirstOrDefault(x => x.Stop != StopCause.None && x.LocalTime.ToUniversalTime() is var t && t >= boot.StartedUtc.AddMinutes(-2) && t <= boot.StartedUtc.AddMinutes(10));
        return f is null ? null : new(f.Stop, last, f.Message, faults.Count(x => x.Stop != StopCause.None));
    }
}
