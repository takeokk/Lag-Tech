using System.Diagnostics;
using System.Runtime.InteropServices;
using LagTech.Profiles;
using LagTech.Providers;

namespace LagTech.Core;

// 毎秒の計測値から異常を見つけ、イベントとして記録する部分
public sealed partial class Monitor
{
    private readonly NetErrorWatch _netErrors = new();

    private void ReadNetwork(ref Sample s)
    {
        var before = _net.State; _net.Read(ref s); var n = _net.State;
        if (before.Connected && !n.Connected) Raise(EventKind.Network, Level.Warn, "ネットワークが切断されました", 5);
        else if (!before.Connected && n.Connected && _samples.Count > 0) Raise(EventKind.Network, Level.Info, $"ネットワークに接続しました（{n.LinkMbps:0}Mbps）", 5);
        else if (!n.Wifi && !before.Wifi && before.LinkMbps > 0 && n.LinkMbps > 0 && n.LinkMbps < before.LinkMbps) Raise(EventKind.Network, Level.Warn, $"リンク速度が低下しました（{before.LinkMbps:0}→{n.LinkMbps:0}Mbps）", 5);
        var (errors, discards) = _netErrors.Step(s.UnixMs, n.Connected && !n.Wifi, s.NetErrors, s.NetDiscards);
        if (errors is not null) Raise(EventKind.Network, Level.Warn, errors, 300, 0, "errors");
        if (discards is not null) Raise(EventKind.Network, Level.Warn, discards, 300, 0, "discards");
    }

    /// <summary>Wi-Fi 電波、ping、ゲームの受信、帯域の占有。ping は Active のときだけ送る。</summary>
    private void ReadQuality(ref Sample s, Profile p, long tick)
    {
        var o = p.Network; var n = _net.State;
        if (!n.Wifi) { _wifiDbm = float.NaN; _wifiWeakSec = 0; }
        else if (tick % 2 == 0)
        {
            _wifiDbm = _wifi.ReadDbm();
            _wifiWeakSec = _wifiDbm <= Diagnosis.WifiWeakDbm - 5 ? _wifiWeakSec + 2 : 0;
            if (_wifiWeakSec >= 6) Raise(EventKind.Network, Level.Warn, $"Wi-Fi の電波が弱くなっています（{_wifiDbm:0}dBm）", 60);
        }
        s.WifiDbm = _wifiDbm;

        _ping.Configure(o.Mode == NetworkMode.Active, _net.Gateway, o.ExternalPingTarget);
        if (o.Mode == NetworkMode.Active)
        {
            _ping.Read(ref s);
            if (s.GatewayMs > Math.Max(50, o.GatewayLatencyWarnMs * 5)) Raise(EventKind.Network, Level.Warn, $"ルーターまでの遅延が跳ね上がりました（{s.GatewayMs:0}ms）", 10);
            var g = _ping.Gateway; var x = _ping.External;
            if (s.ExternalMs > x.AvgMs + 100) Raise(EventKind.Network, Level.Warn, $"外部までの遅延が跳ね上がりました（{s.ExternalMs:0}ms）", 10);
            bool gb = g.LossBad(o.PacketLossWarnPercent), xb = x.LossBad(o.PacketLossWarnPercent);
            if (gb && !_gwBad) Raise(EventKind.Network, Level.Warn, "ルーターまでの通信で損失が出ています（LAN 側の問題）", 60);
            else if (xb && !_extBad && !gb) Raise(EventKind.Network, Level.Warn, "外部までの通信で損失が出ています（回線側の問題）", 60);
            _gwBad = gb; _extBad = xb;
        }

        if (!_etw.Running) return;
        if (_burst == 0) _etw.SetNetwork(true, false);
        _flow = FlowProvider.Take(_gaps);
        if (_flow.Active) { s.UdpPackets = _flow.Packets; s.UdpGapMs = _flow.MaxGapMs; }
        if (_gaps.Count > 0) { float max = _gaps.Max(x => x.Ms); s.UdpGapMs = Math.Max(float.IsNaN(s.UdpGapMs) ? 0 : s.UdpGapMs, max); Raise(EventKind.Receive, Level.Warn, $"ゲームの受信が途切れました 最大 {max:0}ms（{_gaps.Count}回）", 0, _gaps[0].UnixMs); }
        FindBandwidthHog(s);
    }

