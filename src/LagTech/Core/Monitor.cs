using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using LagTech.Actions;
using LagTech.Profiles;
using LagTech.Providers;

namespace LagTech.Core;

/// <summary>1秒周期の監視。重い確認（画面・コントローラー等）は変化の通知があったときだけ行う。</summary>
public sealed partial class Monitor : IDisposable
{
    public const int Capacity = 1800;
    private const int SlowEverySeconds = 30;

    private readonly RingBuffer<Sample> _samples = new(Capacity);
    private readonly RingBuffer<LagEvent> _events = new(2000);
    private readonly Dictionary<string, long> _cooldown = [];
    private readonly CpuProvider _cpu = new();
    private readonly ProcessProvider _proc = new();
    private readonly NetworkProvider _net = new();
    private readonly AudioProvider _audio = new();
    private readonly IGpuReader? _gpu = GpuProvider.Create();
    private readonly EtwSession _etw = new();
    private readonly PingProvider _ping = new();
    private readonly WifiProvider _wifi = new();
    private readonly List<FlowGap> _gaps = new(64);
    private FlowStats _flow; private float _wifiDbm = float.NaN; private int _wifiWeakSec, _burst; private long _burstAt, _nextBurst; private bool _gwBad, _extBad;
    private readonly List<FrameSpike> _spikes = new(64);
    private readonly List<SpikeFolder.Output> _folderOut = new(8);
    private readonly ManualResetEventSlim _stop = new();
    private readonly Thread _thread;
    private readonly bool _elevated;
    private readonly bool _previousCrashed;
    private readonly FaultWatcher _faultWatcher;
    private volatile Profile _profile;
    private volatile SystemState _state;
    private volatile SettingsApplier _applier;
    private volatile bool _devicesDirty = true, _displayDirty = true, _audioDirty = true, _powerDirty = true, _profileDirty;
    private int _disposed;
    private string? _lastGoodOut, _lastGoodIn, _prevOut;
    private readonly SpikeFolder _folder = new(42); private readonly AudioKeeper _keeper = new(); private volatile bool _keeperReset;
    private readonly LoadJudge _load = new(); private int _emptyTicks;
    private float _prevFps = float.NaN; private int _powerCapSec, _thermalSec, _cpuLowSec, _cpuHighSec, _gamePid; private string? _gameName;

    public BootInfo Boot { get; }
    public AckBook Acks { get; } = new();
    public MachineInfo Machine { get; }
    public SessionStore Store { get; }
    public SettingsApplier Applier => _applier;
    public IReadOnlyList<PastSession> Past { get; }
    public bool RestoreDetected { get; }
    public string SessionId { get; } = Guid.NewGuid().ToString("N")[..8];
    public DateTime StartedLocal { get; } = DateTime.Now;
    private readonly AppSettings _settings;

    public SystemState State => _state;
    public Sample[] Samples(int max = Capacity) => _samples.Latest(max);
    public LagEvent[] Events => _events.Latest();
    public Profile Profile => _profile;

    /// <summary>AppSettings の変更を判定に反映する。</summary>
    public void ReloadSettings() { _profile = _settings.ToProfile().WithAudio(_settings.AudioReturn.GetValueOrDefault(Machine.Key)); _keeperReset = true; _powerDirty = _displayDirty = _audioDirty = _profileDirty = true; }

