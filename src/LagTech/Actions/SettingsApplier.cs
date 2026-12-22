using System.Runtime.InteropServices;
using Microsoft.Win32;
using LagTech.Core;
using LagTech.Profiles;
using LagTech.Providers;

namespace LagTech.Actions;

/// <summary>変更前の値。null は「変更していない」。再起動やツールの再起動後も戻せるようにファイルへ残す。</summary>
public sealed class UndoRecord
{
    public DateTime At { get; set; }
    public string Profile { get; set; } = "";
    public Guid? PlanId { get; set; }
    public List<PowerValue> PowerValues { get; set; } = [];
    public bool GameModeChanged { get; set; }
    public int? GameModeBefore { get; set; }
    public string? AudioOutputId { get; set; }
    public string? AudioInputId { get; set; }
}
public sealed record PowerValue(Guid Plan, Guid Group, Guid Setting, uint Ac, uint Dc);

/// <summary>
/// 設定の適用と復元。変更前の値は、保存先と本体の両方に残す。
/// 本体側があるので、Lag-Tech を別のフォルダ（新しい版など）から起動しても元に戻せる。
/// 保存先側があるので、復元ソフトで本体が巻き戻っても、設定が戻ったことに気づける。
/// </summary>
public sealed class SettingsApplier(string machineDir, string localDir)
{
    private const string GameBar = @"Software\Microsoft\GameBar", GameModeValue = "AutoGameModeEnabled";
    private string UndoPath => Path.Combine(machineDir, "undo.json");
    private string LocalUndoPath => Path.Combine(localDir, "undo.json");
    public bool HasUndo => File.Exists(UndoPath) || File.Exists(LocalUndoPath);
    private UndoRecord? LoadUndo() => Json.Load<UndoRecord>(LocalUndoPath) ?? Json.Load<UndoRecord>(UndoPath);