    /// <summary>通信量が多いときだけ、2秒間 TCP も含めて数え、使っているプロセスを特定する。</summary>
    private void FindBandwidthHog(in Sample s)
    {
        long now = Environment.TickCount64;
        if (_burst == 0)
        {
            if (!(s.NetInMbps + s.NetOutMbps >= 20) || now < _nextBurst || !_etw.SetNetwork(true, true)) return;
            FlowProvider.BeginBytes(); _burst = 1; _burstAt = now;
        }
        else if (now - _burstAt >= 2000)
        {
            _burst = 0; _etw.SetNetwork(true, false); _nextBurst = now + 60_000;
            var (pid, bytes) = FlowProvider.EndBytes(); double mbps = bytes * 8 / 1e6 / ((now - _burstAt) / 1000.0);
            if (mbps < 10) return;
            string name = TryGetProcessName(pid) is { } pn ? pn + ".exe" : "不明なプロセス";
            Raise(EventKind.Network, Level.Warn, $"{Friendly(name)} が通信帯域を使用中（{mbps:0}Mbps）", 300, 0, name + "/net");
        }
    }

    private void ReadBattery(ref Sample s)
    {
        var b = PowerProvider.ReadBattery(); s.OnBattery = !b.onAc; s.Discharging = b.discharging;
        if (_state.Power is not { } w) return;
        if (w.OnAc && !b.onAc) Raise(EventKind.Power, Level.Bad, "AC 電源が切断されました", 5);
        else if (!w.OnAc && b.onAc) Raise(EventKind.Power, Level.Info, "AC 電源に接続されました", 5);
        else if (b.onAc && b.discharging) Raise(EventKind.Power, Level.Bad, "AC 接続中にバッテリーが減っています（給電不足）", 60);
    }

    private void FindGame(Profile p)
    {
        int pid = _proc.FindPid(p.GameProcesses);
        if (pid == 0) pid = FullScreenPid();
        if (pid == _gamePid) return;
        Emit(_folder.Finish());
        _gamePid = pid; _gameName = null; _prevFps = float.NaN; _emptyTicks = 0; _load.Reset();
        if (pid != 0)
        {
            _gameName = TryGetProcessName(pid);
            if (_gameName is null) _gamePid = 0;
        }
        FrameTimeProvider.SetTarget(_gamePid, p.PerformanceThresholds.FrameTimeWarnMs);
        FlowProvider.SetTarget(_gamePid, p.Network.ReceiveGapWarnMs);
    }

    private static string? TryGetProcessName(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.ProcessName; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    private static readonly string[] NotGames = ["explorer", "chrome", "msedge", "firefox", "brave", "vlc", "obs64", "ApplicationFrameHost", "LockApp", "ShellExperienceHost", "SearchHost", "powerpnt"];

    /// <summary>名前を登録していないゲームでも測れるよう、画面全体を覆う最前面のウィンドウを対象にする。</summary>
    private int FullScreenPid()
    {
        nint h = GetForegroundWindow();
        if (h == 0 || h == GetShellWindow() || !GetWindowRect(h, out var r)) return 0;
        var mi = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfoW(MonitorFromWindow(h, 2), ref mi) || r.L > mi.M.L || r.T > mi.M.T || r.R < mi.M.R || r.B < mi.M.B) return 0;
        GetWindowThreadProcessId(h, out int pid);
        if (pid == Environment.ProcessId) return 0;
        if (pid == _gamePid) return pid;
        return TryGetProcessName(pid) is { } name && !NotGames.Contains(name, StringComparer.OrdinalIgnoreCase) ? pid : 0;
    }

    private void ReadFrames(ref Sample s, Profile.ThresholdSection th)
    {
        if (!_etw.Running || _gamePid == 0) return;
        var f = FrameTimeProvider.Take(_spikes);
        // 記録はまとめて届くため、1回届かないだけなら直前の値を使う
        _emptyTicks = f.Frames == 0 ? _emptyTicks + 1 : 0;
        s.Fps = _emptyTicks == 1 && !float.IsNaN(_prevFps) ? _prevFps : f.Fps; s.FrameMaxMs = f.MaxMs; s.Spikes = _spikes.Count;
        _folder.CritMs = th.FrameTimeCritMs;
        _folder.Step(s.UnixMs, f.Frames > 0, SpikeFolder.LooksLoading(s.GameCpu, s.GameReadMBps, s.GpuUtil), _spikes, _folderOut, SpikeFolder.LooksScene(s.GameReadMBps));
        Emit(_folderOut);
        s.Loading = _folder.IsLoading(s.UnixMs);
    }

    private void Emit(List<SpikeFolder.Output> list)
    {
        foreach (var o in list)
            if (o.CauseTimes is not { } times) Raise(EventKind.FrameSpike, o.Level, o.Message, 0, o.At);
            else
            {
                long from = times.Min() - 40_000; // 普段の負荷と比べる分も含める
                var causes = CauseFinder.ForSpikes(_samples.LatestWhile(x => x.UnixMs >= from), _events.LatestWhile(x => x.UnixMs >= from - 60_000), times, _gameName, _state.Faults.Items);
                Raise(EventKind.Marker, Level.Info, o.Message + string.Join(" / ", causes), 0, o.At);
            }
    }

