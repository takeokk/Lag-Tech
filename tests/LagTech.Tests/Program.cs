using LagTech.Actions;
using LagTech.Core;
using LagTech.Profiles;
using LagTech.Providers;
using LagTech.UI;

// 外部ライブラリを使わない簡易テスト。失敗があれば終了コード 1。
int failed = 0, passed = 0;
void Test(string name, Action body)
{
    try { body(); passed++; }
    catch (Exception e) { failed++; Console.WriteLine($"FAIL {name}: {e.Message}"); }
}
static void Eq<T>(T want, T got) { if (!EqualityComparer<T>.Default.Equals(want, got)) throw new Exception($"期待 {want} / 実際 {got}"); }
static void True(bool c, string why = "条件が偽") { if (!c) throw new Exception(why); }
string Temp() { var d = Path.Combine(Path.GetTempPath(), "LagTechTest-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); return d; }

Test("リングバッファは古いものから捨てる", () =>
{
    var b = new RingBuffer<int>(3); for (int i = 1; i <= 5; i++) b.Add(i);
    True(b.Latest().SequenceEqual([3, 4, 5])); True(b.Latest(2).SequenceEqual([4, 5]));
    True(b.LatestWhile(x => x >= 4).SequenceEqual([4, 5]));
    True(b.LatestWhile(x => x >= 10).Count == 0);
    True(b.LatestWhile(x => x >= 1).SequenceEqual([3, 4, 5]));
});
Test("主要なプロバイダーとストアは二重 Dispose しても安全", () =>
{
    var d = Temp();
    var s = new SessionStore(d, "b", "s-dup", "", "t"); s.Dispose(); s.Dispose();
    var c = new CpuProvider(); c.Dispose(); c.Dispose();
    var a = new AudioProvider(); a.Dispose(); a.Dispose();
    var p = new PingProvider(); p.Dispose(); p.Dispose();
    var fw = new FaultWatcher(DateTime.UtcNow); fw.Dispose(); fw.Dispose();
    if (GpuProvider.Create() is { } g) { g.Dispose(); g.Dispose(); }
    Eq(0, CauseFinder.ForSpikes([], [], [], null).Count);
});
Test("起動の種類を判別し、同じ起動は同じ ID になる", () =>
{
    var t = new DateTime(2026, 12, 21, 2, 39, 3, DateTimeKind.Utc);
    Eq(BootType.FastStartup, BootInfo.FromEvent(t, 1).Type); Eq(BootInfo.FromEvent(t, 1).BootId, BootInfo.FromEvent(t, 1).BootId);
    var now = new DateTime(2026, 12, 21, 12, 0, 10, DateTimeKind.Utc);
    Eq(BootInfo.FromUptime(now, 3_600_000).BootId, BootInfo.FromUptime(now.AddSeconds(60), 3_661_000).BootId); True(BootInfo.FromUptime(now, 1000).Estimated);
});
Test("履歴の保存と読み込み、異常終了の判別、壊れた行の読み飛ばし", () =>
{
    var d = Temp();
    using (var s = new SessionStore(d, "bootA", "s1", "1", "t")) { s.AddEvent(new(1000, EventKind.Power, Level.Bad, "電源\"断\"", "bootA", "s1")); s.AddSample(Sample.Empty(1), "bootA"); }
    var past = SessionStore.LoadPast(d); Eq(1, past.Count); True(past[0].CleanExit); Eq("電源\"断\"", past[0].Events[0].Message); Eq("bootA", past[0].BootId);
    var f = Directory.GetFiles(d)[0]; var lines = File.ReadAllLines(f);
    File.WriteAllText(f, string.Join("\n", lines[..^1]) + "\n{\"t\":\"event\",\"at\":12"); // 電源断で書きかけになった状態
    past = SessionStore.LoadPast(d); True(!past[0].CleanExit); Eq(1, past[0].Events.Count);
});
Test("保存先がなくなってもメモリに残し、戻れば書く", () =>
{
    var d = Temp(); var blocked = Path.Combine(d, "file"); File.WriteAllText(blocked, "x");
    using var s = new SessionStore(Path.Combine(blocked, "logs"), "b", "s2", "", "t"); s.AddEvent(new(1, EventKind.Audio, Level.Info, "保持", "b", "s2")); s.FlushNow();
    True(s.LastError is not null, "エラーになるはず"); s.ChangeDirectory(Path.Combine(d, "ok")); s.FlushNow();
    True(s.LastError is null); Eq("保持", SessionStore.LoadPast(Path.Combine(d, "ok"))[0].Events[0].Message);
});
Test("容量の上限を超えたら古い記録から消す", () =>
{
    var d = Temp(); File.WriteAllText(Path.Combine(d, "session-20200101-000000-old.jsonl"), new string('x', 5000)); File.WriteAllText(Path.Combine(d, "other.txt"), "x");
    using (var s = new SessionStore(d, "b", "s3", "", "t", 1000)) s.FlushNow();
    True(!File.Exists(Path.Combine(d, "session-20200101-000000-old.jsonl"))); True(File.Exists(Path.Combine(d, "other.txt")));
});
Test("復元ソフトの判定", () =>
{
    True(!RestoreGuard.IsRestored(null, null, "b1"), "初回"); True(!RestoreGuard.IsRestored(new("x", "b1", "s"), new("x", "b1", "s"), "b2"), "通常の再起動");
    True(RestoreGuard.IsRestored(null, new("x", "b1", "s"), "b2"), "本体側だけ消えた"); True(!RestoreGuard.IsRestored(null, new("x", "b1", "s"), "b1"), "同じ起動中"); True(!RestoreGuard.IsRestored(null, new("x", "b1", null), "b2"), "旧版の目印");
    var local = Temp(); var a = Temp(); var b = Temp(); // 新旧2つのフォルダを交互に使っても誤判定しない
    foreach (var (d, boot) in new[] { (a, "b1"), (b, "b2"), (a, "b3"), (b, "b4") }) True(!RestoreGuard.CheckAndMark(d, boot, local), "別フォルダとの混同");
    foreach (var f in Directory.GetFiles(local)) File.Delete(f); True(RestoreGuard.CheckAndMark(a, "b5", local), "復元の検知");
});

var profile = new Profile();
SystemState Good() => new()
{
    Elevated = true, GpuName = "NVIDIA GeForce RTX 4070", GameMode = true, Now = Sample.Empty(0) with { Cpu = 10, Mem = 40, GpuTemp = 60, GpuPower = 100, CpuPerf = 100, Dpc = 0 },
    Power = new(true, false, false, 100, 0, PowerProvider.HighPerformance, "高パフォーマンス", "標準", true, true, [PowerProvider.HighPerformance]),
    Displays = [new("DISPLAY1", "NVIDIA GeForce RTX 4070", 1920, 1080, 143.98, 144, true, false, false)],
    Audio = [new("a", "スピーカー", true, true), new("m", "マイク", false, true)], Network = new(true, false, 1000, false),
    Faults = new([], DateTime.Now.AddDays(-30), true),
};
Level L(SystemState s, string cat, string? item = null) => Diagnosis.Evaluate(s, profile).Where(r => r.Category == cat && (item is null || r.Item.Contains(item))).Select(r => r.Level).Max();
var sw = new PowerInfo(true, true, false, 80, 0, PowerProvider.Balanced, "バランス", "標準", true, true, [PowerProvider.Balanced]);

Test("正常な台は注意も異常も出ない", () => True(Diagnosis.Worst(Diagnosis.Evaluate(Good(), profile)) <= Level.Info, string.Join(",", Diagnosis.Evaluate(Good(), profile).Where(r => r.Level > Level.Info))));
Test("AC 接続中の放電は異常", () => Eq(Level.Bad, L(Good() with { Power = sw with { Discharging = true, RateMw = -12000 } }, "電源・給電", "給電")));
Test("電力ブレーキは異常、電力上限だけでは正常", () =>
{
    var s = Good(); Eq(Level.Bad, L(s with { Now = s.Now with { GpuReasons = GpuReason.PowerBrake } }, "GPU")); Eq(Level.Ok, L(s with { Now = s.Now with { GpuReasons = GpuReason.SwPowerCap } }, "GPU"));
});
Test("電力ブレーキは電源・給電にも出し、収まった後も5分間残す", () =>
{
    var s = Good(); Eq(Level.Bad, L(s with { Now = s.Now with { GpuReasons = GpuReason.PowerBrake } }, "電源・給電", "電力の供給"));
    LagEvent E(string m) => new(1000, EventKind.GpuThrottle, Level.Bad, m, "b", "s");
    Eq(Level.Bad, L(s with { Recent = [E(Diagnosis.PowerBrakeText + "（疑い）")] }, "電源・給電", "電力の供給")); Eq(Level.Ok, L(s with { Recent = [E("GPU が過熱でクロックを下げました")] }, "電源・給電"));
});
Test("59.94Hz は正常、30Hz は異常、144Hz 対応で 60Hz は注意", () =>
{
    DisplayInfo D(double hz, double max) => new("D", "NVIDIA", 1920, 1080, hz, max, true, false, false);
    Eq(Level.Ok, L(Good() with { Displays = [D(59.94, 60)] }, "映像出力")); Eq(Level.Bad, L(Good() with { Displays = [D(30, 60)] }, "映像出力")); Eq(Level.Warn, L(Good() with { Displays = [D(60, 144)] }, "映像出力"));
});
Test("内蔵 GPU への誤接続", () =>
{
    Eq(Level.Bad, L(Good() with { Displays = [new("D", "Intel(R) UHD Graphics 770", 1920, 1080, 144, 144, true, false, false)] }, "映像出力", "接続先"));
    True(!Diagnosis.IsIntegrated("Intel(R) Arc(TM) B580 Graphics")); True(Diagnosis.IsIntegrated("AMD Radeon(TM) Graphics")); True(!Diagnosis.IsIntegrated("AMD Radeon RX 7800 XT"));
});
Test("DualSense への音声切替は異常", () => Eq(Level.Bad, L(Good() with { Audio = [new("p", "スピーカー (Wireless Controller)", true, true)] }, "オーディオ", "出力")));
Test("過去の起動の異常は参考、今回の起動の異常は異常", () =>
{
    FaultHistory H(bool cur) => new([new(DateTime.Now, "GPUドライバー停止", "", cur)], DateTime.Now.AddDays(-30), true);
    Eq(Level.Info, L(Good() with { Faults = H(false) }, "過去の異常")); Eq(Level.Bad, L(Good() with { Faults = H(true) }, "過去の異常"));
});
Test("訂正済みのハードウェアエラーは参考、大量なら注意。重大なエラーは隠さない", () =>
{
    PastFault W(bool corrected, bool cur = true) => new(DateTime.Now, "ハードウェアエラー", "PCI Express（WHEA イベント 17）", cur, corrected);
    Level F(params PastFault[] f) => L(Good() with { Faults = new(f, DateTime.Now.AddDays(-30), true) }, "過去の異常");
    Eq(Level.Info, F(W(true))); Eq(Level.Info, F([.. Enumerable.Repeat(W(true), 99)])); Eq(Level.Warn, F([.. Enumerable.Repeat(W(true), 100)])); Eq(Level.Info, F([.. Enumerable.Repeat(W(true, false), 500)]));
    Eq(Level.Bad, F(W(false))); Eq(Level.Bad, F([W(false), .. Enumerable.Repeat(W(true), 100)]));
});
Test("起動中に起きた異常を先頭に加え、訂正済みだけに上限をかける", () =>
{
    var t = DateTime.Now; PastFault F(int sec, bool c) => new(t.AddSeconds(sec), "k", "m", true, c);
    var h = new FaultHistory([F(-10, false), .. Enumerable.Range(0, EventLogProvider.MaxCorrected).Select(i => F(-20 - i, true))], t.AddDays(-30), true).With([F(-2, true), F(-1, false)]);
    Eq(EventLogProvider.MaxCorrected, h.Items.Count(f => f.Corrected)); Eq(2, h.Items.Count(f => !f.Corrected)); Eq(t.AddSeconds(-1), h.Items[0].LocalTime); Eq(t.AddSeconds(-2), h.Items[1].LocalTime);
});
Test("古い記録がなければ「異常なし」と言わない", () => Eq("記録なし", Diagnosis.Evaluate(Good() with { Faults = new([], DateTime.Now.AddMinutes(-5), true) }, profile).Single(r => r.Category == "過去の異常").Value));
Test("有線 100Mbps は注意、未接続は参考", () => { Eq(Level.Warn, L(Good() with { Network = new(true, false, 100, false) }, "ネットワーク")); Eq(Level.Info, L(Good() with { Network = NetworkState.None }, "ネットワーク")); });

Test("原因候補は前後30秒の範囲だけ見る", () =>
{
    LagEvent E(long at, string m) => new(at, EventKind.ProcessSpike, Level.Warn, m, "b", "s");
    var c = CauseFinder.Find([Sample.Empty(100_000)], [E(95_000, "近い"), E(10_000, "遠い")], 100_000, profile); True(c.Any(x => x.Contains("近い"))); True(!c.Any(x => x.Contains("遠い")));
    True(CauseFinder.Find([], [], 0, profile)[0].Contains("見当たりません"));
});
Test("全台比較は多数派と違う台を出し、同じ台は最新だけ使う", () =>
{
    StationReport R(string st, string key, string drv, int day) => new(st, key, new DateTime(2026, 1, day), "p", Level.Ok, new() { ["GPUドライバー"] = drv, ["CPU"] = "同じ" }, []);
    var rows = Fleet.Compare([R("1", "a", "551", 1), R("2", "b", "551", 1), R("3", "c", "537", 1)]); Eq(1, rows.Count); Eq("551", rows[0].Majority); Eq("537", rows[0].Outliers["3"]);
    Eq("（ばらばら）", Fleet.Compare([R("1", "a", "1", 1), R("2", "b", "2", 1)])[0].Majority);
    var d = Temp(); Json.Save(Path.Combine(d, "check-1.json"), R("1", "a", "old", 1)); Json.Save(Path.Combine(d, "check-2.json"), R("1", "a", "new", 2)); File.WriteAllText(Path.Combine(d, "check-3.json"), "{broken");
    var l = Fleet.Load(d); Eq(1, l.Count); Eq("new", l[0].Config["GPUドライバー"]);
});
Test("後片付けは自分のファイルだけを消す", () =>
{
    var d = Temp(); var m = Path.Combine(d, "0123456789"); Directory.CreateDirectory(m); var usb = Temp(); var c = Temp();
    File.WriteAllText(Path.Combine(m, "session-1.jsonl"), "a"); File.WriteAllText(Path.Combine(m, "memo.txt"), "大事"); File.WriteAllText(Path.Combine(c, "canary.json"), "{}");
    var (ok, _) = Cleanup.CopyLogs(d, usb); True(ok); True(File.Exists(Path.Combine(usb, "0123456789", "session-1.jsonl")));
    Cleanup.DeleteLocal(d, c); True(!File.Exists(Path.Combine(m, "session-1.jsonl"))); True(File.Exists(Path.Combine(m, "memo.txt"))); True(!Directory.Exists(c));
    var (bad, _) = Cleanup.CopyLogs(usb, Path.Combine(m, "memo.txt")); True(!bad, "コピーできない先では失敗するはず");
});
Test("保存先を変えても「元に戻す」の記録を引き継ぐ", () =>
{
    var a = Temp(); var b = Temp(); var local = Temp(); Json.Save(Path.Combine(a, "undo.json"), new UndoRecord { Profile = "x" });
    True(new SettingsApplier(a, local).MoveTo(b).HasUndo); True(!new SettingsApplier(a, local).HasUndo);
});
Test("前回の突然の終了は、Windows の記録と途切れた記録の両方があるときだけ知らせる", () =>
{
    var d = Temp(); var at = new DateTimeOffset(2026, 12, 26, 6, 6, 15, TimeSpan.Zero); var boot = BootInfo.FromEvent(new DateTime(2026, 12, 26, 6, 8, 59, DateTimeKind.Utc), 0);
    using (var s = new SessionStore(d, "old", "s1", "1", "t")) { s.AddSample(Sample.Empty(at.ToUnixTimeMilliseconds()) with { GpuTemp = 63, GpuPower = 131 }, "old"); s.FlushNow(); }
    var clean = SessionStore.LoadPast(d); Eq(63f, clean[0].Last!.GpuTemp); Eq(at.LocalDateTime, clean[0].Last!.LocalTime);
    var cut = clean.Select(p => p with { CleanExit = false }).ToList(); PastFault F(ulong code = 0, ulong button = 0, int min = 1) => EventLogProvider.Unexpected(boot.StartedUtc.AddMinutes(min).ToLocalTime(), code, button);
    True(SuddenStop.Find(clean, boot, [F()]) is null, "正常終了"); True(SuddenStop.Find(cut, boot, []) is null, "Windows の記録なし"); True(SuddenStop.Find(cut, boot, [F(min: -600)]) is null, "もっと前の再起動");
    True(SuddenStop.Find([cut[0] with { BootId = boot.BootId }], boot, [F()]) is null, "同じ起動"); Eq(StopCause.Unknown, SuddenStop.Find([cut[0] with { BootId = boot.BootId }, cut[0]], boot, [F()])!.Cause);
    CheckResult[] R(PastFault f) => [.. Diagnosis.Evaluate(Good() with { Sudden = SuddenStop.Find(cut, boot, [f]) }, profile).Where(r => r.Item == "前回の終了")];
    var w = R(F()).Single(); Eq("電源・給電", w.Category); Eq(Level.Warn, w.Level); True(w.Advice.Contains("コンセント") && w.Advice.EndsWith("63℃ / 131W"), w.Advice);
    Eq("過去の異常", R(F(code: 0x116)).Single().Category); Eq(0, R(F(button: 1)).Length);
});
Test("同じポートで切断と再接続が続いたら知らせ、対戦者の交代では知らせない", () =>
{
    ControllerInfo C(int pid, string port, string mode = "PS5") => new("pad", 1, pid, "USB", mode, false, port + pid + mode, port);
    int Run(int times, int goneMs, Func<int, ControllerInfo[]> pad, int gapMs = 60_000)
    {
        var w = new PortWatch(); long t = 0; int n = 0;
        for (int i = 0; i < times; i++) { n += w.Step(t += gapMs, pad(i), []).Count; n += w.Step(t += goneMs, [], pad(i + 1)).Count; }
        return n;
    }
    Eq(0, Run(2, 5000, _ => [C(1, "3")])); Eq(1, Run(3, 5000, _ => [C(1, "3")])); Eq(1, Run(3, 5000, _ => [C(1, "3"), C(1, "3", "Keyboard")]));
    Eq(0, Run(8, 20_000, _ => [C(1, "3")])); Eq(0, Run(8, 5000, i => [C(i, "3")])); Eq(0, Run(8, 5000, _ => [C(1, "3")], 6 * 60_000)); Eq(0, Run(8, 5000, _ => [C(1, "")]));
});
Test("コントローラーのモードと接続方式", () =>
{
    Eq("XInput", ControllerProvider.ModeOf(@"\\?\HID#VID_045E&PID_028E&IG_00#7", 0x045E, 0x028E)); Eq("PS5", ControllerProvider.ModeOf(@"\\?\HID#VID_054C&PID_0CE6&MI_03", 0x054C, 0x0CE6));
    Eq("Bluetooth", ControllerProvider.ConnectionOf(@"\\?\HID#{00001124-0000-1000-8000-00805f9b34fb}_VID&0002054c_PID&0ce6")); Eq("USB", ControllerProvider.ConnectionOf(@"\\?\HID#VID_054C&PID_0CE6&MI_03"));
    Eq("3（1400）", ControllerProvider.PortLabel("PCIROOT(0)#PCI(1400)#USBROOT(0)#USB(3)#USBMI(3)")); Eq("3-2（0801.0003）", ControllerProvider.PortLabel("PCIROOT(0)#PCI(0801)#PCI(0003)#USBROOT(0)#USB(3)#USB(2)")); Eq("", ControllerProvider.PortLabel("PCIROOT(0)#PCI(1400)"));
});
Test("フレーム間隔とカクつきの集計", () =>
{
    long t = new DateTime(2026, 1, 1).ToFileTime(); FrameTimeProvider.SetTarget(77, 20); var sp = new List<FrameSpike>(); FrameTimeProvider.Take(sp);
    for (int i = 0; i < 10; i++) FrameTimeProvider.Record(77, t += 166_667); FrameTimeProvider.Record(77, t += 400_000); FrameTimeProvider.Record(77, t += 50_000_000); FrameTimeProvider.Record(88, t);
    var r = FrameTimeProvider.Take(sp); Eq(10, r.Frames); Eq(5000f, r.MaxMs); Eq(2, sp.Count); True(Math.Abs(r.Fps - 52.6f) < 0.2f, $"fps {r.Fps}"); FrameTimeProvider.Record(77, t += 200_000_000); // 20秒の停止は数えない
     Eq(0, FrameTimeProvider.Take(sp).Frames);
});
Test("受信の途切れは対戦中だけ数え、ゲーム以外を無視する", () =>
{
    byte[] P(int pid, byte peer = 1) { var b = new byte[28]; BitConverter.TryWriteBytes(b, pid); b[4] = 100; b[8] = peer; return b; }
    long t = new DateTime(2026, 1, 1).ToFileTime(); var g = new List<FlowGap>(); FlowProvider.SetTarget(0, 100); FlowProvider.SetTarget(77, 100); FlowStats r = default;
    FlowProvider.Record(43, P(77), t); FlowProvider.Record(43, P(77), t += 2_000_000); FlowProvider.Take(g); Eq(0, g.Count);
    for (int s = 0; s < 5; s++) { for (int i = 0; i < 60; i++) FlowProvider.Record(43, P(77), t += 166_667); r = FlowProvider.Take(g); }
    True(r.Active); Eq(60, r.Packets); Eq(0, g.Count);
    FlowProvider.Record(43, P(77), t += 2_500_000); FlowProvider.Record(43, P(88), t); FlowProvider.Record(42, P(77), t); r = FlowProvider.Take(g); Eq(1, g.Count); Eq(250f, g[0].Ms); Eq(1, r.Packets);
    for (int i = 0; i < 5; i++) r = FlowProvider.Take(g); True(!r.Active, "対戦の終了");
    FlowProvider.BeginBytes(); FlowProvider.Record(11, P(88), t); FlowProvider.Record(11, P(77), t); Eq((88, 100L), FlowProvider.EndBytes()); FlowProvider.Record(43, new byte[5], t);
});
Test("間隔が不規則な通信や、対戦後のまばらな通信を、途切れと言い続けない", () =>
{
    byte[] p = new byte[28]; BitConverter.TryWriteBytes(p, 78); long t = new DateTime(2026, 1, 1).ToFileTime(); var g = new List<FlowGap>(); FlowProvider.SetTarget(78, 100); int gaps = 0; FlowStats r = default;
    void Sec(int packets, int gapMs) { for (int i = 1; i < packets; i++) FlowProvider.Record(43, p, t += (1000 - gapMs) * 10_000L / packets); FlowProvider.Record(43, p, t += gapMs * 10_000L); r = FlowProvider.Take(g); gaps += g.Count; }
    for (int i = 0; i < 60; i++) Sec(25, 200); Eq(0, gaps); True(!r.Active, "不規則な通信");
    for (int i = 0; i < 6; i++) Sec(60, 16); True(r.Active);
    for (int i = 0; i < 30; i++) { Sec(60, 16); Sec(60, 16); Sec(60, 150); } Eq(30, gaps); True(r.Active, "3秒に1回の途切れは数え続ける");
    for (int i = 0; i < 60; i++) Sec(3, 400); True(gaps < 60, $"対戦後 {gaps}"); True(!r.Active, "対戦後");
    FlowProvider.SetTarget(0, 100);
});
Test("ping の集計: 1回の損失では騒がず、無応答の機器を異常にしない", () =>
{
    float N = float.NaN; var one = PingStats.From([.. Enumerable.Repeat(10f, 30), N]); True(!one.LossBad(1)); Eq(10f, one.AvgMs);
    True(PingStats.From([.. Enumerable.Repeat(10f, 30), N, N]).LossBad(1)); True(!PingStats.From(Enumerable.Repeat(N, 60).ToList()).LossBad(1)); Eq(10f, PingStats.From([10, 20, 10, 20]).JitterMs);
    Eq(Level.Info, L(Good() with { Gateway = PingStats.From(Enumerable.Repeat(N, 60).ToList()) }, "ネットワーク")); Eq(Level.Warn, L(Good() with { Gateway = PingStats.From(Enumerable.Repeat(40f, 60).ToList()) }, "ネットワーク"));
});
Test("通信エラーと破棄は、有線で直近1分のうち何秒起きたかで知らせる", () =>
{
    // (秒, エラー, 破棄) を順に渡し、最初に知らせた秒を返す
    (int err, int dis) Run(bool wired, params (int sec, long e, long d)[] x)
    {
        var w = new NetErrorWatch(); int err = -1, dis = -1; var at = x.ToDictionary(v => v.sec);
        for (int i = 0; i < 200; i++) { at.TryGetValue(i, out var v); var (a, b) = w.Step(i * 1000L, wired, v.e, v.d); if (a is not null && err < 0) err = i; if (b is not null && dis < 0) dis = i; }
        return (err, dis);
    }
    Eq((-1, -1), Run(true, (10, 0, 246)));                                             // 一瞬の破棄では知らせない
    Eq((50, -1), Run(true, (10, 1, 0), (30, 2, 0), (50, 1, 0)));                       // 途切れ途切れのエラーは拾う
    Eq((-1, -1), Run(true, (10, 1, 0), (50, 1, 0), (90, 1, 0), (130, 1, 0)));          // 1分に収まらなければ知らせない
    Eq((-1, 50), Run(true, (10, 0, 10), (20, 0, 10), (30, 0, 10), (40, 0, 10), (50, 0, 10)));
    Eq((-1, -1), Run(true, (10, 0, 9), (20, 0, 9), (30, 0, 9), (40, 0, 9), (50, 0, 9)));
    Eq((-1, -1), Run(false, (10, 50, 50), (11, 50, 50), (12, 50, 50), (13, 50, 50), (14, 50, 50)));
    var n = new NetErrorWatch(); n.Step(0, true, 1, 0); n.Step(1000, true, 1, 0); n.Step(2000, false, 0, 0); True(n.Step(3000, true, 1, 0).Errors is null); // 抜き差しで数え直す
    n.Step(4000, true, 1, 0); True(n.Step(5000, true, 4, 0).Errors!.Contains("3秒、計6件"));
});
Test("原因の場所を手前から絞り込む", () =>
{
    Sample S(float gw = 2, float ext = 20, float gap = 0) => Sample.Empty(0) with { GatewayMs = gw, ExternalMs = ext, UdpGapMs = gap };
    LagPlace P(params Sample[] s) => NetLocator.Locate(s, profile).place;
    Eq(LagPlace.None, P(S(), S())); Eq(LagPlace.Pc, P(S(gw: 80) with { Spikes = 1, FrameMaxMs = 120 })); Eq(LagPlace.Lan, P(S(gw: 80, ext: 200), S())); Eq(LagPlace.Line, P(S(), S(ext: 250), S()));
    Eq(LagPlace.Peer, P(S(gap: 300), S())); Eq(LagPlace.Unknown, P(S(ext: float.NaN, gap: 300))); Eq(LagPlace.None, P(Sample.Empty(0)));
});
Test("Passive では ping を一切送らない。宛先の形式を確かめる", () =>
{
    using var p = new PingProvider(); p.Configure(false, System.Net.IPAddress.Loopback, "127.0.0.1"); Thread.Sleep(1300); Eq(0, p.SentCount); True(!p.ExternalSet);
    p.Configure(true, System.Net.IPAddress.Loopback, ""); Thread.Sleep(2300); True(p.SentCount > 0); True(p.Gateway.Replied); Eq(0, p.External.Count);
    True(PingProvider.IsValidTarget("www.example.jp")); True(PingProvider.IsValidTarget("")); True(!PingProvider.IsValidTarget("https://example.jp/a")); True(!PingProvider.IsValidTarget("a b"));
});
Test("fps は届いた数ではなく描画の間隔から求める", () =>
{
    long t = new DateTime(2026, 1, 2).ToFileTime(); FrameTimeProvider.SetTarget(66, 20); var sp = new List<FrameSpike>(); FrameTimeProvider.Take(sp);
    foreach (int n in new[] { 36, 200, 90 }) { for (int i = 0; i < n; i++) FrameTimeProvider.Record(66, t += 83_333); True(Math.Abs(FrameTimeProvider.Take(sp).Fps - 120) < 0.5); }
});
Test("読み込み中のカクつきは1行の参考にまとめ、プレイ中は最初とまとめだけ残す", () =>
{
    var f = new SpikeFolder(42); var o = new List<SpikeFolder.Output>(); long t0 = 1_800_000_000_000;
    void Run(int from, int to, Func<int, double> spike, Func<int, bool>? load = null) { for (int i = from; i < to; i++) o.AddRange(f.Step(t0 + i * 1000, true, load?.Invoke(i) ?? false, spike(i) is > 0 and var ms ? [(t0 + i * 1000 - 200, ms)] : [])); }
    Run(0, 100, i => i is >= 2 and < 14 ? 100 : 0); Eq(1, o.Count); Eq(Level.Info, o[0].Level); True(o[0].Message.Contains("計12回")); // 起動直後
    o.Clear(); Run(100, 200, i => i is >= 110 and < 120 ? (i == 115 ? 80 : 60) : 0); Eq(4, o.Count); Eq(Level.Bad, o[0].Level); Eq(Level.Bad, o[1].Level); True(o[1].Message.Contains("3回")); Eq(Level.Warn, o[2].Level); True(o[2].Message.Contains("計10回")); True(o[3].FindCause); Eq(t0 + 115_000 - 200, o[3].At); // プレイ中。原因は一番ひどい時刻で調べる
    o.Clear(); Run(200, 300, i => i == 250 ? 25 : 0); Eq(1, o.Count); Eq(Level.Warn, o[0].Level); // 単発
    o.Clear(); Run(300, 400, i => i is >= 310 and < 320 ? 200 : 0, i => i is >= 312 and < 318); Eq(1, o.Count); Eq(Level.Info, o[0].Level); // ローディング（負荷の計測が遅れて始まる）
    o.Clear(); Run(400, 460, i => 50); True(o.Count(x => !x.FindCause) == 2 && o[0].Level == Level.Bad && o[1].Level == Level.Bad, "続く低フレームは読み込み扱いにしない"); o = f.Finish(); Eq(1, o.Count(x => !x.FindCause)); Eq(0, f.Finish().Count);
    o.Clear(); f = new(42); Run(0, 600, i => i == 400 ? 60 : 0, _ => true); True(o.Count == 2 && o[1].FindCause && o[0].Level == Level.Bad, "負荷が高いままのPCでも、対戦中のカクつきを見逃さない");
    True(SpikeFolder.LooksLoading(60, 0, 20)); True(!SpikeFolder.LooksLoading(60, 0, 90)); True(!SpikeFolder.LooksLoading(20, 5, 20)); True(SpikeFolder.LooksLoading(5, 200, 90));
});
Test("2コマ以上の抜けは1回でも、それより小さいものは1分に3回続いたら異常にする", () =>
{
    int Bad(Func<int, double> ms, Func<int, bool>? scene = null, int until = 700)
    {
        var f = new SpikeFolder(new Profile().PerformanceThresholds.FrameTimeCritMs); long t0 = 1_800_000_000_000; int n = 0;
        for (int i = 0; i < until; i++) n += f.Step(t0 + i * 1000, true, false, ms(i) is > 0 and var x ? [(t0 + i * 1000 - 200, x)] : [], scene?.Invoke(i) ?? false).Count(o => o.Level == Level.Bad);
        return n;
    }
    Eq(1, Bad(i => i == 100 ? 60 : 0)); Eq(1, Bad(i => i == 100 ? 50 : 0)); Eq(0, Bad(i => i == 100 ? 60 : 0, i => i == 101)); Eq(1, Bad(i => i is 100 ? 30 : i is 105 or 108 ? 60 : 0)); // 一続きなら最初の1回だけ
    Eq(0, Bad(i => i is 100 or 130 ? 45 : 0)); Eq(1, Bad(i => i is 100 or 125 or 150 ? 45 : 0)); Eq(0, Bad(i => i is 100 or 135 or 170 or 205 ? 45 : 0));
    Eq(0, Bad(i => i is >= 100 and < 160 ? 33.4 : 0)); Eq(0, Bad(i => i is 100 or 125 or 150 ? 90 : 0, i => i is 99 or 125 or 152)); // 60fps の1コマ抜け／場面の切り替わり
    Eq(2, Bad(i => i is >= 100 and < 500 ? 45 : 0)); Eq(3, Bad(i => i is >= 100 and < 500 ? 50 : 0)); // 続く間は5分に1回
});
Test("赤いカクつきが長く続いたら、収まる前にも原因を調べる。増えていなければ二度は調べない", () =>
{
    var f = new SpikeFolder(42); var o = new List<SpikeFolder.Output>(); long t0 = 1_800_000_000_000;
    for (int i = 0; i < 300; i++) o.AddRange(f.Step(t0 + i * 1000, true, false, i is >= 40 and < 240 ? [(t0 + i * 1000, i == 60 ? 90 : 50)] : []));
    Eq(2, o.Count(x => x.FindCause)); var c = o.FindIndex(x => x.FindCause); Eq(t0 + 60_000, o[c].At); True(c < o.FindIndex(x => x.Message.StartsWith("続いた"))); Eq(2, o.Count(x => x.Level == Level.Bad));
    var last = o.Last(x => x.FindCause); Eq(t0 + 60_000, last.CauseTimes![0]); Eq(60, last.CauseTimes.Length); True(last.Message.Contains("〜") && last.Message.Contains("最大 90.0ms"), last.Message);
    o.Clear(); f = new(42); for (int i = 0; i < 90; i++) o.AddRange(f.Step(t0 + i * 1000, true, false, i == 40 ? [(t0 + 40_000, 50)] : i is > 40 and < 48 ? [(t0 + i * 1000, 28)] : []));
    Eq(1, o.Count(x => x.FindCause)); Eq(1, o.Single(x => x.FindCause).CauseTimes!.Length); // 黄色は調べない
});
Test("カクつきの原因候補: 直前直後だけを見て、ゲーム自身と通信は除く", () =>
{
    long t = 1_800_000_000_000; Sample N(int sec) { var x = Sample.Empty(t + sec * 1000); x.GameCpu = 20; x.TopProcess = "Game.exe"; x.TopProcessCpu = 20; return x; }
    var s = Enumerable.Range(-40, 45).Select(N).ToList(); LagEvent E(int sec, EventKind k, string m) => new(t + sec * 1000, k, Level.Warn, m, "", "");
    string C(List<Sample> x, params LagEvent[] e) => string.Join(" / ", CauseFinder.ForSpike(x, e, t, "Game"));
    PastFault H(int sec) => new(DateTimeOffset.FromUnixTimeMilliseconds(t + sec * 1000).LocalDateTime, "ハードウェアエラー", "PCI Express（WHEA イベント 17）", true, true);
    var hw = CauseFinder.ForSpike(s, [], t, "Game", [H(-1), H(-2), H(-20)]); Eq(1, hw.Count); Eq("ハードウェアエラーの訂正が2件ありました: PCI Express（WHEA イベント 17）", hw[0]);
    True(CauseFinder.Find(s, [], t, profile, faults: [H(-20)]).Any(x => x.Contains("訂正が1件")));
    True(C(s).StartsWith("PC 側に目立った負荷はありません")); True(C([]).StartsWith("PC 側に"));
    True(C(s, E(-20, EventKind.ProcessSpike, "遠い"), E(-1, EventKind.Receive, "通信"), E(-1, EventKind.ProcessSpike, "Game.exe が CPU を 21% 使用")).StartsWith("PC 側に")); Eq("Windows Update が CPU を 34% 使用", C(s, E(-2, EventKind.ProcessSpike, "Windows Update が CPU を 34% 使用")));
    var y = s.ToList(); var z = y[39]; z.GameCpu = 45; z.GameReadMBps = 80; y[39] = z; string both = C(y); True(both.Contains("80MB/秒") && both.Contains("20% → 45%"), both);
    y = s.ToList(); z = y[39]; z.TopProcess = "MsMpEng.exe"; z.TopProcessCpu = 15; y[39] = z; True(C(y).Contains("Windows Defender"));
    // 続いたカクつき: まとめて、何か所に当てはまるかを付ける
    y = s.ToList(); z = y[39]; z.GameReadMBps = 80; y[39] = z; z = y[20]; z.GameReadMBps = 25; y[20] = z; string[] M(params int[] sec) => [.. CauseFinder.ForSpikes(y, [], sec.Select(x => t + x * 1000L).ToArray(), "Game")];
    var m = M(0, -20, -10); Eq(2, m.Length); True(m[0].Contains("80MB/秒") && m[0].EndsWith("［3か所中2か所］"), m[0]); Eq("残り1か所は、PC 側に目立った負荷はありません", m[1]);
    Eq(1, M(-10, -12).Length); True(M(-10, -12)[0].StartsWith("PC 側に")); True(!M(0)[0].Contains("か所"));
});
Test("音声の自動復帰: 5秒待って戻し、繰り返したら止める", () =>
{
    var p = new Profile(); var k = new AudioKeeper(); long t = 0;
    AudioDevice[] D(string cur, bool target = true) => [.. new[] { new AudioDevice("mon", "モニター", true, cur == "mon"), new AudioDevice("pad", "スピーカー (Wireless Controller)", true, cur == "pad"), new AudioDevice("usb", "USB", true, cur == "usb") }.Where(d => target || d.Id != "mon")];
    KeeperAction S(string cur, int sec, bool target = true) { var a = KeeperAction.None; for (int i = 0; i < sec; i++) { t += 1000; var x = k.Step(t, D(cur, target), p).action; if (x != KeeperAction.None) a = x; } return a; }
    p.Audio.PreferredOutputDeviceMatch = "モニター"; Eq(KeeperAction.None, S("pad", 20)); // 初期設定はオフ
    p.Audio.AutoReturnOutput = true; Eq(KeeperAction.None, S("mon", 3)); Eq(KeeperAction.None, S("pad", 5)); Eq(KeeperAction.Return, S("pad", 1)); S("mon", 2);
    Eq(KeeperAction.Return, S("pad", 6)); S("mon", 1); Eq(KeeperAction.GiveUp, S("pad", 6)); Eq(KeeperAction.None, S("pad", 100)); True(k.Stopped);
    S("mon", 1); True(!k.Stopped, "手で戻せば再開"); Eq(KeeperAction.Return, S("usb", 6)); S("mon", 70);
    Eq(KeeperAction.None, S("pad", 30, false)); Eq(KeeperAction.Return, S("pad", 6)); // 戻す先が抜けている間は待ち、つながったら戻す
    p.Audio.PreferredOutputDeviceMatch = "Wireless"; True(AudioKeeper.FindTarget(D("mon"), p) is null, "コントローラーは戻す先にしない");
    var w = p.WithAudio(new(false, "USB")); True(!w.Audio.AutoReturnOutput); Eq("USB", w.Audio.PreferredOutputDeviceMatch); True(p.Audio.AutoReturnOutput, "元は変えない");
});
Test("確認済みは、再発・悪化・新しい発生で外れる", () =>
{
    CheckResult R(Level l, long at = 0, string c = "オーディオ") => new(c, "出力", l, "v", EventAt: at);
    var b = new AckBook(); b.Add(R(Level.Ok), 1000); True(!b.Any, "正常は対象外");
    b.Add(R(Level.Warn, 900), 1000); b.Update([R(Level.Warn, 900)], 2000); True(b.Has(R(Level.Warn)), "続いている間は確認済みのまま"); True(!b.Has(R(Level.Ok)));
    b.Update([R(Level.Warn, 1500)], 3000); True(!b.Any, "確認後の新しい発生");
    b.Add(R(Level.Warn), 1000); b.Update([R(Level.Bad)], 2000); True(!b.Any, "悪化");
    b.Add(R(Level.Bad), 1000); b.Update([R(Level.Ok)], 2000); b.Update([R(Level.Bad)], 3000); True(!b.Any, "直ってから再発");
    b.Add(R(Level.Warn, 0, "GPU"), 1000); b.Update([R(Level.Ok, 0, "GPU")], 5000); True(b.Any, "境目の行き来では外さない"); b.Update([], 62_000); True(!b.Any);
});
Test("省電力だけの修復と、適用後に戻ったかの判定", () =>
{
    Eq(Fix.PowerSaving, Diagnosis.Evaluate(Good() with { Power = sw with { UsbSuspendOff = false } }, profile).Single(r => r.Item == "USB・PCIe 省電力").FixId);
    var d = Temp(); var a = new SettingsApplier(d, Temp()); var p = new Profile(); var hi = sw with { PlanId = PowerProvider.HighPerformance, AvailablePlans = [PowerProvider.Balanced, PowerProvider.HighPerformance] };
    Json.Save(Path.Combine(d, "undo.json"), new UndoRecord { Profile = Profile.Name, PowerValues = [new(hi.PlanId, PowerProvider.UsbGroup, PowerProvider.UsbSuspend, 1, 1)] });
    True(!a.IsReverted(hi), "プランを変えていなければ、指定と違っても戻ったとは言わない"); True(a.IsReverted(hi with { UsbSuspendOff = false })); True(!a.IsReverted(hi with { PcieAspmOff = false }));
});
Test("元に戻す記録は、別のフォルダから起動しても、本体が復元されても使える", () =>
{
    var local = Temp(); var oldDir = Temp(); var newDir = Temp(); var u = new UndoRecord { Profile = "x", GameModeChanged = false };
    Json.Save(Path.Combine(local, "undo.json"), u); Json.Save(Path.Combine(oldDir, "undo.json"), u);
    True(new SettingsApplier(newDir, local).HasUndo, "新しい版のフォルダから"); new SettingsApplier(newDir, local).Undo(); True(!new SettingsApplier(newDir, local).HasUndo, "戻したら消える");
    True(new SettingsApplier(oldDir, Temp()).HasUndo, "本体側が消えても保存先から");
    var missingDir = Path.Combine(Temp(), "unplugged-usb");
    var local2 = Temp(); Json.Save(Path.Combine(local2, "undo.json"), u);
    new SettingsApplier(missingDir, local2).Undo(); True(!new SettingsApplier(missingDir, local2).HasUndo, "USB 抜き中でも落ちずに本体側を消せる");
});
Test("エラーの記録は同じものを1回だけ書き、後片付けで消える", () =>
{
    var d = Temp(); Exception Make() { try { throw new InvalidOperationException("試験"); } catch (Exception e) { return e; } }
    string? first = null; for (int i = 0; i < 3; i++) first ??= CrashLog.Write(d, "計測", Make());
    True(first is not null && File.ReadAllText(first).Contains("試験")); Eq(1, Directory.GetFiles(d).Length); True(Cleanup.OwnFiles(d).Contains(first!));
});
Test("別のユーザーで昇格しているときは、ゲームモードを判定しない", () => { Eq(Level.Warn, L(Good() with { GameMode = false }, "設定・記録", "ゲームモード")); Eq(Level.Info, L(Good() with { GameMode = false, SameUser = false }, "設定・記録", "ゲームモード")); });
Test("押されたキーを表記に変える。普段使う組み合わせは受け付けない", () =>
{
    foreach (var (k, want) in new (Keys, string?)[] { (Keys.Control | Keys.Shift | Keys.K, "Ctrl+Shift+K"), (Keys.Control | Keys.Alt | Keys.D1, "Ctrl+Alt+1"), (Keys.Shift | Keys.F9, "Shift+F9"),
        (Keys.Control | Keys.C, null), (Keys.L, null), (Keys.F5, null), (Keys.Alt | Keys.F4, null), (Keys.Control | Keys.F12, null), (Keys.Control | Keys.Shift | Keys.Tab, null) })
    { Eq(want, Hotkey.FromKeys(k)); if (want is not null) True(Hotkey.TryParse(want, out _, out _), want); }
});
Test("ホットキーの読み取り", () => { True(Hotkey.TryParse("Ctrl+Shift+L", out uint m, out uint k)); Eq(6u, m); Eq(76u, k); True(!Hotkey.TryParse("L", out _, out _)); True(!Hotkey.TryParse("Ctrl+F12", out _, out _)); });
Test("選んだ fps の基準とネットワークが、共通の設定に重なる", () =>
{
    var d = new AppSettings().ToProfile(); Eq(0.0, d.PerformanceThresholds.TargetFps); Eq(NetworkMode.Active, d.Network.Mode); True(d.Network.WarnOnWifi); Eq("", d.Network.ExternalPingTarget); Eq(PowerPlan.HighPerformance, d.Power.TargetPlan);
    var p = new AppSettings { TargetFps = 60, Network = NetworkMode.Passive, PingTarget = "x.jp" }.ToProfile(); True(!p.Network.WarnOnWifi); Eq("fps の基準: 60fps / ネットワーク監視: パッシブ監視（ping なし）", p.Summary); Eq(PowerPlan.Balanced, new AppSettings { PowerPlan = PowerPlan.Balanced }.ToProfile().Power.TargetPlan);
    var f = Path.Combine(Temp(), "s.json"); File.WriteAllText(f, "{\"profile\":\"SF6 オフライン大会 標準\",\"stations\":{\"a\":\"12\"}}"); var old = Json.Load<AppSettings>(f)!; Eq("12", old.Stations["a"]); Eq(NetworkMode.Active, old.Network); // 0.5.0 の設定
    DisplayInfo[] m = [new("s", "g", 1920, 1080, 60, 60, false, false, false), new("m", "g", 2560, 1440, 143.98, 144, true, false, false)];
    Eq(144.0, Diagnosis.TargetFps(d, m)); Eq(60.0, Diagnosis.TargetFps(p, m)); Eq(0.0, Diagnosis.TargetFps(d, []));
});
Test("fps 不足は、GPU か CPU の高負荷が続くときだけ知らせる", () =>
{
    LoadJudge Run(int sec, float fps, float gpu, float cpu, double target = 60, bool loading = false, LoadJudge? j = null) { j ??= new(); for (int i = 0; i < sec; i++) j.Step(Sample.Empty(0) with { Fps = fps, GpuUtil = gpu, Cpu = cpu, Loading = loading }, target, 85); return j; }
    Eq(HighLoad.None, Run(9, 52, 99, 40).Load); var g = Run(10, 52, 99, 40); Eq(HighLoad.Gpu, g.Load); True(g.LowFps);
    Eq(HighLoad.Gpu, Run(3, 60, 99, 40, j: g).Load); Eq(HighLoad.None, Run(3, 60, 99, 40, j: g).Load);
    Eq(HighLoad.Cpu, Run(20, 52, 70, 95).Load); Eq(HighLoad.Gpu | HighLoad.Cpu, Run(20, 52, 99, 95).Load);
    var capped = Run(60, 60, 40, 30, 144); Eq(HighLoad.None, capped.Load); True(capped.LowFps, "60fps 固定のゲームは高負荷ではない");
    Eq(HighLoad.None, Run(60, 59.9f, 99, 95).Load); Eq(HighLoad.None, Run(60, 30, 99, 95, loading: true).Load); Eq(HighLoad.None, Run(60, float.NaN, 99, 95).Load); Eq(HighLoad.None, Run(60, 52, 99, 95, 0).Load); Eq(HighLoad.None, Run(60, 52, float.NaN, 20).Load);
});
Test("高負荷の表示と、健康診断の上側に出す値", () =>
{
    var s = Good() with { TargetFps = 60, LowFps = true, HighLoad = HighLoad.Gpu, GameName = "g" }; s = s with { Now = s.Now with { GpuUtil = 99, Fps = 52 } };
    var r = Diagnosis.Evaluate(s, profile).Single(x => x.Category == "GPU" && x.Item == "負荷"); Eq(Level.Warn, r.Level); True(r.Value.StartsWith("GPU の高負荷状態が続いています。")); Eq(Level.Ok, L(s, "CPU"));
    Eq(Level.Ok, L(s with { HighLoad = HighLoad.None }, "フレームタイム")); Eq(Level.Warn, L(s with { HighLoad = HighLoad.Cpu }, "CPU", "負荷"));
    Eq("99%", Diagnosis.Headline(s, "GPU")); Eq("10%", Diagnosis.Headline(s, "CPU")); Eq("フルHD - 144fps", Diagnosis.Headline(s, "映像出力")); Eq("", Diagnosis.Headline(Good(), "GPU")); Eq("", Diagnosis.Headline(s, "電源・給電"));
    string H(int w, int h) => Diagnosis.Headline(s with { Displays = [new("D", "g", w, h, 59.94, 60, true, false, false)] }, "映像出力"); Eq("2K - 60fps", H(2560, 1440)); Eq("4K - 60fps", H(3840, 2160)); Eq("3440×1440 - 60fps", H(3440, 1440));
});
Test("一括適用は、変更が必要な項目だけを選んでおく", () =>
{
    var now = new DateTime(2026, 12, 23, 0, 0, 0, DateTimeKind.Utc);
    var clean = new WindowsState(false, false, now.AddDays(6), PowerProvider.BestPerformanceMode, false, false, true, Hags: HagsState.On);
    var dirty = new WindowsState(true, true, null, Guid.Empty, true, true, false, true, true, HagsState.Off, new("D", 480, [480, 120, 60]));
    PlanState ok = new(true, true, true, true), off = new(false, false, false, false);
    List<ApplyOption> O(SystemState s, WindowsState w, Func<Guid, PlanState> plan, Profile? p = null) => ApplyOption.List(s, p ?? profile, w, plan, now);
    string Need(List<ApplyOption> o) => string.Join(",", o.Where(x => x.Needed).Select(x => x.Item));
    Eq("", Need(O(Good(), clean, _ => ok))); Eq(18, O(Good(), clean, _ => ok).Count);
    var bad = Good() with { GameMode = false, Audio = [new("p", "スピーカー (Wireless Controller)", true, true)], Power = sw with { AvailablePlans = [PowerProvider.Balanced, PowerProvider.HighPerformance] } };
    Eq("Plan,Mode,Usb,Pcie,Sleep,PowerButton,GameMode,Recording,ShortcutKeys,MouseAccel,Notifications,Suggestions,AutoPlay,WindowedOpt,UpdatePause,Audio,RefreshRate,Hags", Need(O(bad, dirty, _ => off)));
    Eq("Plan,Mode,Usb,Pcie,Sleep,PowerButton,UpdatePause,Audio,RefreshRate,Hags", Need(O(bad with { SameUser = false }, dirty, _ => off))); Eq("", Need(O(Good() with { Elevated = false }, clean with { PausedUntil = null, Hags = HagsState.Off }, _ => ok)));
    Eq("RefreshRate,Hags", string.Join(",", O(bad, dirty, _ => off).Where(x => x.Optional).Select(x => x.Item))); True(O(bad, dirty, _ => off).Where(x => x.Optional).All(x => x.Note.Length > 0));
    foreach (var h in new[] { HagsState.Unsupported, HagsState.Pending, HagsState.On }) Eq("", Need(O(Good(), clean with { Hags = h, Rates = new("D", 60, [60]) }, _ => ok)));
    Eq("UpdatePause", Need(O(Good(), clean with { PausedUntil = now.AddHours(3) }, _ => ok))); // まもなく切れる
    Eq("", Need(O(Good() with { Power = sw }, clean, _ => ok))); // 高パフォーマンスがない PC
    Eq("", Need(O(Good() with { Power = null, GameMode = null }, clean with { ShortcutKeys = null, AcMode = null, MouseAccel = null, WindowedOpt = null }, _ => off)));
    var target = O(Good() with { Power = bad.Power }, clean, g => g == PowerProvider.HighPerformance ? off : ok); Eq("Plan,Usb,Pcie,Sleep,PowerButton", Need(target)); True(target.Single(x => x.Item == ApplyItem.Usb).Current.Contains("切り替え先"));
    var keep = new Profile(); keep.Power.TargetPlan = PowerPlan.KeepCurrent; Eq("Usb,Pcie,Sleep,PowerButton", Need(O(Good() with { Power = bad.Power }, clean, _ => off, keep)));
});
Test("GPU スケジューリングの状態と、選べるリフレッシュレート", () =>
{
    Eq(HagsState.Unsupported, WindowsSettings.HagsStateOf(false, false, 2)); Eq(HagsState.On, WindowsSettings.HagsStateOf(true, true, null)); Eq(HagsState.Pending, WindowsSettings.HagsStateOf(true, false, 2));
    Eq(HagsState.Off, WindowsSettings.HagsStateOf(true, false, null)); Eq(HagsState.Off, WindowsSettings.HagsStateOf(true, true, 1)); // 再起動するとオフになる
    string C(int now, params int[] all) => string.Join(",", DisplayProvider.Selectable(all.ToHashSet(), now));
    Eq("480,120,60", C(480, 59, 60, 119, 120, 480)); Eq("480,120,59", C(59, 59, 60, 119, 120, 480)); Eq("143,60", C(143, 60, 143, 144)); Eq("60", C(60, 59, 60));
});
Test("マウス加速・通知・ウィンドウゲーム最適化の判定と書き換え（試験用のキー）", () =>
{
    True(WindowsSettings.IsMouseAccel([6, 10, 1])); True(!WindowsSettings.IsMouseAccel([0, 0, 0])); True(!WindowsSettings.IsMouseAccel([]));
    True(!WindowsSettings.IsWindowedOptOn(null)); True(!WindowsSettings.IsWindowedOptOn("VRROptimizeEnable=1;")); True(WindowsSettings.IsWindowedOptOn("VRROptimizeEnable=0;SwapEffectUpgradeEnable=1;"));
    True(!WindowsSettings.IsWindowedOptOn("VRROptimizeEnable=0;SwapEffectUpgradeEnable=0;"));
    Eq("VRROptimizeEnable=0;SwapEffectUpgradeEnable=1;", WindowsSettings.WithWindowedOpt("VRROptimizeEnable=0;SwapEffectUpgradeEnable=0;"));
    Eq("SwapEffectUpgradeEnable=1;", WindowsSettings.WithWindowedOpt(null));
    string name = @"Software\LagTechTest-" + Guid.NewGuid().ToString("N")[..8]; using var root = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(name);
    try
    {
        True(WindowsSettings.ReadToastEnabled(root) is null);
        True(WindowsSettings.WriteToastEnabled(0, root)); Eq(0, WindowsSettings.ReadToastEnabled(root)!.Value);
        True(WindowsSettings.WriteToastEnabled(null, root)); True(WindowsSettings.ReadToastEnabled(root) is null, "元の値なしに戻す");
        foreach (var want in new[] { WindowsSettings.AutoPlayOff, WindowsSettings.SuggestionsOff, WindowsSettings.HagsOn })
        {
            var before = WindowsSettings.ReadValues(want, root); True(before.Values.All(v => v is null)); True(WindowsSettings.WriteValues(want, root)); True(WindowsSettings.ReadValues(want, root).All(v => v.Value == want[v.Key]));
            var file = Path.Combine(Temp(), "u.json"); Json.Save(file, new UndoRecord { UserValues = before, Hags = before, Rate = new("D", 480, 120) }); var back = Json.Load<UndoRecord>(file)!;
            True(WindowsSettings.WriteValues(back.UserValues, root) && back.Hags!.Count == want.Count && back.Rate == new RateChange("D", 480, 120)); True(WindowsSettings.ReadValues(want, root).Values.All(v => v is null), "なかった値は消す");
        }
        True(WindowsSettings.ReadDirectXGlobalSettings(root) is null);
        True(WindowsSettings.WriteDirectXGlobalSettings("VRROptimizeEnable=0;SwapEffectUpgradeEnable=1;", root));
        Eq("VRROptimizeEnable=0;SwapEffectUpgradeEnable=1;", WindowsSettings.ReadDirectXGlobalSettings(root));
        True(WindowsSettings.WriteDirectXGlobalSettings(null, root)); True(WindowsSettings.ReadDirectXGlobalSettings(root) is null);
    }
    finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(name); }
});
Test("変更前の値を保存できなければ、何も変更せず記録も残さない", () =>
{
    var local = Temp(); var file = Path.Combine(Temp(), "x"); File.WriteAllText(file, ""); // ファイルの下にはフォルダを作れない
    var a = new SettingsApplier(Path.Combine(file, "sub"), local); var log = a.Apply(profile, ApplyItem.UpdatePause);
    Eq(1, log.Count); True(log[0].StartsWith("失敗: 変更前の値を保存できない")); True(!a.HasUndo);
});
Test("固定キーは、使っていないときだけショートカットを切る", () =>
{
    True(WindowsSettings.IsActive(0x1FE)); Eq(0x1F2u, WindowsSettings.WithoutShortcut(0x1FE)); True(!WindowsSettings.IsActive(0x1FF)); Eq(0x1FFu, WindowsSettings.WithoutShortcut(0x1FF)); Eq(0x1F2u, WindowsSettings.WithoutShortcut(0x1F2));
});
Test("Windows Update と録画の設定を書き、元の状態に戻せる（試験用のキー）", () =>
{
    string name = @"Software\LagTechTest-" + Guid.NewGuid().ToString("N")[..8]; using var root = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(name);
    try
    {
        var before = WindowsSettings.ReadPause(root); Eq(6, before.Count); True(before.Values.All(v => v is null)); True(WindowsSettings.PausedUntil(root) is null);
        var now = new DateTime(2026, 12, 23, 1, 2, 3, DateTimeKind.Utc); var v = WindowsSettings.PauseValues(now, 7); Eq("2026-12-23T01:02:03Z", v["PauseUpdatesStartTime"]); Eq("2026-12-30T01:02:03Z", v["PauseQualityUpdatesEndTime"]);
        True(WindowsSettings.WritePause(v, root)); Eq(now.AddDays(7), WindowsSettings.PausedUntil(root)!.Value);
        var u = Path.Combine(Temp(), "u.json"); Json.Save(u, new UndoRecord { UpdatePause = before, ShortcutFlags = [510, 126, 62], RecordingBefore = 1 }); var back = Json.Load<UndoRecord>(u)!; Eq(126u, back.ShortcutFlags![1]);
        True(WindowsSettings.WritePause(back.UpdatePause!, root)); True(WindowsSettings.ReadPause(root).Values.All(x => x is null), "なかった値は消す");
        True(WindowsSettings.ReadRecording(root) is null); True(WindowsSettings.WriteRecording(1, root)); Eq(1, WindowsSettings.ReadRecording(root)!.Value);
    }
    finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(name); }
});
Test("適用後に別の電源プランを選び直しても、「元に戻った」とは言わない", () =>
{
    var d = Temp(); var a = new SettingsApplier(d, Temp()); Guid[] all = [PowerProvider.Balanced, PowerProvider.HighPerformance];
    Json.Save(Path.Combine(d, "undo.json"), new UndoRecord { Profile = Profile.Name, PlanId = PowerProvider.Balanced, AppliedPlan = PowerProvider.HighPerformance });
    True(!a.IsReverted(sw with { PlanId = PowerProvider.HighPerformance, AvailablePlans = all })); True(a.IsReverted(sw with { AvailablePlans = all }));
});
Test("電源プラン: 究極のパフォーマンスは指定を満たす", () =>
{
    Guid[] all = [PowerProvider.Balanced, PowerProvider.HighPerformance, PowerProvider.Ultimate]; Level P(Guid g, Guid[] a) => L(Good() with { Power = sw with { PlanId = g, AvailablePlans = a } }, "電源・給電", "電源プラン");
    Eq(Level.Warn, P(PowerProvider.Balanced, all)); Eq(Level.Ok, P(PowerProvider.HighPerformance, all)); Eq(Level.Ok, P(PowerProvider.Ultimate, all)); Eq(Level.Info, P(PowerProvider.Balanced, [PowerProvider.Balanced]));
});

