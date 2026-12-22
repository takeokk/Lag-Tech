using System.Runtime.InteropServices;
using System.Text;
using LagTech.Core;

namespace LagTech.Providers;

public static class GpuReason
{
    public const uint SwPowerCap = 0x04, HwSlowdown = 0x08, SwThermal = 0x20, HwThermal = 0x40, PowerBrake = 0x80;
}

public interface IGpuReader : IDisposable
{
    string Name { get; }
    string Driver { get; }
    void Read(ref Sample s);
}

public static class GpuProvider
{
    /// <summary>NVIDIA → AMD の順に試す。どちらも無ければ null（Intel 等は名称と出力先だけ確認）。</summary>
    public static IGpuReader? Create() => (IGpuReader?)Nvml.TryCreate() ?? Adl.TryCreate();
}

internal sealed unsafe class Nvml : IGpuReader
{
    private nint _lib;
    private readonly nint _dev;
    private readonly delegate* unmanaged<nint, uint, uint*, int> _temp, _clock;
    private readonly delegate* unmanaged<nint, uint*, int> _power, _util;
    private readonly delegate* unmanaged<nint, ulong*, int> _reasons;
    private readonly delegate* unmanaged<int> _shutdown;
    private int _disposed;
    public string Name { get; }
    public string Driver { get; }

    public static Nvml? TryCreate()
    {
        // DLL の置き換えを避けるため System32 のものだけを読む
        if (!NativeLibrary.TryLoad(Path.Combine(Environment.SystemDirectory, "nvml.dll"), out nint lib)) return null;
        try { return new Nvml(lib); }
        catch (Exception e) when (e is EntryPointNotFoundException or InvalidOperationException) { NativeLibrary.Free(lib); return null; }
    }

    private nint Fn(string n) => NativeLibrary.GetExport(_lib, n);

    private Nvml(nint lib)
    {
        _lib = lib;
        _shutdown = (delegate* unmanaged<int>)Fn("nvmlShutdown");
        if (((delegate* unmanaged<int>)Fn("nvmlInit_v2"))() != 0) throw new InvalidOperationException();
        try
        {
            uint count = 0; ((delegate* unmanaged<uint*, int>)Fn("nvmlDeviceGetCount_v2"))(&count);
            nint dev = 0;
            if (count == 0 || ((delegate* unmanaged<uint, nint*, int>)Fn("nvmlDeviceGetHandleByIndex_v2"))(0, &dev) != 0) throw new InvalidOperationException();
            _dev = dev;
            byte* b = stackalloc byte[96];
            Name = ((delegate* unmanaged<nint, byte*, uint, int>)Fn("nvmlDeviceGetName"))(_dev, b, 96) == 0 ? Marshal.PtrToStringUTF8((nint)b)! : "NVIDIA GPU";
            Driver = ((delegate* unmanaged<byte*, uint, int>)Fn("nvmlSystemGetDriverVersion"))(b, 96) == 0 ? Marshal.PtrToStringUTF8((nint)b)! : "";
            _temp = (delegate* unmanaged<nint, uint, uint*, int>)Fn("nvmlDeviceGetTemperature");
            _clock = (delegate* unmanaged<nint, uint, uint*, int>)Fn("nvmlDeviceGetClockInfo");
            _power = (delegate* unmanaged<nint, uint*, int>)Fn("nvmlDeviceGetPowerUsage");
            _util = (delegate* unmanaged<nint, uint*, int>)Fn("nvmlDeviceGetUtilizationRates");
            _reasons = (delegate* unmanaged<nint, ulong*, int>)Fn("nvmlDeviceGetCurrentClocksThrottleReasons");
        }
        catch { _shutdown(); throw; }
    }

    public void Read(ref Sample s)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        uint v; uint* u = stackalloc uint[2]; ulong r;
        if (_temp(_dev, 0, &v) == 0) s.GpuTemp = v;
        if (_clock(_dev, 0, &v) == 0) s.GpuClock = v;
        if (_power(_dev, &v) == 0) s.GpuPower = v / 1000f;
        if (_util(_dev, u) == 0) s.GpuUtil = u[0];
        if (_reasons(_dev, &r) == 0) s.GpuReasons = (uint)r;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _shutdown();
        if (_lib != 0) { NativeLibrary.Free(_lib); _lib = 0; }
    }
}

/// <summary>AMD ADL2。AMD GPU の実機では未検証。</summary>
internal sealed unsafe class Adl : IGpuReader
{
    [StructLayout(LayoutKind.Sequential)] private struct PmLog { public int Size; public fixed int Data[512]; }
    private const int GfxClk = 1, TempEdge = 8, Activity = 19, AsicPower = 23;
    private nint _lib;
    private readonly nint _ctx; private readonly int _adapter;
    private readonly delegate* unmanaged<nint, int, PmLog*, int> _query;
    private readonly delegate* unmanaged<nint, int> _destroy;
    private int _disposed;
    public string Name { get; }
    public string Driver => "";

    [UnmanagedCallersOnly] private static void* Alloc(int n) => (void*)Marshal.AllocHGlobal(n);

    public static Adl? TryCreate()
    {
        if (!NativeLibrary.TryLoad(Path.Combine(Environment.SystemDirectory, "atiadlxx.dll"), out nint lib)) return null;
        try { return new Adl(lib); }
        catch (Exception e) when (e is EntryPointNotFoundException or InvalidOperationException) { NativeLibrary.Free(lib); return null; }
    }

    private Adl(nint lib)
    {
        _lib = lib;
        nint F(string n) => NativeLibrary.GetExport(lib, n);
        nint ctx = 0;
        if (((delegate* unmanaged<delegate* unmanaged<int, void*>, int, nint*, int>)F("ADL2_Main_Control_Create"))(&Alloc, 1, &ctx) != 0) throw new InvalidOperationException();
        _ctx = ctx;
        try
        {
            _destroy = (delegate* unmanaged<nint, int>)F("ADL2_Main_Control_Destroy");
            _query = (delegate* unmanaged<nint, int, PmLog*, int>)F("ADL2_New_QueryPMLogData_Get");
            int n = 0; ((delegate* unmanaged<nint, int*, int>)F("ADL2_Adapter_NumberOfAdapters_Get"))(_ctx, &n);
            // クロックが取れる最初のアダプターを使う
            _adapter = -1;
            for (int i = 0; i < Math.Min(n, 64) && _adapter < 0; i++)
            {
                var d = new PmLog { Size = sizeof(PmLog) };
                if (_query(_ctx, i, &d) == 0 && d.Data[GfxClk * 2] != 0) _adapter = i;
            }
            if (_adapter < 0) throw new InvalidOperationException();
            Name = DisplayProvider.AdapterNames().FirstOrDefault(a => a.Contains("AMD", StringComparison.OrdinalIgnoreCase) || a.Contains("Radeon", StringComparison.OrdinalIgnoreCase)) ?? "AMD GPU";
        }
        catch
        {
            if (_destroy != null) _destroy(_ctx);
            throw;
        }
    }

    public void Read(ref Sample s)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var d = new PmLog { Size = sizeof(PmLog) };
        if (_query(_ctx, _adapter, &d) != 0) return;
        s.GpuClock = Value(&d, GfxClk); s.GpuTemp = Value(&d, TempEdge); s.GpuUtil = Value(&d, Activity); s.GpuPower = Value(&d, AsicPower);
    }

    private static float Value(PmLog* d, int i) => d->Data[i * 2] != 0 ? d->Data[i * 2 + 1] : float.NaN;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _destroy(_ctx);
        if (_lib != 0) { NativeLibrary.Free(_lib); _lib = 0; }
    }
}
