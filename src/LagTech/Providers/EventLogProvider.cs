using System.Collections.Concurrent;
using System.Diagnostics.Eventing.Reader;

namespace LagTech.Providers;

/// <summary>「予期しない再起動」の種類。それ以外の異常は None</summary>
public enum StopCause { None, Unknown, BlueScreen, PowerButton }

/// <param name="Corrected">ハードウェアが自動で訂正したエラー。動作は続いている</param>
public sealed record PastFault(DateTime LocalTime, string Kind, string Message, bool CurrentBoot, bool Corrected = false, StopCause Stop = StopCause.None);
public sealed record FaultHistory(IReadOnlyList<PastFault> Items, DateTime? OldestRecord, bool Readable)
{
    /// <summary>新しく起きたものを先頭に加える。訂正済みは上限までしか持たない。</summary>
    public FaultHistory With(IReadOnlyList<PastFault> added)
    {
        int corrected = 0;
        return this with { Items = [.. added.Concat(Items).OrderByDescending(f => f.LocalTime).Where(f => !f.Corrected || ++corrected <= EventLogProvider.MaxCorrected)] };
    }
}

/// <summary>Windows の System ログから異常を読む。過去の分は起動時に1回だけ読み、その後に起きたものは FaultWatcher が受け取る。</summary>
public static class EventLogProvider
{
    public const int MaxCorrected = 1000;
    private const string Whea = "Provider[@Name='Microsoft-Windows-WHEA-Logger'] and ";
    private const string Severe = "(Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41) or (" + Whea + "(Level=1 or Level=2)) or (Provider[@Name='Display'] and EventID=4101)";
    internal const string Query = "*[System[" + Severe + " or (" + Whea + "Level=3)]]";

    public static FaultHistory Read(DateTime bootUtc, int days = 14)
    {
        var items = new List<PastFault>();
        try
        {
            Collect(items, Severe, 50, bootUtc, days);
            // 訂正済みのエラーは大量に出ることがあるため、重大なものを押し出さないように分けて読む
            Collect(items, Whea + "Level=3", MaxCorrected, bootUtc, days);
            return new(items, Oldest(), true);
        }
        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException) { return new(items, null, false); }
    }

    /// <summary>新しい順に、最大 max 件を加える。</summary>
    private static void Collect(List<PastFault> items, string which, int max, DateTime bootUtc, int days)
    {
        string q = $"*[System[TimeCreated[timediff(@SystemTime) <= {days * 86_400_000L}] and ({which})]]";
        using var r = new EventLogReader(new EventLogQuery("System", PathType.LogName, q) { ReverseDirection = true });
        for (int i = 0; i < max; i++)
        {
            using var e = r.ReadEvent();
            if (e is null) break;
            if (Parse(e, bootUtc) is { } f) items.Add(f);
        }
    }

    internal static PastFault? Parse(EventRecord e, DateTime bootUtc)
    {
        if (e.TimeCreated is not { } t) return null;
        bool cur = t.ToUniversalTime() >= bootUtc.AddSeconds(-5);
        return e.ProviderName switch
        {
            // 41 は再起動した後に書かれるので、内容は「その前の起動」の異常終了
            "Microsoft-Windows-Kernel-Power" => Unexpected(t, Number(e, 0), Number(e, 6)),
            "Display" => new(t, "GPUドライバー停止", "表示ドライバーが応答を停止し、回復しました", cur),
            _ => new(t, "ハードウェアエラー", $"{Part(e.Id)}（WHEA イベント {e.Id}）", cur, e.Level == 3),
        };
    }

    private static string Part(int id) => id switch { 17 => "PCI Express", 18 or 19 => "CPU", 20 => "AMD ノースブリッジ", 46 or 47 => "メモリ", _ => "部品は不明" };

    /// <param name="bugcheck">ブルースクリーンの番号（BugcheckCode）。なければ 0</param>
    /// <param name="button">電源ボタンが押された時刻（PowerButtonTimestamp）。長押しで切ったときに入る</param>
    internal static PastFault Unexpected(DateTime t, ulong bugcheck, ulong button) =>
        bugcheck != 0 ? new(t, "予期しない再起動", $"ブルースクリーン 0x{bugcheck:X}", false, Stop: StopCause.BlueScreen)
        : button != 0 ? new(t, "予期しない再起動", "電源ボタンの長押しで切られた可能性", false, Stop: StopCause.PowerButton)
        : new(t, "予期しない再起動", "電源断・強制終了・フリーズの可能性", false, Stop: StopCause.Unknown);

    private static ulong Number(EventRecord e, int index)
    {
        try { return e.Properties.Count > index ? Convert.ToUInt64(e.Properties[index].Value) : 0; }
        catch (Exception x) when (x is InvalidCastException or FormatException or OverflowException) { return 0; }
    }

    private static DateTime? Oldest()
    {
        using var r = new EventLogReader(new EventLogQuery("System", PathType.LogName));
        using var e = r.ReadEvent();
        return e?.TimeCreated;
    }
}

/// <summary>起動中に起きた異常を、Windows からの通知で受け取る。定期的に読みに行かないので、何も起きなければ負荷はない。</summary>
/// <param name="existing">すでにある記録も受け取る（動作確認用）</param>
public sealed class FaultWatcher(DateTime bootUtc, bool existing = false) : IDisposable
{
    private const int MaxWaiting = 1000; // 大量に出続けても、メモリを使い切らない
    private readonly ConcurrentQueue<PastFault> _new = new();
    private EventLogWatcher? _watcher;

    public void Start()
    {
        try
        {
            var w = new EventLogWatcher(new EventLogQuery("System", PathType.LogName, EventLogProvider.Query), null, existing);
            w.EventRecordWritten += OnWritten; _watcher = w; w.Enabled = true;
        }
        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException) { Dispose(); } // 読めない PC では、起動時の分だけを使う
    }

    // 別スレッドから呼ばれる。ここで例外を出すと、アプリごと落ちる
    private void OnWritten(object? sender, EventRecordWrittenEventArgs a)
    {
        try
        {
            using var e = a.EventRecord;
            if (e is not null && _new.Count < MaxWaiting && EventLogProvider.Parse(e, bootUtc) is { } f) _new.Enqueue(f);
        }
        catch (Exception x) when (x is EventLogException or ObjectDisposedException or InvalidOperationException) { }
    }

    /// <summary>前回から後に起きたもの。なければ null。</summary>
    public List<PastFault>? Take()
    {
        if (_new.IsEmpty) return null;
        var r = new List<PastFault>();
        while (_new.TryDequeue(out var f)) r.Add(f);
        return r;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _watcher, null) is not { } w) return;
        try { w.Enabled = false; } catch (Exception e) when (e is EventLogException or ObjectDisposedException) { }
        w.EventRecordWritten -= OnWritten;
        w.Dispose();
    }
}