    private static readonly HighLoad[] HighLoadKinds = [HighLoad.Gpu, HighLoad.Cpu];

    /// <summary>fps が基準に届かず、GPU か CPU の高負荷が続いていたら、始まりを1回だけ記録する。</summary>
    private void JudgeLoad(in Sample s, double targetFps, Profile.ThresholdSection th)
    {
        var before = _load.Load; _load.Step(s, targetFps, th.CpuSpikeWarnPercent); var started = _load.Load & ~before;
        if (started == HighLoad.None) return;
        var now = new SystemState { Now = s, TargetFps = targetFps };
        foreach (var k in HighLoadKinds) if ((started & k) != 0) Raise(EventKind.HighLoad, Level.Warn, Diagnosis.HighLoadText(now, k) + Diagnosis.FpsText(now), 60);
    }

    /// <summary>起動中に起きた、ハードウェアや GPU ドライバーの異常。</summary>
    private void JudgeFaults()
    {
        if (_faultWatcher.Take() is not { } added) return;
        _state = _state with { Faults = _state.Faults.With(added) };
        foreach (var f in added.Where(f => f.CurrentBoot && !f.Corrected)) Raise(EventKind.Hardware, Level.Bad, $"{f.Kind}: {f.Message}", 10, new DateTimeOffset(f.LocalTime).ToUnixTimeMilliseconds(), f.Message);
        // 訂正済みは大量に出ることがあるため、間引く。件数は健康診断に出る
        if (added.Find(f => f.CurrentBoot && f.Corrected) is { } c) Raise(EventKind.Hardware, Level.Info, "ハードウェアエラーを自動で訂正: " + c.Message, 300, new DateTimeOffset(c.LocalTime).ToUnixTimeMilliseconds(), c.Message);
    }

    private void JudgeGpu(in Sample s, Profile.ThresholdSection th)
    {
        uint r = s.GpuReasons;
        // 正常な台でも、65℃前後で1秒だけ立つことがある（2026-12-26 の会場の記録）。続いたときだけ知らせる
        _thermalSec = (r & GpuReason.SwThermal) != 0 ? _thermalSec + 1 : 0;
        if ((r & GpuReason.PowerBrake) != 0) Raise(EventKind.GpuThrottle, Level.Bad, Diagnosis.PowerBrakeText + "（電源側の供給不足の疑い）", 10);
        if ((r & GpuReason.HwThermal) != 0) Raise(EventKind.GpuThrottle, Level.Bad, $"GPU が過熱でクロックを下げました（{s.GpuTemp:0}℃）", 10);
        else if (_thermalSec >= 3) Raise(EventKind.GpuThrottle, Level.Warn, $"{Diagnosis.ThermalText}（{s.GpuTemp:0}℃）", 30);
        else if ((r & (GpuReason.HwSlowdown | GpuReason.PowerBrake)) == GpuReason.HwSlowdown) Raise(EventKind.GpuThrottle, Level.Bad, "GPU のハードウェア制限が作動", 10);
        // 負荷が変わった瞬間に1秒だけ立つことがあるため、続いたときだけ知らせる
        _powerCapSec = (r & GpuReason.SwPowerCap) != 0 ? _powerCapSec + 1 : 0;
        if (_powerCapSec < 2) return;
        Raise(EventKind.GpuThrottle, Level.Info, "GPU がフル稼働しています（GPU 自体の性能の上限。電源の不足とは別で、高負荷時は正常）", 300);
        if (s.Spikes > 0 && !s.Loading) Raise(EventKind.GpuThrottle, Level.Warn, "GPU に余裕がないときにカクつきました（GPU 自体の性能の上限。電源の不足とは別です）", 10);
    }

    private void JudgeCpu(in Sample s, Profile.ThresholdSection th)
    {
        _cpuLowSec = s.Cpu >= 50 && s.CpuPerf < 60 ? _cpuLowSec + 1 : 0;
        if (_cpuLowSec >= 5) Raise(EventKind.CpuThrottle, Level.Bad, $"高負荷なのに CPU クロックが低いまま（定格比 {s.CpuPerf:0}%）", 60);
        // ゲーム自身のコンパイルや読み込みで CPU が埋まるのは正常
        _cpuHighSec = s.Cpu >= th.CpuSpikeWarnPercent && !s.Loading ? _cpuHighSec + 1 : 0;
        if (_cpuHighSec == 3) Raise(EventKind.ProcessSpike, Level.Warn, $"CPU 使用率 {s.Cpu:0}%（裏の最大: {s.TopProcess ?? "不明"} {s.TopProcessCpu:0}%）", 30);
        if (s.Dpc >= 10) Raise(EventKind.CpuThrottle, Level.Warn, $"ドライバーの割り込み処理が増えています（{s.Dpc:0}%）", 60);
    }

