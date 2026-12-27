using System.Runtime.InteropServices;
using Microsoft.Win32;
using LagTech.Profiles;

namespace LagTech.Providers;

public sealed record PowerInfo(bool OnAc, bool HasBattery, bool Discharging, int BatteryPercent, int RateMw,
    Guid PlanId, string PlanName, string ModeName, bool? UsbSuspendOff, bool? PcieAspmOff, IReadOnlyList<Guid> AvailablePlans);

/// <summary>1つの電源プランの中の、省電力とスリープの設定（電源接続中の値）。読めなければ null。</summary>
public sealed record PlanState(bool? UsbSuspendOff, bool? PcieAspmOff, bool? StaysAwake, bool? ButtonOff = null);

public static unsafe partial class PowerProvider
{
    public static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    public static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    public static readonly Guid Ultimate = new("e9a42b02-d5df-448d-aa00-03f14749eb61");
    public static readonly Guid PowerSaver = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    public static readonly Guid UsbGroup = new("2a737441-1930-4402-8d77-b2bebba308a3");
    public static readonly Guid UsbSuspend = new("48e6b7a6-50f5-4782-a5d4-53bb8f07e226");
    public static readonly Guid PcieGroup = new("501a4d13-42af-4429-9fd1-a8218c268e20");
    public static readonly Guid PcieAspm = new("ee12f906-d277-404b-b6da-e5fa1a576df5");

    /// <summary>本体の電源ボタンを押したときの動作。0 は「何もしない」。長押しでの強制終了は、これとは別に働く</summary>
    public static readonly Guid ButtonGroup = new("4f971e89-eebd-4455-a8de-9e59040e7347"), PowerButton = new("7648efa3-dd9c-4e3e-b566-50f929386280");

    /// <summary>電源モード「最適なパフォーマンス」</summary>
    public static readonly Guid BestPerformanceMode = new("ded574b5-45a0-4f42-8737-46345c09c238");
    private static readonly Guid EfficiencyMode = new("961cc777-2547-4f9d-8174-7d86181b8a7a");

