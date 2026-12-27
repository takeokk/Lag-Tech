using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace LagTech.Core;

public sealed record PastSession(string File, string BootId, string SessionId, DateTime StartedUtc, bool CleanExit, IReadOnlyList<LagEvent> Events, LastSample? Last = null);

/// <summary>記録の最後の計測値。取れていない項目は NaN。</summary>
public sealed record LastSample(DateTime LocalTime, float GpuTemp, float GpuPower);

/// <summary>
/// 履歴を JSONL で追記する。イベントは発生時、サンプルは30秒ごとにまとめて書く。
/// 書き込みは専用スレッドで行い、保存先（USB メモリ等）が抜けてもメモリに保持して再接続後に書く。
/// </summary>
public sealed class SessionStore : IDisposable
{
    private const int MaxPendingLines = 20_000;
    private const long DefaultMaxBytes = 100L * 1024 * 1024;
    private static readonly TimeSpan SampleFlush = TimeSpan.FromSeconds(30);

    private readonly ConcurrentQueue<string> _pending = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _writer;
    private readonly string _header;
    private readonly long _maxBytes;
    private volatile bool _stop;
    private volatile string _dir;
    private readonly string _fileName;

    public string Directory => _dir;
    public string? LastError { get; private set; }
    public string SessionId { get; }

