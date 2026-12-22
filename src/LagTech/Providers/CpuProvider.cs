using System.Runtime.InteropServices;

namespace LagTech.Providers;

/// <summary>CPU・割り込み・メモリ・ディスク応答の計測。PDH の英語カウンター名を使い、表示言語に依存しない。</summary>
public sealed unsafe class CpuProvider : IDisposable
{
    private readonly int _cores = Environment.ProcessorCount;
    private readonly long[] _idle, _total;
    private readonly byte[] _buf;
    private nint _query;
    private readonly nint _perf, _dpc, _isr, _disk;
    private bool _primed;

    public CpuProvider()
    {
        _idle = new long[_cores]; _total = new long[_cores]; _buf = new byte[_cores * 48];
        if (PdhOpenQueryW(null, 0, out _query) == 0)
        {
            _perf = Add(@"\Processor Information(_Total)\% Processor Performance");
            _dpc = Add(@"\Processor Information(_Total)\% DPC Time");
            _isr = Add(@"\Processor Information(_Total)\% Interrupt Time");
            _disk = Add(@"\PhysicalDisk(_Total)\Avg. Disk sec/Transfer");
            PdhCollectQueryData(_query);
        }
    }

    private nint Add(string path) => PdhAddEnglishCounterW(_query, path, 0, out nint c) == 0 ? c : 0;

    public void Read(ref Core.Sample s)
    {
        fixed (byte* p = _buf)
        {
            // 論理コアごとの Idle / Kernel(Idle含む) / User（各8バイト、1件48バイト）
            if (NtQuerySystemInformation(8, p, (uint)_buf.Length, out uint len) == 0)
            {
                double sum = 0, max = 0; int n = (int)len / 48;
                for (int i = 0; i < n; i++)
                {
                    long* v = (long*)(p + i * 48);
                    long idle = v[0], total = v[1] + v[2];
                    long dt = total - _total[i], di = idle - _idle[i];
                    double use = dt > 0 ? Math.Clamp(100.0 * (dt - di) / dt, 0, 100) : 0;
                    sum += use; max = Math.Max(max, use);
                    _total[i] = total; _idle[i] = idle;
                }
                if (_primed && n > 0) { s.Cpu = (float)(sum / n); s.CpuMaxCore = (float)max; }
                _primed = true;
            }
        }
        if (_query != 0 && PdhCollectQueryData(_query) == 0)
        {
            s.CpuPerf = Get(_perf);
            s.Dpc = Get(_dpc) + Get(_isr);
            s.DiskMs = Get(_disk) * 1000;
        }
        var m = new MEMORYSTATUSEX { dwLength = (uint)sizeof(MEMORYSTATUSEX) };
        if (GlobalMemoryStatusEx(ref m)) s.Mem = m.dwMemoryLoad;
    }

    private static float Get(nint c)
    {
        PDH_FMT v;
        return c != 0 && PdhGetFormattedCounterValue(c, 0x200 | 0x8000, null, &v) == 0 && v.Status <= 1 ? (float)v.Value : float.NaN;
    }

    public void Dispose()
    {
        nint q = Interlocked.Exchange(ref _query, 0);
        if (q != 0) PdhCloseQuery(q);
    }

    [StructLayout(LayoutKind.Sequential)] private struct PDH_FMT { public uint Status, Pad; public double Value; }
    [StructLayout(LayoutKind.Sequential)] private struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong a, b, c, d, e, f, g; }
    [DllImport("ntdll")] private static extern int NtQuerySystemInformation(int cls, void* buf, uint len, out uint ret);
    [DllImport("kernel32")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
    [DllImport("pdh", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQueryW(string? src, nint user, out nint q);
    [DllImport("pdh", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounterW(nint q, string path, nint user, out nint c);
    [DllImport("pdh")] private static extern uint PdhCollectQueryData(nint q);
    [DllImport("pdh")] private static extern uint PdhGetFormattedCounterValue(nint c, uint fmt, uint* type, PDH_FMT* v);
    [DllImport("pdh")] private static extern uint PdhCloseQuery(nint q);
}