    /// <summary>画面オフ・スリープ・休止・ディスク停止までの秒数。0 は「なし」</summary>
    public static readonly (Guid group, Guid setting)[] IdleTimers =
    [
        (new("7516b95f-f776-4464-8c53-06167f40cc99"), new("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e")),
        (new("238c9fa8-0aad-41ed-83f4-97be242c8f20"), new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da")),
        (new("238c9fa8-0aad-41ed-83f4-97be242c8f20"), new("9d7815a6-7ee4-497e-8888-515a05f02364")),
        (new("0012ee47-9041-4b5d-9b77-535fba8b1442"), new("6738e2c4-e8a5-4a42-b16a-e040e769756e")),
    ];

    /// <summary>指定を満たすプランか。「究極のパフォーマンス」は「高パフォーマンス」の指定を満たす。</summary>
    public static bool Meets(Guid current, Guid target) => current == target || (target == HighPerformance && current == Ultimate);

    public static Guid? PlanGuid(PowerPlan p) => p switch
    {
        PowerPlan.Balanced => Balanced, PowerPlan.HighPerformance => HighPerformance, PowerPlan.UltimatePerformance => Ultimate, _ => null,
    };

    /// <summary>毎秒呼べる軽い確認。電源プランは含まない。</summary>
    public static (bool onAc, bool hasBattery, bool discharging, int percent, int rateMw) ReadBattery()
    {
        bool onAc = true, has = false; int pct = 100;
        if (GetSystemPowerStatus(out var s))
        {
            onAc = s.ACLineStatus != 0;
            has = (s.BatteryFlag & 128) == 0 && s.BatteryFlag != 255;
            pct = s.BatteryLifePercent;
        }
        if (!has) return (true, false, false, 100, 0);
        SYSTEM_BATTERY_STATE b;
        bool ok = CallNtPowerInformation(5, null, 0, &b, (uint)sizeof(SYSTEM_BATTERY_STATE)) == 0;
        return (onAc, true, ok && b.Discharging != 0, pct, ok ? b.Rate : 0);
    }

    public static PowerInfo Read()
    {
        var b = ReadBattery();
        var plan = GetActivePlan();
        var saving = ReadPlan(plan);
        return new(b.onAc, b.hasBattery, b.discharging, b.percent, b.rateMw, plan, PlanName(plan), ReadMode(), saving.UsbSuspendOff, saving.PcieAspmOff, ListPlans());
    }

    public static PlanState ReadPlan(Guid plan)
    {
        var idle = IdleTimers.Select(t => ReadAc(plan, t.group, t.setting)).OfType<uint>().ToList(); // 休止のないPCでは一部が読めない
        return new(ReadAc(plan, UsbGroup, UsbSuspend) is { } u ? u == 0 : null, ReadAc(plan, PcieGroup, PcieAspm) is { } p ? p == 0 : null, idle.Count > 0 ? idle.All(v => v == 0) : null, ReadAc(plan, ButtonGroup, PowerButton) is { } b ? b == 0 : null);
    }

    public static Guid GetActivePlan()
    {
        if (PowerGetActiveScheme(0, out Guid* p) != 0) return Guid.Empty;
        var g = *p; LocalFree((nint)p); return g;
    }

    /// <summary>
    /// 電源プランを適用する。USB・PCIe の値を反映させるために、今と同じプランで呼ぶこともある。
    /// Windows の「電源モード」は利用者の設定なので、つられて変わったら元に戻す（遅れて変わる場合に備え、約2秒見届ける）。
    /// </summary>
    public static bool SetActivePlan(Guid plan)
    {
        var before = (ac: ReadUserMode(true), dc: ReadUserMode(false));
        bool ok = PowerSetActiveScheme(0, plan) == 0;
        if (!ok || (before.ac is null && before.dc is null)) return ok;
        for (int i = 0; i < 10; i++)
        {
            Thread.Sleep(200);
            if (before.ac is { } a && ReadUserMode(true) is { } a2 && a2 != a) TrySetUserMode(true, a);
            if (before.dc is { } d && ReadUserMode(false) is { } d2 && d2 != d) TrySetUserMode(false, d);
        }
        return ok;
    }

    private static bool TrySetUserMode(bool ac, Guid mode)
    {
        try { return (ac ? PowerSetUserConfiguredACPowerMode(mode) : PowerSetUserConfiguredDCPowerMode(mode)) == 0; }
        catch (EntryPointNotFoundException) { return false; }
    }

    /// <summary>電源接続中の電源モードを変える。</summary>
    public static bool SetAcMode(Guid mode)
    {
        if (ReadUserMode(true) == mode) return true;
        return TrySetUserMode(true, mode) && ReadUserMode(true) == mode;
    }

    public static string ModeName(Guid mode) => mode == BestPerformanceMode ? "最適なパフォーマンス" : mode == EfficiencyMode ? "トップクラスの電力効率" : "標準";

    /// <summary>利用者が選んだ電源モード。対応していない Windows では null。</summary>
    public static Guid? ReadUserMode(bool ac)
    {
        try { Guid g; return (ac ? PowerGetUserConfiguredACPowerMode(out g) : PowerGetUserConfiguredDCPowerMode(out g)) == 0 ? g : null; }
        catch (EntryPointNotFoundException) { return null; }
    }

    public static uint? ReadAc(Guid plan, Guid group, Guid setting) => PowerReadACValueIndex(0, plan, group, setting, out uint v) == 0 ? v : null;
    public static uint? ReadDc(Guid plan, Guid group, Guid setting) => PowerReadDCValueIndex(0, plan, group, setting, out uint v) == 0 ? v : null;

    public static bool Write(Guid plan, Guid group, Guid setting, uint ac, uint dc) =>
        PowerWriteACValueIndex(0, plan, group, setting, ac) == 0 & PowerWriteDCValueIndex(0, plan, group, setting, dc) == 0;

    internal static List<Guid> ListPlans()
    {
        var list = new List<Guid>();
        for (uint i = 0; ; i++)
        {
            Guid g; uint size = 16;
            if (PowerEnumerate(0, null, null, 16, i, &g, ref size) != 0) break;
            list.Add(g);
        }
        return list;
    }

    public static string PlanName(Guid plan)
    {
        if (plan == Balanced) return "バランス";
        if (plan == HighPerformance) return "高パフォーマンス";
        if (plan == Ultimate) return "究極のパフォーマンス";
        if (plan == PowerSaver) return "省電力";
        char* buf = stackalloc char[256]; uint size = 512;
        return PowerReadFriendlyName(0, plan, null, null, buf, ref size) == 0 ? new string(buf) : "不明";
    }

    private static string ReadMode()
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes");
        return ModeName(Guid.TryParse(k?.GetValue("ActiveOverlayAcPowerScheme") as string, out var g) ? g : Guid.Empty);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }
    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_BATTERY_STATE { public byte AcOnLine, BatteryPresent, Charging, Discharging, S1, S2, S3, Tag; public uint MaxCapacity, RemainingCapacity; public int Rate; public uint EstimatedTime, Alert1, Alert2; }

    [DllImport("kernel32")] private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);
    [DllImport("kernel32")] private static extern nint LocalFree(nint p);
    [DllImport("powrprof")] private static extern uint CallNtPowerInformation(int level, void* i, uint il, void* o, uint ol);
    [DllImport("powrprof")] private static extern uint PowerGetActiveScheme(nint k, out Guid* g);
    [DllImport("powrprof")] private static extern uint PowerGetUserConfiguredACPowerMode(out Guid g);
    [DllImport("powrprof")] private static extern uint PowerGetUserConfiguredDCPowerMode(out Guid g);
    [DllImport("powrprof")] private static extern uint PowerSetUserConfiguredACPowerMode(in Guid g);
    [DllImport("powrprof")] private static extern uint PowerSetUserConfiguredDCPowerMode(in Guid g);
    [DllImport("powrprof")] private static extern uint PowerSetActiveScheme(nint k, in Guid g);
    [DllImport("powrprof")] private static extern uint PowerEnumerate(nint k, Guid* s, Guid* g, uint flags, uint index, void* buf, ref uint size);
    [DllImport("powrprof")] private static extern uint PowerReadFriendlyName(nint k, in Guid s, Guid* g, Guid* p, char* buf, ref uint size);
    [DllImport("powrprof")] private static extern uint PowerReadACValueIndex(nint k, in Guid s, in Guid g, in Guid p, out uint v);
    [DllImport("powrprof")] private static extern uint PowerReadDCValueIndex(nint k, in Guid s, in Guid g, in Guid p, out uint v);
    [DllImport("powrprof")] private static extern uint PowerWriteACValueIndex(nint k, in Guid s, in Guid g, in Guid p, uint v);
    [DllImport("powrprof")] private static extern uint PowerWriteDCValueIndex(nint k, in Guid s, in Guid g, in Guid p, uint v);
}
