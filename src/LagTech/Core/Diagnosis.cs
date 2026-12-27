using LagTech.Profiles;
using LagTech.Providers;

namespace LagTech.Core;

public static class Fix
{
    public const string PowerPlan = "power", PowerSaving = "powersaving", Audio = "audio", GameMode = "gamemode", DisplaySettings = "display", All = "all";
}

/// <summary>状態と基準から健康診断の結果を作る。副作用を持たない。</summary>
public static class Diagnosis
{
    public static List<CheckResult> Evaluate(SystemState s, Profile p)
    {
        var r = new List<CheckResult>();
        Power(s, p, r); Gpu(s, p, r); Cpu(s, p, r); Display(s, p, r); Audio(s, p, r); Controllers(s, r);
        Background(s, r); Frames(s, r); Network(s, p, r); History(s, r); Tool(s, r);
        return r;
    }

    public static Level Worst(IEnumerable<CheckResult> r) => r.Select(x => x.Level).DefaultIfEmpty(Level.Ok).Max();

    private static LagEvent? LastBad(SystemState s, EventKind k) => s.Recent.LastOrDefault(e => e.Kind == k && e.Level >= Level.Warn);

    /// <summary>GPU の電力ブレーキのイベント文。電源側の判定でも、これで探す。</summary>
    public const string PowerBrakeText = "GPU の電力ブレーキが作動";
    public const string ThermalText = "GPU が温度制限に達しました";

    /// <summary>不足とみなす fps。基準がモニターで、画面を読めないときは 0。</summary>
    public static double TargetFps(Profile p, IReadOnlyList<DisplayInfo> displays) =>
        p.PerformanceThresholds.TargetFps > 0 ? p.PerformanceThresholds.TargetFps : Math.Round(displays.FirstOrDefault(d => d.Primary)?.Hz ?? 0);

    public static string HighLoadText(SystemState s, HighLoad which) => which == HighLoad.Gpu
        ? $"GPU の高負荷状態が続いています。（{s.Now.GpuUtil:0}%）" : $"CPU の高負荷状態が続いています。（{s.Now.Cpu:0}%）";
    public static string FpsText(SystemState s) => $"{s.Now.Fps:0}fps（基準 {s.TargetFps:0}fps）";

    /// <summary>健康診断の上側に、分類名と並べて出す短い値。なければ空。</summary>
    public static string Headline(SystemState s, string category)
    {
        switch (category)
        {
            case "CPU": return float.IsNaN(s.Now.Cpu) ? "" : $"{s.Now.Cpu:0}%";
            case "GPU": return float.IsNaN(s.Now.GpuUtil) ? "" : $"{s.Now.GpuUtil:0}%";
            case "映像出力" when s.Displays.FirstOrDefault(d => d.Primary) is { } d:
                string size = (d.Width, d.Height) switch { (1920, 1080) => "フルHD", (2560, 1440) => "2K", (3840, 2160) => "4K", _ => $"{d.Width}×{d.Height}" };
                return $"{size} - {Math.Round(d.Hz)}fps";
            default: return "";
        }
    }

