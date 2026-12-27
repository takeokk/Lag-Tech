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
    /// <summary>適用した電源プラン。後から設定で選び直しても、「元に戻っている」と誤らないために残す</summary>
    public Guid? AppliedPlan { get; set; }
    public List<PowerValue> PowerValues { get; set; } = [];
    public bool GameModeChanged { get; set; }
    public int? GameModeBefore { get; set; }
    /// <summary>電源接続中の電源モード</summary>
    public Guid? AcModeBefore { get; set; }
    public int? RecordingBefore { get; set; }
    /// <summary>固定キー・フィルターキー・切り替えキーの順</summary>
    public uint[]? ShortcutFlags { get; set; }
    /// <summary>ポインターの精度を高める（SPI_GETMOUSE の 3 値）</summary>
    public int[]? MouseParams { get; set; }
    public bool ToastChanged { get; set; }
    public int? ToastBefore { get; set; }
    public bool WindowedOptChanged { get; set; }
    public string? DirectXSettingsBefore { get; set; }
    /// <summary>Windows Update の一時停止。値がなかったものは null</summary>
    public Dictionary<string, string?>? UpdatePause { get; set; }
    /// <summary>自動再生と案内。値がなかったものは null</summary>
    public Dictionary<string, int?> UserValues { get; set; } = [];
    /// <summary>GPU スケジューリング。値がなかったものは null</summary>
    public Dictionary<string, int?>? Hags { get; set; }
    /// <summary>最初に変える前のリフレッシュレートと、適用した値</summary>
    public RateChange? Rate { get; set; }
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
    /// <param name="rate">RefreshRate を選んだときの変更内容</param>
    public List<string> Apply(Profile p, ApplyItem items, RateChange? rate = null)
    {
        bool plan = items.HasFlag(ApplyItem.Plan), usb = items.HasFlag(ApplyItem.Usb), pcie = items.HasFlag(ApplyItem.Pcie), sleep = items.HasFlag(ApplyItem.Sleep), button = items.HasFlag(ApplyItem.PowerButton);
        var log = new List<string>();
        bool hadUndo = HasUndo;
        var undo = LoadUndo() ?? new UndoRecord { At = DateTime.Now, Profile = Profile.Name };
        var actions = new List<Func<string?>>();
        // 電源プランより先に変える。プランの適用は、直前の電源モードを保つように作ってある
        if (items.HasFlag(ApplyItem.Mode) && PowerProvider.ReadUserMode(true) is { } mode && mode != PowerProvider.BestPerformanceMode)
        {
            undo.AcModeBefore ??= mode;
            actions.Add(() => Result("電源モード「最適なパフォーマンス」を適用", PowerProvider.SetAcMode(PowerProvider.BestPerformanceMode)));
        }
        if (plan || usb || pcie || sleep || button)
        {
            var before = PowerProvider.GetActivePlan();
            var target = (plan ? PowerProvider.PlanGuid(p.Power.TargetPlan) : null) ?? before;
            if (PowerProvider.Meets(before, target)) target = before;
            if (target != before && !PowerProvider.ListPlans().Contains(target)) { log.Add($"「{PowerProvider.PlanName(target)}」はこのPCにないため、電源プランは変更しません"); target = before; }
            if (target != before) { undo.PlanId ??= before; undo.AppliedPlan = target; }
            int modeActions = actions.Count;
            void Off(bool want, Guid g, Guid s, string name)
            {
                if (!want || PowerProvider.ReadAc(target, g, s) is not { } ac || PowerProvider.ReadDc(target, g, s) is not { } dc || (ac == 0 && dc == 0)) return;
                if (!undo.PowerValues.Any(v => v.Plan == target && v.Setting == s)) undo.PowerValues.Add(new(target, g, s, ac, dc));
                actions.Add(() => Result($"{name}の省電力をオフ", PowerProvider.Write(target, g, s, 0, 0)));
            }
            Off(usb && p.Power.DisableUsbSelectiveSuspend, PowerProvider.UsbGroup, PowerProvider.UsbSuspend, "USB");
            Off(pcie && p.Power.DisablePcieLinkStatePowerManagement, PowerProvider.PcieGroup, PowerProvider.PcieAspm, "PCIe");
            if (sleep)
            {
                var timers = new List<PowerValue>();
                foreach (var (g, s) in PowerProvider.IdleTimers)
                    if (PowerProvider.ReadAc(target, g, s) is { } ac && PowerProvider.ReadDc(target, g, s) is { } dc && ac != 0) timers.Add(new(target, g, s, ac, dc));
                undo.PowerValues.AddRange(timers.Where(t => !undo.PowerValues.Any(v => v.Plan == target && v.Setting == t.Setting)).ToList());
                // 電池で使うときの値は変えない。1つ失敗しても、残りは書く
                if (timers.Count > 0) actions.Add(() => Result("電源接続中のスリープ・画面オフ・ディスク停止を「なし」に変更", timers.Count(t => PowerProvider.Write(t.Plan, t.Group, t.Setting, 0, t.Dc)) == timers.Count));
            }
            if (button && PowerProvider.ReadAc(target, PowerProvider.ButtonGroup, PowerProvider.PowerButton) is { } press && press != 0 && PowerProvider.ReadDc(target, PowerProvider.ButtonGroup, PowerProvider.PowerButton) is { } pressDc)
            {
                if (!undo.PowerValues.Any(v => v.Plan == target && v.Setting == PowerProvider.PowerButton)) undo.PowerValues.Add(new(target, PowerProvider.ButtonGroup, PowerProvider.PowerButton, press, pressDc));
                actions.Add(() => Result("電源ボタンを押したときの動作を「何もしない」に変更", PowerProvider.Write(target, PowerProvider.ButtonGroup, PowerProvider.PowerButton, 0, pressDc)));
            }
            if (target == before && actions.Count > modeActions) actions.Add(() => PowerProvider.SetActivePlan(target) ? null : "失敗: 省電力の変更を反映できません"); // 書いた値は、プランを適用し直すと効く
            else if (target != before) actions.Add(() => Result($"電源プラン「{PowerProvider.PlanName(target)}」を適用", PowerProvider.SetActivePlan(target)));
        }
        const ApplyItem PerUser = ApplyItem.GameMode | ApplyItem.Recording | ApplyItem.ShortcutKeys | ApplyItem.MouseAccel | ApplyItem.Notifications | ApplyItem.WindowedOpt | ApplyItem.AutoPlay | ApplyItem.Suggestions;
        if ((items & PerUser) != 0 && !IsConsoleUser())
        {
            items &= ~PerUser;
            log.Add("ログオン中のユーザーと実行ユーザーが違うため、ユーザー別の設定（ゲームモード・録画・固定キー・マウス・通知・案内・自動再生・ウィンドウ最適化）は変更しません。Windows の設定から変更してください");
        }
        if (items.HasFlag(ApplyItem.GameMode) && p.Windows.EnableGameMode && !ReadGameMode())
        {
            if (!undo.GameModeChanged) { undo.GameModeBefore = 0; undo.GameModeChanged = true; }
            actions.Add(() => Result("ゲームモードをオン", WriteGameMode(1)));
        }
        if (items.HasFlag(ApplyItem.Recording) && WindowsSettings.ReadRecording() is { } rec && rec != 0)
        {
            undo.RecordingBefore ??= rec;
            actions.Add(() => Result("バックグラウンド録画をオフ", WindowsSettings.WriteRecording(0)));
        }
        if (items.HasFlag(ApplyItem.ShortcutKeys) && WindowsSettings.ReadShortcutFlags() is { } keys && keys.Any(WindowsSettings.IsActive))
        {
            undo.ShortcutFlags ??= keys;
            actions.Add(() => Result("固定キーのショートカットをオフ", WindowsSettings.WriteShortcutFlags([.. keys.Select(WindowsSettings.WithoutShortcut)])));
        }
        if (items.HasFlag(ApplyItem.MouseAccel) && WindowsSettings.ReadMouseParams() is { } mouse && WindowsSettings.IsMouseAccel(mouse))
        {
            undo.MouseParams ??= mouse;
            actions.Add(() => Result("ポインターの精度を高める（マウス加速）をオフ", WindowsSettings.WriteMouseParams([0, 0, 0])));
        }
        if (items.HasFlag(ApplyItem.Notifications) && WindowsSettings.ReadToastEnabled() is var toast && toast != 0)
        {
            if (!undo.ToastChanged) { undo.ToastBefore = toast; undo.ToastChanged = true; }
            actions.Add(() => Result("通知のポップアップをオフ", WindowsSettings.WriteToastEnabled(0)));
        }
        if (items.HasFlag(ApplyItem.WindowedOpt) && WindowsSettings.SupportsWindowedOpt && WindowsSettings.ReadDirectXGlobalSettings() is var dx && !WindowsSettings.IsWindowedOptOn(dx))
        {
            if (!undo.WindowedOptChanged) { undo.DirectXSettingsBefore = dx; undo.WindowedOptChanged = true; }
            actions.Add(() => Result("ウィンドウゲームの最適化をオン", WindowsSettings.WriteDirectXGlobalSettings(WindowsSettings.WithWindowedOpt(dx))));
        }
        void User(ApplyItem item, IReadOnlyDictionary<string, int?> want, string name)
        {
            if (!items.HasFlag(item)) return;
            var now = WindowsSettings.ReadValues(want);
            if (want.All(v => now[v.Key] == v.Value)) return;
            foreach (var (k, v) in now) undo.UserValues.TryAdd(k, v);
            actions.Add(() => Result(name, WindowsSettings.WriteValues(want)));
        }
        User(ApplyItem.Suggestions, WindowsSettings.SuggestionsOff, "Windows の案内をオフ");
        User(ApplyItem.AutoPlay, WindowsSettings.AutoPlayOff, "自動再生をオフ");
        if (items.HasFlag(ApplyItem.Hags))
        {
            undo.Hags ??= WindowsSettings.ReadValues(WindowsSettings.HagsOn, Registry.LocalMachine);
            actions.Add(() => Result("GPU スケジューリングをオン（再起動後に有効）", WindowsSettings.WriteValues(WindowsSettings.HagsOn, Registry.LocalMachine)));
        }
        if (items.HasFlag(ApplyItem.RefreshRate) && rate is not null)
        {
            undo.Rate = rate with { Before = undo.Rate is { } first && first.Device == rate.Device ? first.Before : rate.Before };
            actions.Add(() => Result($"リフレッシュレートを {rate.Hz}Hz に変更", DisplayProvider.SetRate(rate.Device, rate.Hz, true)));
        }
        if (items.HasFlag(ApplyItem.UpdatePause))
        {
            undo.UpdatePause ??= WindowsSettings.ReadPause();
            actions.Add(() => Result($"Windows Update を{ApplyOption.PauseDays}日間停止", WindowsSettings.WritePause(WindowsSettings.PauseValues(DateTime.UtcNow, ApplyOption.PauseDays))));
        }
        if (actions.Count == 0) { log.Add("変更が必要な設定はありません"); return log; }
        if (!TrySaveUndo(undo, hadUndo, log)) return log;
        var results = actions.Select(a => a()).OfType<string>().ToList();
        log.AddRange(results);
        // 1つも適用できなかったら記録を残さない。途中まで書けたものがありうるので、消す前に元の値へ戻す
        if (!hadUndo && !results.Any(l => l.StartsWith("完了", StringComparison.Ordinal))) Undo();
        return log;
    }

    private static readonly bool[] AudioDirections = [true, false];

    /// <summary>既定の機器のうち、切り替えが必要なもの。</summary>
    public static bool IsWrongAudio(AudioDevice d, Profile p) => d.IsDefault && (Diagnosis.IsControllerAudio(d.Name, p)
        || (d.IsOutput && p.Audio.PreferredOutputDeviceMatch is { Length: > 0 } want && !d.Name.Contains(want, StringComparison.OrdinalIgnoreCase)));

    /// <summary>コントローラー以外の音声デバイスへ戻す。</summary>
    public static List<string> FixAudio(Profile p, IReadOnlyList<AudioDevice> devices, string? lastGoodOutput, string? lastGoodInput)
    {
        var log = new List<string>();
        foreach (bool output in AudioDirections)
        {
            var all = devices.Where(d => d.IsOutput == output).ToList(); var now = all.FirstOrDefault(d => d.IsDefault);
            string want = p.Audio.PreferredOutputDeviceMatch;
            if (now is null || !IsWrongAudio(now, p)) continue;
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
        if (u.PowerValues.Count > 0) log.Add(Result("省電力・スリープ・電源ボタンの設定を復元", ok));
        if (u.PlanId is { } plan) { bool r = PowerProvider.SetActivePlan(plan); ok &= r; log.Add(Result($"電源プラン「{PowerProvider.PlanName(plan)}」を復元", r)); }
        else if (u.PowerValues.Count > 0) ok &= PowerProvider.SetActivePlan(PowerProvider.GetActivePlan());
        if (u.AcModeBefore is { } mode) { bool r = PowerProvider.SetAcMode(mode); ok &= r; log.Add(Result($"電源モード「{PowerProvider.ModeName(mode)}」を復元", r)); }
        if (u.GameModeChanged) { bool r = IsConsoleUser() && WriteGameMode(u.GameModeBefore); ok &= r; log.Add(Result("ゲームモードを復元", r)); }
        if (u.RecordingBefore is { } rec) { bool r = IsConsoleUser() && WindowsSettings.WriteRecording(rec); ok &= r; log.Add(Result("バックグラウンド録画の設定を復元", r)); }
        if (u.ShortcutFlags is { } keys) { bool r = IsConsoleUser() && WindowsSettings.WriteShortcutFlags(keys); ok &= r; log.Add(Result("固定キーのショートカットを復元", r)); }
        if (u.MouseParams is { } mouse) { bool r = IsConsoleUser() && WindowsSettings.WriteMouseParams(mouse); ok &= r; log.Add(Result("ポインターの精度を高める設定を復元", r)); }
        if (u.ToastChanged) { bool r = IsConsoleUser() && WindowsSettings.WriteToastEnabled(u.ToastBefore); ok &= r; log.Add(Result("通知のポップアップ設定を復元", r)); }
        if (u.WindowedOptChanged) { bool r = IsConsoleUser() && WindowsSettings.WriteDirectXGlobalSettings(u.DirectXSettingsBefore); ok &= r; log.Add(Result("ウィンドウゲームの最適化を復元", r)); }
        if (u.UserValues.Count > 0) { bool r = IsConsoleUser() && WindowsSettings.WriteValues(u.UserValues); ok &= r; log.Add(Result("Windows の案内・自動再生を復元", r)); }
        if (u.Hags is { } hags) { bool r = WindowsSettings.WriteValues(hags, Registry.LocalMachine); ok &= r; log.Add(Result("GPU スケジューリングを復元（再起動後に有効）", r)); }
        if (u.Rate is { } rate)
        {
            // モニターを替えた後などで元の値を選べないときは、戻しようがないので記録を残さない
            if (DisplayProvider.ReadRates(rate.Device) is not { } now || !now.Choices.Contains(rate.Before)) log.Add($"確認: 今のモニターでは {rate.Before}Hz を選べないため、リフレッシュレートは変更しません");
            else { bool r = now.Now == rate.Before || DisplayProvider.SetRate(rate.Device, rate.Before, true); ok &= r; log.Add(Result($"リフレッシュレートを {rate.Before}Hz に復元", r)); }
        }
        if (u.UpdatePause is { } pause) { bool r = WindowsSettings.WritePause(pause); ok &= r; log.Add(Result("Windows Update の一時停止を復元", r)); }
        if (ok) { TryDelete(UndoPath); TryDelete(LocalUndoPath); } else log.Add("戻せなかった項目があるため、変更前の記録を残しました");
        return log;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>適用済みの記録があるのに、現在の値が適用したものと違う。</summary>
    public bool IsReverted(PowerInfo w)
    {
        if (LoadUndo() is not { } u || u.Profile != Profile.Name) return false;
        bool Applied(Guid s) => u.PowerValues.Any(v => v.Setting == s && v.Plan == w.PlanId);
        return (u.AppliedPlan is { } g && !PowerProvider.Meets(w.PlanId, g) && w.AvailablePlans.Contains(g)) || (u.GameModeChanged && !ReadGameMode())
            || (Applied(PowerProvider.UsbSuspend) && w.UsbSuspendOff == false) || (Applied(PowerProvider.PcieAspm) && w.PcieAspmOff == false);
    }

    private bool TrySaveUndo(UndoRecord u, bool hadUndo, List<string> log)
    {
        try { Json.Save(LocalUndoPath, u); Json.Save(UndoPath, u); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (!hadUndo) TryDelete(LocalUndoPath);
            log.Add("失敗: 変更前の値を保存できないため、設定は変更していません（" + e.Message + "）");
            return false;
        }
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