    /// <summary>保存先を変える。古い場所の「元に戻す」記録を先にコピーし、失敗したら IOException を投げる。</summary>
    public SettingsApplier MoveTo(string newDir)
    {
        var next = new SettingsApplier(newDir, localDir);
        if (File.Exists(UndoPath) && !string.Equals(Path.GetFullPath(UndoPath), Path.GetFullPath(next.UndoPath), StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(newDir);
            File.Copy(UndoPath, next.UndoPath, true);
            File.Delete(UndoPath);
        }
        return next;
    }

    public static bool ReadGameMode()
    {
        using var k = Registry.CurrentUser.OpenSubKey(GameBar);
        return k?.GetValue(GameModeValue) is not int v || v != 0; // 値がなければ Windows の既定でオン
    }

    /// <summary>画面にログオン中のユーザーと、このツールの実行ユーザーが同じか。違うとユーザー別の設定が別人に書かれる。</summary>
    public static bool IsConsoleUser()
    {
        uint sid = WTSGetActiveConsoleSessionId();
        if (sid == uint.MaxValue || !WTSQuerySessionInformationW(0, sid, 5, out nint p, out _)) return true;
        string user = Marshal.PtrToStringUni(p) ?? ""; WTSFreeMemory(p);
        return user.Length == 0 || string.Equals(user, Environment.UserName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>変更前の値を保存してから適用する。保存できなければ何も変更しない。</summary>
    public List<string> Apply(Profile p, bool plan, bool saving, bool gameMode)
    {
        var log = new List<string>();
        var undo = LoadUndo() ?? new UndoRecord { At = DateTime.Now, Profile = p.ProfileName };
        var actions = new List<Func<string?>>();
        if (plan || saving)
        {
            var before = PowerProvider.GetActivePlan();
            var target = (plan ? PowerProvider.PlanGuid(p.Power.TargetPlan) : null) ?? before;
            if (target != before && !PowerProvider.ListPlans().Contains(target)) { log.Add($"「{PowerProvider.PlanName(target)}」はこのPCにないため、電源プランは変更しません"); target = before; }
            if (target != before) undo.PlanId ??= before;
            void Off(bool want, Guid g, Guid s, string name)
            {
                if (!want || PowerProvider.ReadAc(target, g, s) is not { } ac || PowerProvider.ReadDc(target, g, s) is not { } dc || (ac == 0 && dc == 0)) return;
                if (!undo.PowerValues.Any(v => v.Plan == target && v.Setting == s)) undo.PowerValues.Add(new(target, g, s, ac, dc));
                actions.Add(() => Result($"{name}の省電力をオフ", PowerProvider.Write(target, g, s, 0, 0)));
            }
            Off(saving && p.Power.DisableUsbSelectiveSuspend, PowerProvider.UsbGroup, PowerProvider.UsbSuspend, "USB");
            Off(saving && p.Power.DisablePcieLinkStatePowerManagement, PowerProvider.PcieGroup, PowerProvider.PcieAspm, "PCIe");
            if (target == before && actions.Count > 0) actions.Add(() => PowerProvider.SetActivePlan(target) ? null : "失敗: 省電力の変更を反映できません"); // 書いた値は、プランを適用し直すと効く
            else if (target != before) actions.Add(() => Result($"電源プラン「{PowerProvider.PlanName(target)}」を適用", PowerProvider.SetActivePlan(target)));
        }
        if (gameMode && p.Windows.EnableGameMode && !ReadGameMode())
        {
            if (!IsConsoleUser()) log.Add("ログオン中のユーザーと実行ユーザーが違うため、ゲームモードは変更しません。Windows の設定から変更してください");
            else
            {
                if (!undo.GameModeChanged) { undo.GameModeBefore = 0; undo.GameModeChanged = true; }
                actions.Add(() => Result("ゲームモードをオン", WriteGameMode(1)));
            }
        }
        if (actions.Count == 0) { log.Add("変更が必要な設定はありません"); return log; }
        if (!TrySaveUndo(undo, log)) return log;
        foreach (var a in actions) if (a() is { } line) log.Add(line);
        return log;
    }

    private static readonly bool[] AudioDirections = [true, false];

    /// <summary>コントローラー以外の音声デバイスへ戻す。</summary>
    public static List<string> FixAudio(Profile p, IReadOnlyList<AudioDevice> devices, string? lastGoodOutput, string? lastGoodInput)
    {
        var log = new List<string>();
        foreach (bool output in AudioDirections)
        {
            var all = devices.Where(d => d.IsOutput == output).ToList(); var now = all.FirstOrDefault(d => d.IsDefault);
            string want = p.Audio.PreferredOutputDeviceMatch;
            bool wrong = now is not null && (Diagnosis.IsControllerAudio(now.Name, p) || (output && want.Length > 0 && !now.Name.Contains(want, StringComparison.OrdinalIgnoreCase)));
            if (!wrong) continue;
            var ok = all.Where(d => !Diagnosis.IsControllerAudio(d.Name, p)).ToList();
            var to = (output && want.Length > 0 ? ok.FirstOrDefault(d => d.Name.Contains(want, StringComparison.OrdinalIgnoreCase)) : null)
                ?? ok.FirstOrDefault(d => d.Id == (output ? lastGoodOutput : lastGoodInput)) ?? ok.FirstOrDefault();
            string kind = output ? "音声出力" : "音声入力";
            if (to is null) { log.Add($"{kind}: 切り替え先のデバイスがありません"); continue; }
            log.Add(Result($"{kind}を「{to.Name}」へ切り替え", AudioProvider.SetDefault(to.Id)));
        }
        if (log.Count == 0) log.Add("音声デバイスの変更は不要です");
        return log;
    }

    public List<string> Undo()
    {
        var log = new List<string>();
        if (LoadUndo() is not { } u) { log.Add(HasUndo ? "失敗: 変更前の記録が読めません" : "元に戻す設定はありません"); return log; }
        bool ok = true;
        foreach (var v in u.PowerValues) ok &= PowerProvider.Write(v.Plan, v.Group, v.Setting, v.Ac, v.Dc);
        if (u.PowerValues.Count > 0) log.Add(Result("USB・PCIe の省電力設定を復元", ok));
        if (u.PlanId is { } plan) { bool r = PowerProvider.SetActivePlan(plan); ok &= r; log.Add(Result($"電源プラン「{PowerProvider.PlanName(plan)}」を復元", r)); }
        else if (u.PowerValues.Count > 0) ok &= PowerProvider.SetActivePlan(PowerProvider.GetActivePlan());
        if (u.GameModeChanged) { bool r = IsConsoleUser() && WriteGameMode(u.GameModeBefore); ok &= r; log.Add(Result("ゲームモードを復元", r)); }
        if (ok) { TryDelete(UndoPath); TryDelete(LocalUndoPath); } else log.Add("戻せなかった項目があるため、変更前の記録を残しました");
        return log;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>適用済みの記録があるのに、現在の値がプロファイルと違う。</summary>
    public bool IsReverted(Profile p, PowerInfo w)
    {
        if (LoadUndo() is not { } u || u.Profile != p.ProfileName) return false;
        var t = PowerProvider.PlanGuid(p.Power.TargetPlan);
        bool Applied(Guid s) => u.PowerValues.Any(v => v.Setting == s && v.Plan == w.PlanId);
        return (u.PlanId is not null && t is { } g && w.PlanId != g && w.AvailablePlans.Contains(g)) || (u.GameModeChanged && !ReadGameMode())
            || (Applied(PowerProvider.UsbSuspend) && w.UsbSuspendOff == false) || (Applied(PowerProvider.PcieAspm) && w.PcieAspmOff == false);
    }

    private bool TrySaveUndo(UndoRecord u, List<string> log)
    {
        try { Json.Save(LocalUndoPath, u); Json.Save(UndoPath, u); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Add("失敗: 変更前の値を保存できないため、設定は変更していません（" + e.Message + "）"); return false; }
    }

    private static bool WriteGameMode(int? v)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(GameBar);
            if (v is { } x) k.SetValue(GameModeValue, x, RegistryValueKind.DWord); else k.DeleteValue(GameModeValue, false);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string Result(string what, bool ok) => (ok ? "完了: " : "失敗: ") + what;
    [DllImport("kernel32")] private static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("wtsapi32")] private static extern bool WTSQuerySessionInformationW(nint s, uint id, int cls, out nint buf, out uint n);
    [DllImport("wtsapi32")] private static extern void WTSFreeMemory(nint p);
}