    private static void Power(SystemState s, Profile p, List<CheckResult> r)
    {
        const string C = "電源・給電";
        // コンセントの電力は直接測れない。GPU が電源側から制限を受けたら、GPU だけでなく電源の問題としても示す
        bool brake = (s.Now.GpuReasons & GpuReason.PowerBrake) != 0; var last = s.Recent.LastOrDefault(e => e.Kind == EventKind.GpuThrottle && e.Message.StartsWith(PowerBrakeText, StringComparison.Ordinal));
        if (brake || last is not null)
            r.Add(new(C, "電力の供給", Level.Bad, brake ? "不足の疑い（GPU の電力ブレーキ）" : $"{last!.LocalTime:HH:mm:ss} 不足の疑い（GPU の電力ブレーキ）", "コンセント・タコ足配線・電源ユニットを確認", EventAt: brake ? 0 : last!.UnixMs));
        if (s.Sudden is { Cause: StopCause.Unknown } stop)
            r.Add(new(C, "前回の終了", Level.Warn, $"{stop.Last.LocalTime:M/d HH:mm} ごろ、突然止まりました（14日間で{stop.Count}件）", "電源が切れた可能性があります。コンセント・タップ・電源ケーブルを確認してください。" + Before(stop.Last)));
        if (s.Power is not { } w) { r.Add(new(C, "電源", Level.Info, "取得できません")); return; }
        if (!w.OnAc) r.Add(new(C, "給電", Level.Bad, $"バッテリー駆動 {w.BatteryPercent}%", "AC アダプターの接続とコンセントを確認してください"));
        else if (w.Discharging) r.Add(new(C, "給電", Level.Bad, $"AC 接続中なのに放電中（{Math.Abs(w.RateMw) / 1000.0:0.0}W）", "AC アダプターの W 数不足です。純正または高出力のものに交換してください"));
        else r.Add(new(C, "給電", Level.Ok, w.HasBattery ? $"AC 接続（電池 {w.BatteryPercent}%）" : "AC（バッテリーなし）"));

        var target = PowerProvider.PlanGuid(p.Power.TargetPlan);
        string plan = $"{w.PlanName} / 電源モード: {w.ModeName}";
        if (target is { } t && !PowerProvider.Meets(w.PlanId, t))
            r.Add(w.AvailablePlans.Contains(t)
                ? new(C, "電源プラン", Level.Warn, plan, $"{Profile.Name}は「{PowerProvider.PlanName(t)}」です", Fix.PowerPlan)
                : new(C, "電源プラン", Level.Info, plan, $"このPCには「{PowerProvider.PlanName(t)}」がありません"));
        else if (w.PlanId == PowerProvider.PowerSaver && p.Power.WarnOnPowerSaver) r.Add(new(C, "電源プラン", Level.Warn, plan, "省電力プランです。バランス等に変更してください"));
        else r.Add(new(C, "電源プラン", Level.Ok, plan));

        bool usb = p.Power.DisableUsbSelectiveSuspend && w.UsbSuspendOff == false, pcie = p.Power.DisablePcieLinkStatePowerManagement && w.PcieAspmOff == false;
        if (usb || pcie) r.Add(new(C, "USB・PCIe 省電力", Level.Warn, string.Join("、", new[] { usb ? "USB が有効" : null, pcie ? "PCIe が有効" : null }.OfType<string>()), "省電力による瞬断や遅れの原因になります", Fix.PowerSaving));
        else r.Add(new(C, "USB・PCIe 省電力", Level.Ok, "問題なし"));
    }

    /// <summary>止まる直前の GPU の状態。熱や負荷が原因かを見分ける手がかりにする。</summary>
    private static string Before(LastSample l) => float.IsNaN(l.GpuTemp) ? "" : $"直前の GPU は {l.GpuTemp:0}℃{(float.IsNaN(l.GpuPower) ? "" : $" / {l.GpuPower:0}W")}";

    private static void Gpu(SystemState s, Profile p, List<CheckResult> r)
    {
        const string C = "GPU"; var n = s.Now;
        if (s.GpuName is null)
        {
            r.Add(new(C, "GPU", Level.Info, s.Adapters.FirstOrDefault() ?? "不明", "この GPU は温度やクロックを取得できません"));
            return;
        }
        r.Add(new(C, "名称", Level.Ok, s.GpuName + (s.GpuDriver.Length > 0 ? $"（{s.GpuDriver}）" : "")));
        if ((n.GpuReasons & GpuReason.PowerBrake) != 0) r.Add(new(C, "電力", Level.Bad, "電力ブレーキが作動中", "電源ユニットの容量不足、または GPU 補助電源の接続不良が疑われます"));
        else if ((n.GpuReasons & (GpuReason.HwSlowdown | GpuReason.HwThermal)) == GpuReason.HwSlowdown) r.Add(new(C, "電力", Level.Bad, "ハードウェアによるクロック制限が作動中", "給電と温度を確認してください"));
        else if (LastBad(s, EventKind.GpuThrottle) is { } e) r.Add(new(C, "性能の制限", e.Level, $"{e.LocalTime:HH:mm:ss} {e.Message}", "直近5分に発生しました", EventAt: e.UnixMs));
        else r.Add(new(C, "電力", Level.Ok, float.IsNaN(n.GpuPower) ? "制限なし" : $"制限なし（{n.GpuPower:0}W）"));

        if ((s.HighLoad & HighLoad.Gpu) != 0) r.Add(new(C, "負荷", Level.Warn, HighLoadText(s, HighLoad.Gpu), FpsText(s) + "。画質か解像度を下げてください"));
        else if (!float.IsNaN(n.GpuUtil)) r.Add(new(C, "負荷", Level.Ok, $"{n.GpuUtil:0}%"));

        string temp = float.IsNaN(n.GpuTemp) ? "不明" : $"{n.GpuTemp:0}℃";
        if ((n.GpuReasons & GpuReason.HwThermal) != 0) r.Add(new(C, "温度", Level.Bad, $"{temp} 過熱でクロック低下中", "吸排気とファンの回転を確認してください"));
        else if (((n.GpuReasons & GpuReason.SwThermal) != 0 && s.Recent.Any(e => e.Message.StartsWith(ThermalText, StringComparison.Ordinal))) || n.GpuTemp >= p.PerformanceThresholds.GpuTempWarnC) r.Add(new(C, "温度", Level.Warn, temp, "吸排気をふさいでいないか確認してください"));
        else r.Add(new(C, "温度", Level.Ok, temp));
    }