    public SessionStore(string directory, string bootId, string sessionId, string station, string version, long maxBytes = DefaultMaxBytes)
    {
        _dir = directory;
        _maxBytes = maxBytes;
        SessionId = sessionId;
        _fileName = $"session-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{sessionId}.jsonl";
        _header = JsonSerializer.Serialize(new { t = "session", boot = bootId, id = sessionId, start = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), station, version }, Json.Compact);
        _writer = new Thread(Run) { IsBackground = true, Name = "LagTech.Store", Priority = ThreadPriority.BelowNormal };
        _writer.Start();
        _wake.Set();
    }

    public void AddEvent(LagEvent e)
    {
        _pending.Enqueue(JsonSerializer.Serialize(new { t = "event", at = e.UnixMs, kind = e.Kind.ToString(), level = e.Level.ToString(), msg = e.Message, boot = e.BootId, id = e.SessionId }, Json.Compact));
        Wake();
    }

    public void AddSample(in Sample s, string bootId) => _pending.Enqueue(FormatSample(s, bootId, SessionId));

    public void ChangeDirectory(string directory)
    {
        _dir = directory; // 書き込み中でも画面を待たせないよう、ロックは取らない
        Wake();
    }

    private string? _headerDir; // 見出しを書き終えた保存先
    private void Wake() { try { _wake.Set(); } catch (ObjectDisposedException) { } }
    private int _disposed;

    private void Run()
    {
        while (!_stop)
        {
            _wake.WaitOne(SampleFlush);
            Flush();
        }
    }

    private readonly Lock _io = new();

    private void Flush()
    {
        lock (_io)
        {
            var lines = _pending.ToArray();
            try
            {
                string dir = _dir;
                System.IO.Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, _fileName);
                bool needHeader = _headerDir != dir || !File.Exists(path);
                if (lines.Length == 0 && !needHeader) return;
                using (var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read))
                {
                    var sb = new StringBuilder();
                    if (needHeader) sb.Append(_header).Append('\n');
                    foreach (var l in lines) sb.Append(l).Append('\n');
                    fs.Write(Encoding.UTF8.GetBytes(sb.ToString()));
                    fs.Flush(flushToDisk: true); // 電源断でも残るように OS のキャッシュから書き出す
                }
                _headerDir = dir;
                for (int i = 0; i < lines.Length; i++) _pending.TryDequeue(out _);
                LastError = null;
                Prune(dir, path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                LastError = e.Message;
                while (_pending.Count > MaxPendingLines) _pending.TryDequeue(out _);
            }
        }
    }

    private void Prune(string dir, string current)
    {
        var files = new DirectoryInfo(dir).GetFiles("session-*.jsonl").OrderByDescending(f => f.Name).ToArray();
        long total = 0;
        foreach (var f in files)
        {
            total += f.Length;
            if (total > _maxBytes && !string.Equals(f.FullName, Path.GetFullPath(current), StringComparison.OrdinalIgnoreCase)) f.Delete();
        }
    }

    public void FlushNow() => Flush();

    /// <summary>正常終了の印を書いて閉じる。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop = true;
        _wake.Set();
        bool ended = _writer.Join(3000);
        if (!ended) return; // USB メモリ等の書き込み待ち。破棄すると書き込みスレッドが落ちるため、そのまま任せる
        _pending.Enqueue(JsonSerializer.Serialize(new { t = "end", at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }, Json.Compact));
        Flush();
        _wake.Dispose();
    }

    private static string FormatSample(in Sample s, string boot, string session)
    {
        static string F(float v) => float.IsFinite(v) ? v.ToString("0.##", CultureInfo.InvariantCulture) : "null";
        string top = s.TopProcess is null ? "null" : JsonSerializer.Serialize(s.TopProcess, Json.Compact);
        return string.Create(CultureInfo.InvariantCulture,
            $"{{\"t\":\"s\",\"at\":{s.UnixMs},\"boot\":\"{boot}\",\"id\":\"{session}\",\"cpu\":{F(s.Cpu)},\"core\":{F(s.CpuMaxCore)},\"perf\":{F(s.CpuPerf)},\"dpc\":{F(s.Dpc)},\"mem\":{F(s.Mem)},\"disk\":{F(s.DiskMs)},\"gpu\":{F(s.GpuUtil)},\"temp\":{F(s.GpuTemp)},\"clk\":{F(s.GpuClock)},\"pw\":{F(s.GpuPower)},\"rsn\":{s.GpuReasons},\"fps\":{F(s.Fps)},\"ft\":{F(s.FrameMaxMs)},\"spk\":{s.Spikes},\"load\":{(s.Loading ? 1 : 0)},\"gcpu\":{F(s.GameCpu)},\"grd\":{F(s.GameReadMBps)},\"bat\":{(s.OnBattery ? 1 : 0)},\"dis\":{(s.Discharging ? 1 : 0)},\"in\":{F(s.NetInMbps)},\"out\":{F(s.NetOutMbps)},\"nerr\":{s.NetErrors},\"ndis\":{s.NetDiscards},\"wifi\":{F(s.WifiDbm)},\"gw\":{F(s.GatewayMs)},\"gwl\":{(s.GatewayLost ? 1 : 0)},\"ext\":{F(s.ExternalMs)},\"extl\":{(s.ExternalLost ? 1 : 0)},\"udp\":{s.UdpPackets},\"gap\":{F(s.UdpGapMs)},\"top\":{top},\"topc\":{F(s.TopProcessCpu)}}}");
    }

    private static LastSample? ParseLast(string? line)
    {
        if (line is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(line); var r = doc.RootElement;
            float V(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetSingle() : float.NaN;
            return new(DateTimeOffset.FromUnixTimeMilliseconds(r.GetProperty("at").GetInt64()).LocalDateTime, V("temp"), V("pw"));
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or FormatException or InvalidOperationException or ArgumentOutOfRangeException) { return null; }
    }

    /// <summary>過去のセッションを新しい順に読む。電源断で途中まで書かれた行は読み飛ばす。</summary>
    public static List<PastSession> LoadPast(string directory, string? excludeSessionId = null, int maxFiles = 30)
    {
        var result = new List<PastSession>();
        if (!System.IO.Directory.Exists(directory)) return result;
        foreach (var f in new DirectoryInfo(directory).GetFiles("session-*.jsonl").OrderByDescending(f => f.Name).Take(maxFiles))
        {
            try
            {
                string boot = "", id = ""; long start = 0; bool clean = false;
                var events = new List<LagEvent>(); string? last = null;
                using var fs = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var sr = new StreamReader(fs);
                while (sr.ReadLine() is { } line)
                {
                    if (line.StartsWith("{\"t\":\"s\",", StringComparison.Ordinal)) { if (line.EndsWith('}')) last = line; continue; }
                    try
                    {
                        using var doc = JsonDocument.Parse(line);
                        var r = doc.RootElement;
                        switch (r.GetProperty("t").GetString())
                        {
                            case "session": boot = r.GetProperty("boot").GetString()!; id = r.GetProperty("id").GetString()!; start = r.GetProperty("start").GetInt64(); break;
                            case "event":
                                events.Add(new(r.GetProperty("at").GetInt64(), Enum.Parse<EventKind>(r.GetProperty("kind").GetString()!),
                                    Enum.Parse<Level>(r.GetProperty("level").GetString()!), r.GetProperty("msg").GetString()!, r.GetProperty("boot").GetString()!, r.GetProperty("id").GetString()!));
                                break;
                            case "end": clean = true; break;
                        }
                    }
                    catch (Exception e) when (e is JsonException or KeyNotFoundException or ArgumentException or InvalidOperationException) { }
                }
                if (id.Length == 0 || id == excludeSessionId) continue;
                result.Add(new(f.FullName, boot, id, DateTimeOffset.FromUnixTimeMilliseconds(start).UtcDateTime, clean, events, ParseLast(last)));
            }
            catch (IOException) { }
        }
        return result;
    }
}
