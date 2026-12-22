using System.ComponentModel;
using System.Runtime.InteropServices;

namespace LagTech.Providers;

/// <summary>
/// ETW のリアルタイムセッション。描画と通信のイベントから時刻・プロセス ID・サイズだけを読み、ゲームには触れない。
/// 管理者権限が必要。
/// </summary>
public sealed unsafe class EtwSession : IDisposable
{
#if DEV
    private const string SessionName = "LagTech-Dev";
#else
    private const string SessionName = "LagTech-FrameTime";
#endif
    private static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid KernelNetwork = new("7DD42A49-5329-4832-8DFD-43D979153A88");
    private const ushort PresentStart = 42, PresentMpoStart = 55;

    private ulong _session, _trace;
    private Thread? _thread;
    private int _net; // 0: なし 1: UDP のみ 2: TCP も
    public string? Error { get; private set; }
    public bool Running => Error is null && _session != 0;

    public void Start()
    {
        Stop(); // 前回の異常終了で残ったセッションを片付ける
        byte* props = stackalloc byte[PropsSize];
        InitProps(props);
        uint rc = StartTraceW(out _session, SessionName, props);
        if (rc != 0) { _session = 0; Error = rc == 5 ? "管理者権限が必要です" : new Win32Exception((int)rc).Message; return; }
        rc = Enable(Dxgi, 0, [PresentStart, PresentMpoStart]);
        if (rc != 0) { Error = new Win32Exception((int)rc).Message; Stop(); return; }

        byte* log = stackalloc byte[448];
        new Span<byte>(log, 448).Clear();
        fixed (char* name = SessionName)
        {
            *(char**)(log + 8) = name;
            *(uint*)(log + 28) = 0x100 | 0x10000000; // リアルタイム + EVENT_RECORD 形式
            *(delegate* unmanaged<byte*, void>*)(log + 424) = &OnEvent;
            _trace = OpenTraceW(log);
        }
        if (_trace == ulong.MaxValue) { Error = new Win32Exception(Marshal.GetLastPInvokeError()).Message; _trace = 0; Stop(); return; }
        _thread = new Thread(() => { ulong h = _trace; ProcessTrace(&h, 1, null, null); }) { IsBackground = true, Name = "LagTech.Etw", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    /// <summary>通信イベントの受け取り方を変える。TCP は件数が多いので、帯域の犯人探しの短い間だけ有効にする。</summary>
    public bool SetNetwork(bool on, bool withTcp)
    {
        int want = !on ? 0 : withTcp ? 2 : 1;
        if (!Running || want == _net) return Running;
        uint rc = want switch
        {
            0 => EnableTraceEx2(_session, KernelNetwork, 0, 0, 0, 0, 0, null),
            1 => Enable(KernelNetwork, 0x30, [43, 59]),
            _ => Enable(KernelNetwork, 0x30, [10, 11, 26, 27, 42, 43, 58, 59]),
        };
        if (rc == 0) _net = want;
        return rc == 0;
    }

    /// <summary>必要なイベント ID だけを Windows 側で絞り込んで受け取る。</summary>
    private uint Enable(in Guid provider, ulong keywords, ReadOnlySpan<ushort> ids)
    {
        ushort* f = stackalloc ushort[2 + ids.Length];
        f[0] = 1; f[1] = (ushort)ids.Length;
        ids.CopyTo(new Span<ushort>(f + 2, ids.Length));
        var desc = new FilterDesc { Ptr = (ulong)f, Size = (uint)(4 + ids.Length * 2), Type = 0x80000200 };
        var prm = new EnableParams { Version = 2, Desc = &desc, Count = 1 };
        return EnableTraceEx2(_session, provider, 1, 5, keywords, 0, 0, &prm);
    }

    [UnmanagedCallersOnly]
    private static void OnEvent(byte* rec)
    {
        ushort id = *(ushort*)(rec + 40); long time = *(long*)(rec + 16);
        var provider = *(Guid*)(rec + 24);
        if (provider == Dxgi) { if (id is PresentStart or PresentMpoStart) FrameTimeProvider.Record(*(int*)(rec + 12), time); }
        else if (provider == KernelNetwork) FlowProvider.Record(id, new ReadOnlySpan<byte>(*(byte**)(rec + 96), *(ushort*)(rec + 86)), time);
    }

    private void Stop()
    {
        if (_trace != 0) { CloseTrace(_trace); _trace = 0; }
        byte* props = stackalloc byte[PropsSize];
        InitProps(props);
        ControlTraceW(0, SessionName, props, 1);
        _session = 0; _net = 0;
        _thread?.Join(2000); _thread = null;
    }

    public void Dispose() { if (_session != 0) Stop(); }

    private const int PropsSize = 120 + 128;
    private static void InitProps(byte* p)
    {
        new Span<byte>(p, PropsSize).Clear();
        *(uint*)p = PropsSize;
        *(uint*)(p + 40) = 1;          // QPC
        *(uint*)(p + 44) = 0x20000;    // WNODE_FLAG_TRACED_GUID
        *(uint*)(p + 48) = 64;         // バッファ 64KB
        *(uint*)(p + 52) = 4; *(uint*)(p + 56) = 16;
        *(uint*)(p + 64) = 0x100;      // リアルタイム
        *(uint*)(p + 68) = 1;          // 1秒ごとに受け取る
        *(uint*)(p + 116) = 120;       // LoggerNameOffset
    }

    [StructLayout(LayoutKind.Sequential)] private struct FilterDesc { public ulong Ptr; public uint Size, Type; }
    [StructLayout(LayoutKind.Sequential)] private struct EnableParams { public uint Version, Prop, Flags; public Guid Source; public FilterDesc* Desc; public uint Count; }
    [DllImport("advapi32", CharSet = CharSet.Unicode)] private static extern uint StartTraceW(out ulong h, string name, void* props);
    [DllImport("advapi32", CharSet = CharSet.Unicode)] private static extern uint ControlTraceW(ulong h, string name, void* props, uint code);
    [DllImport("advapi32")] private static extern uint EnableTraceEx2(ulong h, in Guid provider, uint code, byte level, ulong any, ulong all, uint timeout, EnableParams* p);
    [DllImport("advapi32", SetLastError = true)] private static extern ulong OpenTraceW(void* log);
    [DllImport("advapi32")] private static extern uint ProcessTrace(ulong* h, uint n, void* s, void* e);
    [DllImport("advapi32")] private static extern uint CloseTrace(ulong h);
}