    private static void Cpu(SystemState s, Profile p, List<CheckResult> r)
    {
        const string C = "CPU"; var n = s.Now;
        string v = float.IsNaN(n.Cpu) ? "計測中" : $"{n.Cpu:0}%（最大コア {n.CpuMaxCore:0}%）";
        if ((s.HighLoad & HighLoad.Cpu) != 0) r.Add(new(C, "負荷", Level.Warn, HighLoadText(s, HighLoad.Cpu), FpsText(s) + "。裏のアプリを閉じても変わらなければ、PC の性能不足の可能性があります"));
        else r.Add(n.Cpu >= p.PerformanceThresholds.CpuSpikeWarnPercent ? new(C, "負荷", Level.Warn, v, "裏で重い処理が動いていないか確認してください") : new(C, "負荷", Level.Ok, v));
        if (LastBad(s, EventKind.CpuThrottle) is { } e) r.Add(new(C, "クロック", e.Level, e.Message, "CPU の冷却、または電源側からの制限（PROCHOT）が疑われます", EventAt: e.UnixMs));
        else r.Add(new(C, "クロック", Level.Ok, float.IsNaN(n.CpuPerf) ? "取得できません" : $"定格比 {n.CpuPerf:0}%"));
        if (n.Dpc >= 10) r.Add(new(C, "割り込み", Level.Warn, $"{n.Dpc:0.0}%", "ドライバーや USB 機器が CPU を占有しています"));
        r.Add(n.Mem >= 90 ? new(C, "メモリ", Level.Warn, $"{n.Mem:0}% 使用", "不要なアプリを終了してください") : new(C, "メモリ", Level.Ok, float.IsNaN(n.Mem) ? "計測中" : $"{n.Mem:0}% 使用"));
    }

    private static void Display(SystemState s, Profile p, List<CheckResult> r)
    {
        const string C = "映像出力"; var o = p.Display;
        if (s.Displays.Count == 0) { r.Add(new(C, "画面", Level.Info, "取得できません")); return; }
        foreach (var d in s.Displays)
        {
            string v = $"{d.Width}×{d.Height} / {d.Hz:0.##}Hz（最大 {d.MaxHz:0}Hz）", item = d.Name + (d.Primary ? "（メイン）" : "");
            if (d.Hz < o.MinRefreshRateHz - o.RefreshRateToleranceHz) r.Add(new(C, item, Level.Bad, v, "リフレッシュレートが低すぎます。ケーブルと表示設定を確認してください", Fix.DisplaySettings));
            else if (d.Primary && d.Hz < o.RecommendedRefreshRateHz - o.RefreshRateToleranceHz && d.MaxHz > d.Hz + o.RefreshRateToleranceHz)
                r.Add(new(C, item, Level.Warn, v, "モニターの対応値より低い設定です", Fix.DisplaySettings));
            else r.Add(new(C, item, Level.Ok, v));
            if (d.Hdr && o.WarnOnHdrEnabled) r.Add(new(C, item + " HDR", Level.Warn, "オン", "意図していなければオフにしてください", Fix.DisplaySettings));
            if (d.Cloned && o.WarnOnDuplicateDisplay) r.Add(new(C, item + " 複製", Level.Warn, "複製表示中", "遅い方の画面に合わせられることがあります。配信用でなければ解除してください", Fix.DisplaySettings));
        }
        var main = s.Displays.FirstOrDefault(d => d.Primary);
        if (o.WarnOnIntegratedGpu && main is not null && IsIntegrated(main.Adapter) && s.GpuName is not null && !IsIntegrated(s.GpuName))
            r.Add(new(C, "接続先", Level.Bad, main.Adapter, "マザーボード側の端子につながっています。GPU 側の端子に挿し替えてください（ノートPCでは正常な場合があります）"));
    }

