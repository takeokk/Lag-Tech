using LagTech.Profiles;

namespace LagTech.Core;

public enum LagPlace { None, Pc, Lan, Line, Peer, Unknown }

/// <summary>PC・宅内LAN・回線・相手側のどこが怪しいかを、手前から順に絞り込む。</summary>
public static class NetLocator
{
    public static (LagPlace place, string text) Locate(IReadOnlyList<Sample> s, Profile p)
    {
        var n = p.Network;
        bool pc = s.Any(x => !x.Loading && x.Spikes > 0 && x.FrameMaxMs >= p.PerformanceThresholds.FrameTimeCritMs);
        bool gap = s.Any(x => x.UdpGapMs >= n.ReceiveGapWarnMs);
        var gw = Judge(s, x => x.GatewayMs, x => x.GatewayLost, v => Avg(v) > n.GatewayLatencyWarnMs || v.Max() > n.GatewayLatencyWarnMs * 5);
        var ex = Judge(s, x => x.ExternalMs, x => x.ExternalLost, v => Jitter(v) > n.ExternalJitterWarnMs || v.Max() > Avg(v) + 100);

        // ゲーム自体が止まると受信も止まって見えるため、PC 側を先に疑う
        if (pc) return (LagPlace.Pc, "このPC（描画が止まっています）");
        if (gw == true) return (LagPlace.Lan, "宅内・会場の LAN（Wi-Fi、ケーブル、ルーター）");
        if (ex == true) return (LagPlace.Line, gw is null ? "ルーターから先、または LAN（ルーターが ping に応答しないため区別できません）" : "回線・プロバイダー");
        if (gap) return ex is null ? (LagPlace.Unknown, "回線より先、または相手側（外部の確認先を設定すると区別できます）") : (LagPlace.Peer, "相手側、または相手までの経路");
        return (LagPlace.None, "");
    }

    /// <returns>true: 悪い、false: 良い、null: 応答がなく判断できない</returns>
    private static bool? Judge(IReadOnlyList<Sample> s, Func<Sample, float> ms, Func<Sample, bool> lost, Func<List<float>, bool> bad)
    {
        var v = s.Select(ms).Where(x => !float.IsNaN(x)).ToList(); int l = s.Count(lost);
        if (v.Count == 0) return l > 0 ? true : null;
        return l >= 2 || bad(v);
    }

    private static double Avg(List<float> v) => v.Average();
    private static double Jitter(List<float> v) => v.Count < 2 ? 0 : v.Zip(v.Skip(1), (a, b) => Math.Abs(a - b)).Average();
}