// 記録済みのログで、イベントの行数がどう変わるかを見る: --replay session-*.jsonl
if (args is ["--replay", var logFile])
{
    foreach (bool useCpu in new[] { false, true })
    {
        var f = new SpikeFolder(new Profile().PerformanceThresholds.FrameTimeCritMs); var rows = new List<SpikeFolder.Output>(); int before = 0; var past = new List<Sample>(); var events = new List<LagEvent>();
        foreach (var line in File.ReadLines(logFile))
        {
            if (line.Contains("\"kind\":\"FrameSpike\"")) before++;
            var e = System.Text.Json.JsonDocument.Parse(line).RootElement;
            if (line.StartsWith("{\"t\":\"event\"")) events.Add(new(e.GetProperty("at").GetInt64(), Enum.Parse<EventKind>(e.GetProperty("kind").GetString()!), Enum.Parse<Level>(e.GetProperty("level").GetString()!), e.GetProperty("msg").GetString()!, "", ""));
            if (!line.StartsWith("{\"t\":\"s\"")) continue;
            float V(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Number ? v.GetSingle() : float.NaN;
            past.Add(Sample.Empty(e.GetProperty("at").GetInt64()) with { CpuMaxCore = V("core"), Dpc = V("dpc"), Mem = V("mem"), DiskMs = V("disk"), GpuUtil = V("gpu"), GpuReasons = e.GetProperty("rsn").GetUInt32(), GameCpu = V("gcpu"), GameReadMBps = V("grd"), TopProcess = e.GetProperty("top").GetString(), TopProcessCpu = V("topc") });
            if (float.IsNaN(V("fps"))) { rows.AddRange(f.Finish()); continue; }
            // 古い記録にはゲーム単体の CPU がないため、PC 全体の値で代用する
            bool load = SpikeFolder.LooksLoading(e.TryGetProperty("gcpu", out _) ? V("gcpu") : useCpu ? V("cpu") : 0, V("grd"), V("gpu"));
            long at = e.GetProperty("at").GetInt64(); rows.AddRange(f.Step(at, V("fps") > 0, load, V("spk") > 0 ? Enumerable.Repeat((at - 500, (double)V("ft")), (int)V("spk")).ToList() : [], SpikeFolder.LooksScene(V("grd"))));
        }
        rows.AddRange(f.Finish()); Console.WriteLine($"代用={useCpu}: {before}行 → {rows.Count}行（うち参考 {rows.Count(r => r.Level == Level.Info)}）");
        foreach (var r in rows) Console.WriteLine($"  {DateTimeOffset.FromUnixTimeMilliseconds(r.At).LocalDateTime:HH:mm:ss} {r.Level} {r.Message}{(r.FindCause ? string.Join(" / ", CauseFinder.ForSpikes(past, events, r.CauseTimes!, "Client-Win64-Shipping")) : "")}");
    }
}

// 実機の API を確かめる。今と同じ値を書き戻すだけなので、設定は変わらない。
if (args.Contains("--system"))
{
    Test("電源設定の読み書き（同じ値）", () =>
    {
        var plan = PowerProvider.GetActivePlan();
        foreach (var (g, s) in new[] { (PowerProvider.UsbGroup, PowerProvider.UsbSuspend), (PowerProvider.PcieGroup, PowerProvider.PcieAspm), (PowerProvider.ButtonGroup, PowerProvider.PowerButton) })
        {
            uint ac = PowerProvider.ReadAc(plan, g, s)!.Value, dc = PowerProvider.ReadDc(plan, g, s)!.Value;
            True(PowerProvider.Write(plan, g, s, ac, dc), "書き込み失敗"); Eq(ac, PowerProvider.ReadAc(plan, g, s)!.Value); Eq(dc, PowerProvider.ReadDc(plan, g, s)!.Value);
        }
        var mode = PowerProvider.ReadUserMode(true); Console.WriteLine($"  電源モード {mode}");
        True(PowerProvider.SetActivePlan(plan), "プラン適用失敗"); Eq(plan, PowerProvider.GetActivePlan()); True(mode is not { } m || PowerProvider.SetAcMode(m), "電源モード"); Eq(mode, PowerProvider.ReadUserMode(true));
    });
    Test("音声出力の切替 API（同じデバイス）", () =>
    {
        using var a = new AudioProvider(); var o = a.Read().First(d => d.IsOutput && d.IsDefault);
        True(AudioProvider.SetDefault(o.Id, 1), "切替失敗"); Eq(o.Id, a.Read().First(d => d.IsOutput && d.IsDefault).Id);
    });
    Test("Wi-Fi の電波強度", () => { using var w = new WifiProvider(); Console.WriteLine($"  Wi-Fi {w.ReadDbm()} dBm"); });
    Test("固定キーの読み書き（同じ値）", () => { var f = WindowsSettings.ReadShortcutFlags()!; Console.WriteLine($"  固定キー {string.Join(",", f)}"); True(WindowsSettings.WriteShortcutFlags(f)); True(f.SequenceEqual(WindowsSettings.ReadShortcutFlags()!)); });
    Test("マウス加速の読み書き（同じ値）", () => { var m = WindowsSettings.ReadMouseParams()!; Console.WriteLine($"  マウス加速 {string.Join(",", m)}"); True(WindowsSettings.WriteMouseParams(m)); True(m.SequenceEqual(WindowsSettings.ReadMouseParams()!)); });
    Test("リフレッシュレートの読み取りと変更の可否（画面は変えない）", () =>
    {
        var m = DisplayProvider.ReadRates()!; Console.WriteLine($"  {m.Device} 今 {m.Now}Hz / {string.Join(",", m.Choices)} / GPU スケジューリング {DisplayProvider.ReadGpuScheduling()}");
        True(m.Choices.Contains(m.Now)); foreach (int hz in m.Choices) True(DisplayProvider.SetRate(m.Device, hz, false, testOnly: true), $"{hz}Hz"); Eq(m.Now, DisplayProvider.ReadRates()!.Now);
    });
    Test("スリープの設定の読み取り", () => { var st = PowerProvider.ReadPlan(PowerProvider.GetActivePlan()); Console.WriteLine($"  {st} / {WindowsSettings.Read()}"); True(st.StaysAwake is not null); });
    Test("過去の異常の読み取り", () => { var h = EventLogProvider.Read(DateTime.UtcNow.AddDays(-1)); Console.WriteLine($"  過去の異常 {h.Items.Count}件（訂正済み {h.Items.Count(f => f.Corrected)}件）"); True(h.Readable);
        using var w = new FaultWatcher(DateTime.UtcNow.AddDays(-1), true); w.Start(); int n = 0; for (int i = 0; i < 30 && n < h.Items.Count; i++) { Thread.Sleep(100); n += w.Take()?.Count ?? 0; }
        Console.WriteLine($"  通知で受け取った数 {n}件"); True(n >= h.Items.Count, "通知の受け取り"); });
    Test("挿した USB ポートの読み取り", () => { var c = ControllerProvider.Read(); foreach (var x in c) Console.WriteLine($"  {x.Name} [{x.Mode}/{x.Connection}] ポート {x.Port}"); True(c.Where(x => x.Connection == "USB" && !x.Virtual).All(x => x.Port.Length > 0), "場所が分からない機器"); });
    Test("ログオン中のユーザーの照合", () => True(SettingsApplier.IsConsoleUser()));
}

foreach (var d in Directory.GetDirectories(Path.GetTempPath(), "LagTechTest-*")) try { Directory.Delete(d, true); } catch (IOException) { }
Console.WriteLine($"成功 {passed} / 失敗 {failed}");
return failed == 0 ? 0 : 1;