    internal static bool IsIntegrated(string name) =>
        (name.Contains("Intel", StringComparison.OrdinalIgnoreCase) && !name.Contains("Arc", StringComparison.OrdinalIgnoreCase)) ||
        name.TrimEnd().EndsWith("Radeon(TM) Graphics", StringComparison.OrdinalIgnoreCase) || name.TrimEnd().EndsWith("Radeon Graphics", StringComparison.OrdinalIgnoreCase);

    public static bool IsControllerAudio(string name, Profile p) => p.Audio.ControllerAudioKeywords.Any(k => k.Length > 0 && name.Contains(k, StringComparison.OrdinalIgnoreCase));

    private static readonly bool[] AudioDirections = [true, false];

    private static void Audio(SystemState s, Profile p, List<CheckResult> r)
    {
        const string C = "オーディオ";
        foreach (bool output in AudioDirections)
        {
            string item = output ? "出力" : "入力";
            var d = s.Audio.FirstOrDefault(a => a.IsOutput == output && a.IsDefault);
            if (d is null) { r.Add(new(C, item, output ? Level.Warn : Level.Info, "既定のデバイスがありません", output ? "ヘッドセットや HDMI の接続を確認してください" : "")); continue; }
            string want = p.Audio.PreferredOutputDeviceMatch;
            if (p.Audio.BlockControllerAudioAsDefault && IsControllerAudio(d.Name, p)) r.Add(new(C, item, Level.Bad, d.Name, "コントローラー側に切り替わっています", Fix.Audio));
            else if (output && want.Length > 0 && !d.Name.Contains(want, StringComparison.OrdinalIgnoreCase)) r.Add(new(C, item, Level.Warn, d.Name, $"選んだ機器は「{want}」です", Fix.Audio));
            else r.Add(new(C, item, Level.Ok, d.Name));
        }
        if (s.AudioReturn is { } st) r.Add(new(C, "自動復帰", s.AudioReturnProblem ? Level.Warn : Level.Ok, st, s.AudioReturnProblem ? "設定タブで戻す先を確認してください。出力先を戻すと再開します" : ""));
    }

    private static void Controllers(SystemState s, List<CheckResult> r)
    {
        const string C = "コントローラー";
        var pads = s.Controllers.Where(c => c.Mode != "Keyboard").ToList();
        if (pads.Count == 0) r.Add(new(C, "接続", Level.Info, "なし（キーボードのみ）"));
        else r.Add(new(C, "接続", pads.Count > 2 ? Level.Warn : Level.Ok, string.Join("、", pads.Select(c => $"{c.Name} [{c.Mode}/{c.Connection}]")), pads.Count > 2 ? "3台以上つながっています。使わないものを外してください" : ""));
        if (pads.Any(c => c.Virtual)) r.Add(new(C, "仮想コントローラー", Level.Warn, "あり", "変換ソフトが残っています。二重入力や遅れの原因になります"));
        if (pads.Any(c => c.Connection == "Bluetooth")) r.Add(new(C, "接続方式", Level.Warn, "Bluetooth 接続あり", "混信や遅れを避けるため USB 接続を勧めます"));
        if (LastBad(s, EventKind.Controller) is { } e) r.Add(new(C, "抜き差し", Level.Warn, $"{e.LocalTime:HH:mm:ss} {e.Message}", "ケーブルの緩みを確認してください", EventAt: e.UnixMs));
    }

    private static void Background(SystemState s, List<CheckResult> r)
    {
        const string C = "バックグラウンド"; var e = LastBad(s, EventKind.ProcessSpike);
        r.Add(e is null ? new(C, "高負荷プロセス", Level.Ok, "なし（直近5分）") : new(C, "高負荷プロセス", e.Level, $"{e.LocalTime:HH:mm:ss} {e.Message}", "更新・スキャン・ダウンロードが動いていないか確認してください", EventAt: e.UnixMs));
    }

    private static void Frames(SystemState s, List<CheckResult> r)
    {
        const string C = "フレームタイム";
        if (s.FrameError is not null) { r.Add(new(C, "計測", Level.Info, "使えません", s.FrameError)); return; }
        if (s.GameName is null) { r.Add(new(C, "計測", Level.Info, "ゲーム待ち", "ゲームを起動すると自動で計測します")); return; }
        var spikes = s.Recent.Where(e => e.Kind == EventKind.FrameSpike && e.Level >= Level.Warn).ToList(); // 読み込み中のもの（参考）は数えない
        string state = s.Now.Loading ? " / 読み込み・準備中" : "";
        r.Add(new(C, s.GameName, spikes.Select(e => e.Level).DefaultIfEmpty(Level.Ok).Max(), $"{s.Now.Fps:0}fps / 最大 {s.Now.FrameMaxMs:0.0}ms / 直近5分のカクつき {(spikes.Count > 0 ? "あり" : "なし")}{state}", spikes.Count > 0 ? "イベント一覧で同じ時刻の原因を確認してください"
            : s.LowFps && s.HighLoad == HighLoad.None ? $"基準（{s.TargetFps:0}fps）より低めです。意図した上限でなければ、ゲームの fps 上限と垂直同期を確認してください" : "", EventAt: spikes.Count > 0 ? spikes.Max(e => e.UnixMs) : 0));
    }

