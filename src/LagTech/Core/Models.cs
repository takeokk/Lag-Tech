namespace LagTech.Core;

public enum Level { Ok, Info, Warn, Bad }

public enum EventKind
{
    FrameSpike, Marker, GpuThrottle, Power, ProcessSpike, CpuThrottle, Audio, Controller, Network, Clock, Settings, Storage, Receive, HighLoad, Hardware,
}

/// <summary>1秒ごとの計測値。取得できない項目は NaN。</summary>
public struct Sample
{
    public long UnixMs;
    public float Cpu, CpuMaxCore, CpuPerf, Dpc, Mem, DiskMs;
    public float GpuUtil, GpuTemp, GpuClock, GpuPower;
    public uint GpuReasons;
    public float Fps, FrameMaxMs;
    public int Spikes;
    /// <summary>ゲームの読み込みやシェーダーのコンパイル中とみられる</summary>
    public bool Loading;
    public float GameCpu, GameReadMBps;
    public bool OnBattery, Discharging;
    public float NetInMbps, NetOutMbps;
    public long NetErrors, NetDiscards;
    public float WifiDbm, GatewayMs, ExternalMs, UdpGapMs;
    public bool GatewayLost, ExternalLost;
    public int UdpPackets;
    public string? TopProcess;
    public float TopProcessCpu;

    public static Sample Empty(long unixMs) => new()
    {
        UnixMs = unixMs, Cpu = float.NaN, CpuMaxCore = float.NaN, CpuPerf = float.NaN, Dpc = float.NaN, Mem = float.NaN,
        DiskMs = float.NaN, GpuUtil = float.NaN, GpuTemp = float.NaN, GpuClock = float.NaN, GpuPower = float.NaN,
        Fps = float.NaN, FrameMaxMs = float.NaN, NetInMbps = float.NaN, NetOutMbps = float.NaN,
        WifiDbm = float.NaN, GatewayMs = float.NaN, ExternalMs = float.NaN, UdpGapMs = float.NaN,
    };
}

public sealed record LagEvent(long UnixMs, EventKind Kind, Level Level, string Message, string BootId, string SessionId)
{
    public DateTime LocalTime => DateTimeOffset.FromUnixTimeMilliseconds(UnixMs).LocalDateTime;
}

/// <param name="EventAt">起きた出来事にもとづく結果なら、その時刻（UNIX ミリ秒）</param>
public sealed record CheckResult(string Category, string Item, Level Level, string Value, string Advice = "", string? FixId = null, long EventAt = 0);

public static class LevelText
{
    public static string Mark(this Level l) => l switch { Level.Ok => "正常", Level.Info => "参考", Level.Warn => "注意", _ => "異常" };
}
