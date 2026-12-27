using LagTech.Core;
using LagTech.Profiles;
using LagTech.Providers;

namespace LagTech.Actions;

[Flags] public enum ApplyItem { None = 0, Plan = 1, Usb = 2, Pcie = 4, GameMode = 8, Audio = 16, Sleep = 32, ShortcutKeys = 64, Recording = 128, UpdatePause = 256, Mode = 512, MouseAccel = 1024, Notifications = 2048, WindowedOpt = 4096, PowerButton = 8192, AutoPlay = 16384, Suggestions = 32768, RefreshRate = 65536, Hags = 131072 }

/// <summary>一括適用のウィンドウに出す1項目。</summary>
/// <param name="Current">今の状態。変更できない・不要なときは、その理由</param>
/// <param name="Needed">変更でき、その必要がある</param>
/// <param name="Note">選ぶ前に知っておいてほしいこと</param>
/// <param name="Optional">人に決めてもらう項目。最初は選ばない</param>
/// <param name="Rates">値を選ぶ項目の選択肢</param>
public sealed record ApplyOption(ApplyItem Item, string Title, string Current, bool Needed, string Note = "", bool Optional = false, RefreshRates? Rates = null)
{
    public const int PauseDays = 7;

    /// <summary>今の状態から、選べる項目を作る。項目を増やすときはここに足す。</summary>
    /// <param name="readPlan">電源プランごとの省電力の設定。プランを切り替えると、切り替え先の値が効くため両方を見る</param>
    public static List<ApplyOption> List(SystemState s, Profile p, WindowsState win, Func<Guid, PlanState> readPlan, DateTime utcNow)
    {
        const string Done = "設定済み", Unknown = "取得できません", OtherUser = "別のユーザーで実行中のため変更できません";
        var r = new List<ApplyOption>(); bool switching = false;
        if (PowerProvider.PlanGuid(p.Power.TargetPlan) is { } plan)
        {
            string title = $"電源プランを「{PowerProvider.PlanName(plan)}」にする";
            switching = s.Power is { } x && !PowerProvider.Meets(x.PlanId, plan) && x.AvailablePlans.Contains(plan);
            r.Add(new(ApplyItem.Plan, title, s.Power is not { } w ? Unknown : switching ? "今: " + w.PlanName : !PowerProvider.Meets(w.PlanId, plan) ? "このPCにはありません" : w.PlanId == plan ? Done : $"設定済み（{w.PlanName}）", switching));
        }
        const string ModeTitle = "電源モードを「最適なパフォーマンス」にする（電源接続中）";
        r.Add(win.AcMode is not { } mode ? new(ApplyItem.Mode, ModeTitle, "このPCでは変更できません", false) : mode == PowerProvider.BestPerformanceMode ? new(ApplyItem.Mode, ModeTitle, Done, false) : new(ApplyItem.Mode, ModeTitle, "今: " + PowerProvider.ModeName(mode), true));
        PlanState? now = s.Power is { } pw ? readPlan(pw.PlanId) : null, next = switching ? readPlan(PowerProvider.PlanGuid(p.Power.TargetPlan)!.Value) : null;
        void Saving(ApplyItem item, string title, string bad, Func<PlanState, bool?> ok)
        {
            bool? a = now is null ? null : ok(now), b = next is null ? null : ok(next);
            r.Add(new(item, title, a == false ? "今: " + bad : b == false ? $"切り替え先のプランでは{bad}" : a is null ? Unknown : Done, a == false || b == false));
        }
        if (p.Power.DisableUsbSelectiveSuspend) Saving(ApplyItem.Usb, "USB の省電力をオフにする", "オン", x => x.UsbSuspendOff);
        if (p.Power.DisablePcieLinkStatePowerManagement) Saving(ApplyItem.Pcie, "PCIe の省電力をオフにする", "オン", x => x.PcieAspmOff);
        Saving(ApplyItem.Sleep, "スリープ・画面オフ・ディスク停止を止める（電源接続中）", "一定時間で切れる", x => x.StaysAwake);
        Saving(ApplyItem.PowerButton, "本体の電源ボタンを押しても何もしない（電源接続中）", "シャットダウンやスリープになる", x => x.ButtonOff);

        // ユーザーごとの設定。別のユーザーで昇格していると、対戦する人の設定は変えられない
        void PerUser(ApplyItem item, string title, string bad, bool? wrong, string unknown = Unknown) => r.Add(!s.SameUser ? new(item, title, OtherUser, false) : new(item, title, wrong switch { true => "今: " + bad, false => Done, _ => unknown }, wrong == true));
        if (p.Windows.EnableGameMode) PerUser(ApplyItem.GameMode, "ゲームモードをオンにする", "オフ", !s.GameMode);
        PerUser(ApplyItem.Recording, "ゲームのバックグラウンド録画をオフにする", "オン", win.Recording);
        PerUser(ApplyItem.ShortcutKeys, "固定キーのショートカットをオフにする（Shift 5回など）", "オン", win.ShortcutKeys);
        PerUser(ApplyItem.MouseAccel, "ポインターの精度を高める（マウス加速）をオフにする", "オン", win.MouseAccel);
        PerUser(ApplyItem.Notifications, "通知のポップアップをオフにする", "オン", win.ToastEnabled);
        PerUser(ApplyItem.Suggestions, "Windows の案内（初期設定の続き・ヒント）を出さない", "出る", win.Suggestions);
        PerUser(ApplyItem.AutoPlay, "自動再生をオフにする（USB メモリなど）", "オン", win.AutoPlay);
        PerUser(ApplyItem.WindowedOpt, "ウィンドウゲームの最適化をオンにする（DirectX 10・11 のゲーム）", "オンになっていない", !win.WindowedOpt, "Windows 11 で使えます");

        bool paused = win.PausedUntil is { } until && until > utcNow.AddDays(1);
        r.Add(new(ApplyItem.UpdatePause, $"Windows Update を{PauseDays}日間止める", paused ? $"設定済み（{win.PausedUntil!.Value.ToLocalTime():M/d} まで）" : !s.Elevated ? "管理者として起動すると選べます" : "今: 止めていない", !paused && s.Elevated));

        var wrongAudio = s.Audio.Where(d => SettingsApplier.IsWrongAudio(d, p)).ToList();
        r.Add(new(ApplyItem.Audio, "音声をコントローラー以外に切り替える", wrongAudio.Count == 0 ? "切り替え不要" : "今: " + string.Join("、", wrongAudio.Select(d => d.Name)), wrongAudio.Count > 0));

        // ここから下は、台や大会によって決める項目
        bool many = win.Rates is { Choices.Count: > 1 };
        r.Add(new(ApplyItem.RefreshRate, "メインモニターのリフレッシュレートを変える", win.Rates is not { } rates ? Unknown : many ? "" : $"{rates.Now}Hz（ほかに選べる値がありません）", many,
            "値を選ぶとチェックが付きます。ゲームを起動する前に変えてください。", true, many ? win.Rates : null));
        bool canHags = win.Hags == HagsState.Off && s.Elevated;
        r.Add(new(ApplyItem.Hags, "GPU スケジューリング（HAGS）をオンにする", win.Hags switch { null => Unknown, HagsState.Unsupported => "このPCでは使えません", HagsState.On => Done, HagsState.Pending => "設定済み（再起動後に有効）", _ => canHags ? "今: オフ" : "管理者として起動すると選べます" }, canHags,
            "再起動するまで効きません。再起動で元に戻る PC（復元ソフト入り）では使えません。", true));
        return r;
    }
}