    private static void Network(SystemState s, Profile p, List<CheckResult> r)
    {
        const string C = "ネットワーク"; var n = s.Network;
        if (p.Network.Mode == NetworkMode.Off) return;
        if (!n.Connected) { r.Add(new(C, "接続", Level.Info, "未接続", "オフライン対戦なら問題ありません")); return; }
        string v = $"{(n.Wifi ? "Wi-Fi" : "有線")} {n.LinkMbps:0}Mbps";
        if (!n.Wifi && n.LinkMbps is > 0 and <= 100) r.Add(new(C, "接続", Level.Warn, v, "ケーブルの劣化やハブが原因で速度が落ちている可能性があります"));
        else if (n.Wifi && p.Network.WarnOnWifi) r.Add(new(C, "接続", Level.Warn, v, "有線接続を勧めます"));
        else r.Add(new(C, "接続", Level.Ok, v));
        if (n.Vpn) r.Add(new(C, "VPN", Level.Warn, "使用中", "遅延が増えます。不要なら切断してください"));
        if (n.Wifi && !float.IsNaN(s.WifiDbm)) r.Add(s.WifiDbm <= WifiWeakDbm ? new(C, "Wi-Fi 電波", Level.Warn, $"弱い（{s.WifiDbm:0}dBm）", "ルーターに近づけるか、有線にしてください") : new(C, "Wi-Fi 電波", Level.Ok, $"{s.WifiDbm:0}dBm"));
        if (s.Gateway is { } g) r.Add(Ping("ルーター", g, !float.IsNaN(g.AvgMs) && g.AvgMs > p.Network.GatewayLatencyWarnMs, p, "Wi-Fi やケーブル、ルーターを確認してください"));
        if (s.External is { } x) r.Add(Ping("外部", x, x.JitterMs > p.Network.ExternalJitterWarnMs, p, "ルーターが正常なら、回線やプロバイダー側の可能性があります"));
        if (s.Flow.Active)
        {
            var lost = s.Recent.Where(e => e.Kind == EventKind.Receive).ToList(); int gaps = lost.Count;
            r.Add(new(C, "ゲームの受信", gaps > 0 ? Level.Warn : Level.Ok, $"毎秒{s.Flow.Packets}個 / 最大間隔 {s.Flow.MaxGapMs:0}ms / 直近5分の途切れ {gaps}回", gaps > 0 ? "ルーターと外部が正常なら、相手側か経路の問題です" : "", EventAt: gaps > 0 ? lost.Max(e => e.UnixMs) : 0));
        }
        if (LastBad(s, EventKind.Network) is { } ev) r.Add(new(C, "直近の異常", ev.Level, $"{ev.LocalTime:HH:mm:ss} {ev.Message}", "イベント一覧で前後を確認してください", EventAt: ev.UnixMs));
    }

    public const float WifiWeakDbm = -70;

    private static CheckResult Ping(string item, PingStats g, bool slow, Profile p, string advice)
    {
        const string C = "ネットワーク";
        if (g.Count < 5) return new(C, item, Level.Info, "計測中");
        // 応答しない設定の機器は珍しくないため、一度も応答がなければ異常とは言わない
        if (!g.Replied) return new(C, item, Level.Info, "ping に応答しません", item == "外部" ? "宛先が正しいか、別の宛先でも試してください" : "ルーターの設定による場合があり、異常とは限りません");
        string v = $"平均 {g.AvgMs:0}ms / ゆらぎ {g.JitterMs:0.0}ms / 損失 {g.LossPercent:0.0}%";
        return slow || g.LossBad(p.Network.PacketLossWarnPercent) ? new(C, item, Level.Warn, v, advice) : new(C, item, Level.Ok, v);
    }

    /// <summary>今回の起動で、訂正済みのエラーがこの数に達したら注意にする。公式の目安はなく、たまに出る程度では騒がないための値</summary>
    private const int CorrectedWarnCount = 100;