    private void JudgeProcess(in Sample s)
    {
        if (s.TopProcessCpu >= 20) Raise(EventKind.ProcessSpike, Level.Warn, $"{Friendly(s.TopProcess)} が CPU を {s.TopProcessCpu:0}% 使用", 30, 0, s.TopProcess);
        if (_proc.TopIoMBps >= 100) Raise(EventKind.ProcessSpike, Level.Warn, $"{Friendly(_proc.TopIoName)} が大量に読み書き（{_proc.TopIoMBps:0}MB/秒）", 300, 0, _proc.TopIoName + "/io"); // 更新やダウンロードは長く続くため、間引く
    }

    internal static string Friendly(string? n) => n?.ToLowerInvariant() switch
    {
        "msmpeng.exe" => "Windows Defender のスキャン", "tiworker.exe" or "trustedinstaller.exe" or "wuauclt.exe" or "mousocoreworker.exe" => "Windows Update",
        "steam.exe" => "Steam（更新・ダウンロードの可能性）", "searchindexer.exe" => "Windows の検索インデックス", null => "不明なプロセス", _ => n!,
    };

    private void JudgeAudio(List<AudioDevice> a, Profile p)
    {
        var o = a.FirstOrDefault(d => d.IsOutput && d.IsDefault); var i = a.FirstOrDefault(d => !d.IsOutput && d.IsDefault);
        if (i is not null && !Diagnosis.IsControllerAudio(i.Name, p)) _lastGoodIn = i.Id;
        if (o is null) return;
        bool pad = Diagnosis.IsControllerAudio(o.Name, p);
        if (_prevOut is not null && _prevOut != o.Id) Raise(EventKind.Audio, pad ? Level.Bad : Level.Info, $"音声の出力先が「{o.Name}」に変わりました", 2);
        _prevOut = o.Id;
        if (!pad) _lastGoodOut = o.Id;
    }

    /// <summary>設定されていれば、音声の出力先を決めた機器へ戻す。</summary>
    private void KeepAudio(IReadOnlyList<AudioDevice> devices, Profile p)
    {
        if (_keeperReset) { _keeperReset = false; _keeper.Reset(); }
        var (action, target) = _keeper.Step(Environment.TickCount64, devices, p);
        if (action == KeeperAction.None) return;
        if (action == KeeperAction.Return)
        {
            bool ok = AudioProvider.SetDefault(target!.Id);
            Raise(EventKind.Audio, ok ? Level.Info : Level.Warn, ok ? $"音声の出力先を「{target.Name}」へ自動で戻しました" : $"音声の出力先を「{target.Name}」へ戻せませんでした", 0);
            _audioDirty = true;
            return;
        }
        string msg = "音声の出力先が短時間に何度も変わったため、自動復帰を止めました";
        Raise(EventKind.Audio, Level.Warn, msg, 0); Notice?.Invoke(msg);
    }

    private readonly PortWatch _ports = new();

    private void JudgeControllers(IReadOnlyList<ControllerInfo> before, List<ControllerInfo> after, bool first)
    {
        static string At(ControllerInfo c) => c.Port.Length > 0 ? $" ポート {c.Port}" : "";
        if (first) // 最初からつながっているものも、挿した場所を残す
        {
            foreach (var c in after.Where(c => c.Mode != "Keyboard")) Raise(EventKind.Controller, Level.Info, $"接続中: {c.Name} [{c.Mode}/{c.Connection}]{At(c)}", 0);
            return;
        }
        foreach (var c in before.Where(b => after.All(a => a.Path != b.Path))) Raise(EventKind.Controller, c.Mode == "Keyboard" ? Level.Info : Level.Warn, $"切断: {c.Name} [{c.Mode}]{At(c)}", 1, 0, c.Path);
        foreach (var c in after.Where(a => before.All(b => a.Path != b.Path))) Raise(EventKind.Controller, Level.Info, $"接続: {c.Name} [{c.Mode}/{c.Connection}]{At(c)}", 1, 0, c.Path + "+");
        foreach (var text in _ports.Step(NowMs(), before, after)) Raise(EventKind.Controller, Level.Warn, text, 0);
    }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int Size; public RECT M, W; public uint Flags; }
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern nint GetShellWindow();
    [DllImport("user32")] private static extern bool GetWindowRect(nint h, out RECT r);
    [DllImport("user32")] private static extern nint MonitorFromWindow(nint h, uint f);
    [DllImport("user32")] private static extern bool GetMonitorInfoW(nint h, ref MONITORINFO m);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint h, out int pid);
}
