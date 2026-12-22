using System.Diagnostics.Eventing.Reader;

namespace LagTech.Providers;

public sealed record PastFault(DateTime LocalTime, string Kind, string Message, bool CurrentBoot);
public sealed record FaultHistory(IReadOnlyList<PastFault> Items, DateTime? OldestRecord, bool Readable);

/// <summary>Windows の System ログから過去の異常を読む。起動時に1回だけ呼ぶ。</summary>
public static class EventLogProvider
{
    public static FaultHistory Read(DateTime bootUtc, int days = 14)
    {
        const string q = "*[System[TimeCreated[timediff(@SystemTime) <= {0}] and (" +
            "(Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41) or " +
            "(Provider[@Name='Microsoft-Windows-WHEA-Logger'] and (Level=1 or Level=2 or Level=3)) or " +
            "(Provider[@Name='Display'] and EventID=4101))]]";
        var items = new List<PastFault>();
        try
        {
            using var r = new EventLogReader(new EventLogQuery("System", PathType.LogName, string.Format(q, days * 86_400_000L)) { ReverseDirection = true });
            for (int i = 0; i < 50; i++)
            {
                using var e = r.ReadEvent();
                if (e is null) break;
                if (e.TimeCreated is not { } t) continue;
                bool cur = t.ToUniversalTime() >= bootUtc.AddSeconds(-5);
                items.Add(e.ProviderName switch
                {
                    // 41 は再起動した後に書かれるので、内容は「その前の起動」の異常終了
                    "Microsoft-Windows-Kernel-Power" => new(t, "予期しない再起動", Bugcheck(e), false),
                    "Display" => new(t, "GPUドライバー停止", "表示ドライバーが応答を停止し、回復しました", cur),
                    _ => new(t, "ハードウェアエラー", $"WHEA イベント {e.Id}", cur),
                });
            }
            return new(items, Oldest(), true);
        }
        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException) { return new(items, null, false); }
    }

    private static string Bugcheck(EventRecord e)
    {
        uint code = 0;
        try { if (e.Properties.Count > 0) code = Convert.ToUInt32(e.Properties[0].Value); } catch (Exception x) when (x is InvalidCastException or FormatException or OverflowException) { }
        return code == 0 ? "電源断・強制終了・フリーズの可能性" : $"ブルースクリーン 0x{code:X}";
    }

    private static DateTime? Oldest()
    {
        using var r = new EventLogReader(new EventLogQuery("System", PathType.LogName));
        using var e = r.ReadEvent();
        return e?.TimeCreated;
    }
}