    // 過去の起動で起きたことは今のラグとは分けて扱い、「参考」にとどめる。例外は、直前の起動が記録中に突然止まったとき（また落ちるおそれがある）
    private static void History(SystemState s, List<CheckResult> r)
    {
        const string C = "過去の異常";
        var severe = s.Faults.Items.Where(f => !f.Corrected).ToList(); var corrected = s.Faults.Items.Where(f => f.Corrected).ToList();
        var cur = severe.Where(f => f.CurrentBoot).ToList(); var old = severe.Where(f => !f.CurrentBoot).ToList();
        if (cur.Count > 0) r.Add(new(C, "今回の起動", Level.Bad, $"{cur[0].LocalTime:HH:mm} {cur[0].Kind} ほか計{cur.Count}件", cur[0].Message, EventAt: new DateTimeOffset(cur[0].LocalTime).ToUnixTimeMilliseconds()));
        if (old.Count > 0) r.Add(new(C, "過去の起動", Level.Info, $"{old[0].LocalTime:M/d HH:mm} {old[0].Kind}（14日間で{old.Count}件）", old[0].Message));
        if (corrected.Count > 0)
        {
            int now = corrected.Count(f => f.CurrentBoot); bool many = now >= CorrectedWarnCount; var last = corrected[0];
            r.Add(new(C, "訂正済みのエラー", many ? Level.Warn : Level.Info, $"今回{now}件 / 14日間で{corrected.Count}件{(corrected.Count >= EventLogProvider.MaxCorrected ? "以上" : "")}",
                (many ? "回数が多めです。GPU などの差し込み、ドライバー、BIOS を確認してください。" : "増え続けなければ、対処は不要です。") + $"{last.Message} 最後は {last.LocalTime:M/d HH:mm}", EventAt: many ? new DateTimeOffset(last.LocalTime).ToUnixTimeMilliseconds() : 0));
        }
        if (s.Sudden is { Cause: StopCause.BlueScreen } b) r.Add(new(C, "前回の終了", Level.Warn, $"{b.Last.LocalTime:M/d HH:mm} ごろ、{b.Text} で止まりました", "ドライバーや部品の不調が疑われます。" + Before(b.Last)));
        if (s.PreviousCrashed) r.Add(new(C, "前回の記録", Level.Info, "前回は異常終了", "イベント一覧の「過去の起動」で、落ちる直前の記録を見られます"));
        if (s.Faults.Items.Count == 0)
        {
            // 記録が短い（復元やログ消去の直後）ときに「異常なし」と言わない
            bool enough = s.Faults.Readable && s.Faults.OldestRecord is { } o && o < DateTime.Now.AddDays(-1);
            r.Add(enough ? new(C, "Windows の記録", Level.Ok, "14日間なし") : new(C, "Windows の記録", Level.Info, "記録なし", "古い記録が残っていないため、異常がなかったとは言えません"));
        }
    }

    private static void Tool(SystemState s, List<CheckResult> r)
    {
        const string C = "設定・記録";
        // ゲームモードはユーザーごとの設定。別のアカウントで昇格していると、対戦する人の値は読めない
        if (!s.SameUser) r.Add(new(C, "ゲームモード", Level.Info, "確認できません", "ログオン中と別のユーザーで実行中です。Windows の設定で確認してください"));
        else if (s.GameMode is { } g) r.Add(g ? new(C, "ゲームモード", Level.Ok, "オン") : new(C, "ゲームモード", Level.Warn, "オフ", "", Fix.GameMode));
        if (s.SettingsReverted) r.Add(new(C, "適用した設定", Level.Warn, "元に戻っています", "再起動などで戻りました。もう一度適用してください", Fix.All));
        if (s.StoreError is not null) r.Add(new(C, "記録の保存", Level.Warn, "保存できません", s.StoreError + "（メモリ上には残っています）"));
        else if (s.RestoreDetected && s.DataOnSystemDrive) r.Add(new(C, "記録の保存", Level.Warn, "再起動で消えます", "本体が再起動で元に戻る設定です。保存先を USB メモリに変えてください"));
        else if (s.RestoreDetected) r.Add(new(C, "本体の復元", Level.Info, "再起動で元に戻ります", "記録は保存先に残りますが、設定は再起動のたびに適用し直してください"));
        if (!s.Elevated) r.Add(new(C, "権限", Level.Info, "一般権限", "フレームタイム計測と一部の設定変更が使えません。管理者として起動してください"));
    }
}
