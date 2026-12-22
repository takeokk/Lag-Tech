using System.Runtime.InteropServices;

namespace LagTech.Providers;

/// <summary>プロセス別の CPU とディスク量。1回のシステムコールで全プロセス分を読む。</summary>
public sealed unsafe class ProcessProvider : IDisposable
{
    private readonly struct Prev(long cpu, long io, int gen) { public readonly long Cpu = cpu, Io = io; public readonly int Gen = gen; }
    private readonly Dictionary<int, Prev> _prev = new(512);
    private readonly List<int> _dead = [];
    private readonly Dictionary<int, string> _names = [];
    private byte* _buf; private uint _size = 1 << 20;
    private long _lastTick; private int _gen;

    public string? TopName { get; private set; }
    public float TopCpu { get; private set; }
    /// <summary>ゲーム本体の CPU（PC 全体に対する %）と読み込み量。ローディングの判定に使う。</summary>
    public float GameCpu { get; private set; }
    public float GameReadMBps { get; private set; }
    private long _gameCpu, _gameRead; private int _gameSeen;
    public string? TopIoName { get; private set; }
    public float TopIoMBps { get; private set; }

    public ProcessProvider() => _buf = (byte*)NativeMemory.Alloc(_size);

    /// <param name="gamePid">ゲーム本体は「裏の高負荷」から除く</param>
    public void Read(int gamePid)
    {
        int st;
        while ((st = NtQuerySystemInformation(5, _buf, _size, out uint need)) == unchecked((int)0xC0000004))
        {
            _size = need + (1 << 18);
            _buf = (byte*)NativeMemory.Realloc(_buf, _size);
        }
        if (st != 0) return;
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double sec = _lastTick == 0 ? 0 : (now - _lastTick) / (double)System.Diagnostics.Stopwatch.Frequency;
        _lastTick = now; _gen++;
        GameCpu = GameReadMBps = 0;
        double bestCpu = 0, bestIo = 0; byte* cpuRow = null, ioRow = null;
        for (byte* p = _buf; ; p += *(uint*)p)
        {
            int pid = (int)*(long*)(p + 80);
            if (pid != 0)
            {
                long cpu = *(long*)(p + 40) + *(long*)(p + 48), io = *(long*)(p + 232) + *(long*)(p + 240);
                if (sec > 0 && pid != gamePid && pid != Environment.ProcessId && _prev.TryGetValue(pid, out var o))
                {
                    double c = (cpu - o.Cpu) / 1e7 / sec / Environment.ProcessorCount * 100, d = (io - o.Io) / 1048576.0 / sec;
                    if (c > bestCpu) { bestCpu = c; cpuRow = p; }
                    if (d > bestIo) { bestIo = d; ioRow = p; }
                }
                if (pid == gamePid)
                {
                    long read = *(long*)(p + 232);
                    if (sec > 0 && _gameSeen == pid) { GameCpu = (float)((cpu - _gameCpu) / 1e7 / sec / Environment.ProcessorCount * 100); GameReadMBps = (float)((read - _gameRead) / 1048576.0 / sec); }
                    _gameSeen = pid; _gameCpu = cpu; _gameRead = read;
                }
                _prev[pid] = new(cpu, io, _gen);
            }
            if (*(uint*)p == 0) break;
        }
        TopCpu = (float)bestCpu; TopName = Name(cpuRow); TopIoMBps = (float)bestIo; TopIoName = Name(ioRow);
        _dead.Clear();
        foreach (var kv in _prev) if (kv.Value.Gen != _gen) _dead.Add(kv.Key);
        foreach (var d in _dead) { _prev.Remove(d); _names.Remove(d); }
    }

    private string? Name(byte* p)
    {
        if (p == null) return null;
        int pid = (int)*(long*)(p + 80);
        if (_names.TryGetValue(pid, out var n)) return n;
        char* s = *(char**)(p + 64);
        n = s == null ? "System" : new string(s, 0, *(ushort*)(p + 56) / 2);
        return _names[pid] = n;
    }

    /// <summary>直前に読んだ一覧から、名前（拡張子なし）が一致するプロセスを探す。</summary>
    public int FindPid(IReadOnlyList<string> names)
    {
        if (_lastTick == 0) return 0;
        for (byte* p = _buf; ; p += *(uint*)p)
        {
            char* s = *(char**)(p + 64);
            if (s != null)
            {
                var name = new ReadOnlySpan<char>(s, *(ushort*)(p + 56) / 2);
                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
                foreach (var n in names) if (name.Equals(n, StringComparison.OrdinalIgnoreCase)) return (int)*(long*)(p + 80);
            }
            if (*(uint*)p == 0) return 0;
        }
    }

    public void Dispose() { if (_buf != null) { NativeMemory.Free(_buf); _buf = null; } }
    [DllImport("ntdll")] private static extern int NtQuerySystemInformation(int cls, void* buf, uint len, out uint ret);
}