    public Monitor(AppSettings settings)
    {
        _settings = settings;
        using (var id = WindowsIdentity.GetCurrent()) _elevated = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        Boot = BootInfo.Detect();
        Machine = MachineInfo.Read();
        _profile = settings.ToProfile().WithAudio(settings.AudioReturn.GetValueOrDefault(Machine.Key));
        string dir = settings.MachineDir(Machine);
        Past = SessionStore.LoadPast(dir);
        // 同じ起動中の記録なら、落ちたのはツールだけで PC ではない
        _previousCrashed = Past.FirstOrDefault() is { CleanExit: false } last && last.BootId != Boot.BootId;
        var faults = EventLogProvider.Read(Boot.StartedUtc); var sudden = SuddenStop.Find(Past, Boot, faults.Items);
        RestoreDetected = RestoreGuard.CheckAndMark(dir, Boot.BootId);
        Store = new(dir, Boot.BootId, SessionId, settings.Station(Machine), Application.ProductVersion);
        _applier = new(dir, RestoreGuard.LocalDir);
        _faultWatcher = new(Boot.StartedUtc);
        _state = new SystemState { Elevated = _elevated, Now = Sample.Empty(NowMs()), Faults = faults, PreviousCrashed = _previousCrashed, Sudden = sudden, RestoreDetected = RestoreDetected };
        _audio.Changed += () => _audioDirty = true;
        _etw.Start(); _faultWatcher.Start();
        _thread = new Thread(Run) { IsBackground = true, Name = "LagTech.Monitor", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    /// <summary>利用者へすぐ知らせたいこと。監視スレッドから呼ばれる。</summary>
    public event Action<string>? Notice;

    /// <summary>このPCの音声の自動復帰を設定する。</summary>
    public void SetAudioReturn(bool enabled, string device)
    {
        _settings.AudioReturn[Machine.Key] = new(enabled, device);
        ReloadSettings();
    }

    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public void NotifyDevicesChanged() => _devicesDirty = true;
    public void NotifyDisplayChanged() => _displayDirty = true;
    public void NotifyPowerChanged() => _powerDirty = true;
    public void RefreshAll() => _devicesDirty = _displayDirty = _audioDirty = _powerDirty = true;

    /// <summary>保存先の変更を反映する。「元に戻す」の記録も引き継ぐ。</summary>
    public void ChangeDataDirectory()
    {
        string dir = _settings.MachineDir(Machine);
        _applier = _applier.MoveTo(dir);
        Store.ChangeDirectory(dir);
        RestoreGuard.CheckAndMark(dir, Boot.BootId);
    }

    private void Run()
    {
        long wall0 = NowMs(), mono0 = Stopwatch.GetTimestamp();
        for (long tick = 0; ; tick++)
        {
            long started = Stopwatch.GetTimestamp();
            long wall = NowMs(), expected = wall0 + (long)Stopwatch.GetElapsedTime(mono0, started).TotalMilliseconds;
            if (Math.Abs(wall - expected) > 2000)
            {
                Raise(EventKind.Clock, Level.Info, $"時計が {(wall - expected) / 1000.0:+0;-0} 秒変更されました", 0);
                wall0 = wall; mono0 = started;
            }
            try { Step(tick, wall); }
            catch (Exception e) // 会場のPCでは何が起きるか分からない。1つの計測の失敗で監視全体を止めない
            {
                CrashLog.Write(_settings.DataDir, "計測", e);
                Raise(EventKind.Storage, Level.Info, "計測の一部に失敗: " + e.Message, 300);
            }
            int wait = 1000 - (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (_stop.Wait(Math.Max(50, wait))) return;
        }
    }

    private void Step(long tick, long now)
    {
        var p = _profile; var th = p.PerformanceThresholds; var s = Sample.Empty(now);
        if (_profileDirty) { _profileDirty = false; Emit(_folder.Finish()); _gamePid = 0; _gameName = null; _load.Reset(); }
        _cpu.Read(ref s); _gpu?.Read(ref s);
        if (p.Network.Mode != NetworkMode.Off) { ReadNetwork(ref s); ReadQuality(ref s, p, tick); }
        else { _ping.Configure(false, null, ""); _etw.SetNetwork(false, false); _flow = default; }
        ReadBattery(ref s); JudgeFaults();
        if (tick % 2 == 0) { _proc.Read(_gamePid); FindGame(p); }
        s.TopProcess = _proc.TopName; s.TopProcessCpu = _proc.TopCpu;
        s.GameCpu = _gamePid != 0 ? _proc.GameCpu : 0; s.GameReadMBps = _gamePid != 0 ? _proc.GameReadMBps : 0;
        ReadFrames(ref s, th);
        double targetFps = Diagnosis.TargetFps(p, _state.Displays); JudgeLoad(s, targetFps, th);
        JudgeGpu(s, th); JudgeCpu(s, th); JudgeProcess(s);
        _prevFps = s.Fps;
        _samples.Add(s); Store.AddSample(s, Boot.BootId);

        if (tick % SlowEverySeconds == 0) _powerDirty = true;
        var st = _state;
        if (_powerDirty) { _powerDirty = false; var w = PowerProvider.Read(); if (st.Power is { } old && old.ModeName != w.ModeName) Raise(EventKind.Settings, Level.Info, $"電源モードが「{old.ModeName}」から「{w.ModeName}」に変わりました", 0); st = st with { Power = w, GameMode = SettingsApplier.ReadGameMode(), SameUser = SettingsApplier.IsConsoleUser(), SettingsReverted = Applier.IsReverted(w) }; }
        else if (st.Power is { } w0) { var b = PowerProvider.ReadBattery(); st = st with { Power = w0 with { OnAc = b.onAc, Discharging = b.discharging, BatteryPercent = b.percent, RateMw = b.rateMw } }; }
        if (_displayDirty) { _displayDirty = false; st = st with { Displays = DisplayProvider.Read(), Adapters = DisplayProvider.AdapterNames() }; }
        if (_audioDirty) { _audioDirty = false; var a = _audio.Read(); JudgeAudio(a, p); st = st with { Audio = a }; }
        KeepAudio(st.Audio, p);
        if (_devicesDirty) { _devicesDirty = false; var c = ControllerProvider.Read(); JudgeControllers(st.Controllers, c, first: tick == 0); st = st with { Controllers = c }; }
        long since = now - 5 * 60_000;
        _state = st with
        {
            AudioReturn = p.Audio.AutoReturnOutput ? _keeper.Status : null, AudioReturnProblem = _keeper.Stopped || p.Audio.PreferredOutputDeviceMatch.Length == 0,
            Now = s, GpuName = _gpu?.Name, GpuDriver = _gpu?.Driver ?? "", Network = p.Network.Mode == NetworkMode.Off ? NetworkState.None : _net.State, WifiDbm = _wifiDbm, Flow = _flow,
            Gateway = p.Network.Mode == NetworkMode.Active && _net.Gateway is not null ? _ping.Gateway : null, External = _ping.ExternalSet ? _ping.External : null, FrameError = _etw.Error, GameName = _gameName,
            TargetFps = targetFps, LowFps = _load.LowFps, HighLoad = _load.Load,
            Recent = _events.LatestWhile(e => e.UnixMs >= since), StoreError = Store.LastError, DataOnSystemDrive = AppSettings.OnSystemDrive(Store.Directory),
        };
        if (Acks.Any) Acks.Update(Diagnosis.Evaluate(_state, p), now);
    }

    private void Raise(EventKind k, Level l, string msg, int cooldownSec, long at = 0, string? key = null)
    {
        long mono = Environment.TickCount64; string id = $"{k}/{l}/{key ?? (cooldownSec >= 10 ? msg[..Math.Min(12, msg.Length)] : msg)}";
        lock (_cooldown)
        {
            if (cooldownSec > 0 && _cooldown.TryGetValue(id, out long until) && mono < until) return;
            if (cooldownSec > 0) _cooldown[id] = mono + cooldownSec * 1000L;
        }
        var e = new LagEvent(at != 0 ? at : NowMs(), k, l, msg, Boot.BootId, SessionId);
        _events.Add(e); Store.AddEvent(e);
    }

    /// <summary>「今ラグった」。後半30秒がたまってから原因候補を記録する。</summary>
    public async Task<List<string>> MarkAsync()
    {
        long at = NowMs();
        Raise(EventKind.Marker, Level.Warn, "「今ラグった」", 0, at);
        await Task.Delay(TimeSpan.FromSeconds(31)).ConfigureAwait(false);
        if (Volatile.Read(ref _disposed) != 0) return [];
        var causes = CauseFinder.Find(_samples.Latest(), _events.Latest(), at, _profile, faults: _state.Faults.Items);
        Raise(EventKind.Marker, Level.Info, $"{DateTimeOffset.FromUnixTimeMilliseconds(at).LocalDateTime:HH:mm:ss} のラグの原因候補: " + string.Join(" / ", causes), 0);
        return causes;
    }

    public List<string> RunFix(string fixId) => Apply(fixId switch { Fix.PowerPlan => ApplyItem.Plan, Fix.PowerSaving => ApplyItem.Usb | ApplyItem.Pcie, Fix.GameMode => ApplyItem.GameMode, Fix.Audio => ApplyItem.Audio, _ => ApplyItem.None });

    /// <summary>選んだ設定だけを適用する。</summary>
    public List<string> Apply(ApplyItem items, RateChange? rate = null)
    {
        var p = _profile; var log = new List<string>();
        if ((items & ~ApplyItem.Audio) != 0) log.AddRange(Applier.Apply(p, items, rate));
        if (items.HasFlag(ApplyItem.Audio)) log.AddRange(SettingsApplier.FixAudio(p, _audio.Read(), _lastGoodOut, _lastGoodIn));
        foreach (var l in log) Raise(EventKind.Settings, Level.Info, l, 0);
        RefreshAll();
        return log;
    }

    public List<string> UndoSettings()
    {
        var log = Applier.Undo();
        foreach (var l in log) Raise(EventKind.Settings, Level.Info, l, 0);
        RefreshAll();
        return log;
    }

    /// <summary>直近30秒の「疑わしい場所」。</summary>
    public (LagPlace place, string text) Locate() => NetLocator.Locate(_samples.Latest(30), _profile);

    public List<CheckResult> Check() => Diagnosis.Evaluate(_state, _profile);

    public StationReport BuildReport()
    {
        var s = _state; var d = s.Displays.FirstOrDefault(x => x.Primary); var checks = Check();
        return new(_settings.Station(Machine), Machine.Key, DateTime.Now, _profile.Summary, Diagnosis.Worst(checks), new()
        {
            ["CPU"] = Machine.Cpu, ["メモリ容量"] = $"{Machine.MemoryGB}GB（{Machine.MemorySticks}枚）", ["メモリ速度"] = $"{Machine.MemoryMTps}MT/s",
            ["GPU"] = s.GpuName ?? s.Adapters.FirstOrDefault() ?? "不明", ["GPUドライバー"] = s.GpuDriver.Length > 0 ? s.GpuDriver : "不明",
            ["Windows"] = Machine.WindowsBuild, ["BIOS"] = Machine.Bios, ["解像度"] = d is null ? "不明" : $"{d.Width}×{d.Height}", ["リフレッシュレート"] = d is null ? "不明" : $"{Math.Round(d.Hz)}Hz",
            ["HDR"] = d?.Hdr == true ? "オン" : "オフ", ["電源プラン"] = s.Power?.PlanName ?? "不明", ["電源モード"] = s.Power?.ModeName ?? "不明",
            ["USB省電力"] = s.Power?.UsbSuspendOff switch { true => "オフ", false => "オン", _ => "不明" }, ["ゲームモード"] = s.GameMode == false ? "オフ" : "オン",
            ["ネットワーク"] = !s.Network.Connected ? "未接続" : s.Network.Wifi ? "Wi-Fi" : $"有線 {s.Network.LinkMbps:0}Mbps",
        }, checks);
    }

    public string SaveReport()
    {
        var r = BuildReport(); string name = new(r.Station.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
        string path = Path.Combine(_settings.ChecksDir, $"check-{(name.Length > 0 ? name : "none")}-{Machine.Key}-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        Json.Save(path, r); return path;
    }

    /// <summary>直前30分のデータと診断結果を1ファイルに書き出す。</summary>
    public string SaveBlackBox()
    {
        string path = Path.Combine(_settings.MachineDir(Machine), $"report-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        Json.Save(path, new { report = BuildReport(), boot = Boot, sessionId = SessionId, events = Events, samples = Samples() });
        return path;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Set();
        if (!_thread.Join(5000)) { _etw.Dispose(); _faultWatcher.Dispose(); Store.Dispose(); return; } // 計測中のものを解放すると異常終了するため、残りはプロセスの終了に任せる
        Emit(_folder.Finish());
        _stop.Dispose();
        _etw.Dispose(); _faultWatcher.Dispose(); _ping.Dispose(); _wifi.Dispose(); _audio.Dispose(); _net.Dispose(); _gpu?.Dispose(); _cpu.Dispose(); _proc.Dispose(); Store.Dispose();
    }
}
