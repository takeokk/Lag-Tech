using System.Diagnostics.Eventing.Reader;

namespace LagTech.Core;

public enum BootType { Normal, FastStartup, Resume, Unknown }

/// <summary>今回の Windows 起動を表す。高速スタートアップでは稼働時間がリセットされないため、イベントログを優先する。</summary>
public sealed record BootInfo(string BootId, DateTime StartedUtc, BootType Type, bool Estimated)
{
    public static BootInfo Detect()
    {
        try
        {
            var q = new EventLogQuery("System", PathType.LogName,
                "*[System[Provider[@Name='Microsoft-Windows-Kernel-Boot'] and (EventID=27)]]") { ReverseDirection = true };
            using var reader = new EventLogReader(q);
            using var rec = reader.ReadEvent();
            if (rec?.TimeCreated is { } t)
            {
                uint type = rec.Properties.Count > 0 ? Convert.ToUInt32(rec.Properties[0].Value) : uint.MaxValue;
                return FromEvent(t.ToUniversalTime(), type);
            }
        }
        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException or InvalidCastException or FormatException) { }
        return FromUptime(DateTime.UtcNow, Environment.TickCount64);
    }

    public static BootInfo FromEvent(DateTime utc, uint type) => new(MakeId(utc), utc, type switch
    {
        0 => BootType.Normal, 1 => BootType.FastStartup, 2 => BootType.Resume, _ => BootType.Unknown,
    }, false);

    // 逆算した時刻は数秒ずれるため、分単位に丸めて同じ起動が同じ ID になりやすくする
    public static BootInfo FromUptime(DateTime nowUtc, long uptimeMs)
    {
        var t = nowUtc.AddMilliseconds(-uptimeMs);
        t = new DateTime((t.Ticks + TimeSpan.TicksPerMinute / 2) / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute, DateTimeKind.Utc);
        return new(MakeId(t), t, BootType.Unknown, true);
    }

    private static string MakeId(DateTime utc) => "b" + utc.ToString("yyyyMMddHHmmss");

    public string TypeText => Type switch
    {
        BootType.Normal => "通常起動", BootType.FastStartup => "高速スタートアップ", BootType.Resume => "休止から復帰", _ => "起動の種類は不明",
    } + (Estimated ? "（推定）" : "");
}
