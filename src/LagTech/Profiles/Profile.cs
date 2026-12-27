using LagTech.Core;

namespace LagTech.Profiles;

public enum PowerPlan { KeepCurrent, Balanced, HighPerformance, UltimatePerformance }
public enum NetworkMode { Off, Passive, Active }

/// <summary>
/// 判定の基準と、一括適用する設定。初期値が全台共通の「基本ゲーミング設定」で、
/// 利用者が選ぶ fps の基準・ネットワーク監視・電源プランだけを AppSettings から重ねる。
/// </summary>
public sealed class Profile
{
    public const string Name = "基本ゲーミング設定";
    public List<string> GameProcesses { get; set; } = ["StreetFighter6"];
    public PowerSection Power { get; set; } = new();
    public AudioSection Audio { get; set; } = new();
    public DisplaySection Display { get; set; } = new();
    public WindowsSection Windows { get; set; } = new();
    public NetworkSection Network { get; set; } = new();
    public ThresholdSection PerformanceThresholds { get; set; } = new();

    public sealed class PowerSection
    {
        public PowerPlan TargetPlan { get; set; } = PowerPlan.HighPerformance;
        public bool WarnOnPowerSaver { get; set; } = true;
        public bool DisableUsbSelectiveSuspend { get; set; } = true;
        public bool DisablePcieLinkStatePowerManagement { get; set; } = true;
    }
    public sealed class AudioSection
    {
        public bool BlockControllerAudioAsDefault { get; set; } = true;
        public string PreferredOutputDeviceMatch { get; set; } = "";
        /// <summary>出力先が変わったら PreferredOutputDeviceMatch の機器へ自動で戻す</summary>
        public bool AutoReturnOutput { get; set; }
        public double AutoReturnDelaySeconds { get; set; } = 5;
        public List<string> ControllerAudioKeywords { get; set; } = ["Wireless Controller", "DualSense", "DualShock"];
    }
    public sealed class DisplaySection
    {
        public double MinRefreshRateHz { get; set; } = 60;
        public double RefreshRateToleranceHz { get; set; } = 1;
        public double RecommendedRefreshRateHz { get; set; } = 144;
        public bool WarnOnDuplicateDisplay { get; set; } = true;
        public bool WarnOnHdrEnabled { get; set; } = true;
        public bool WarnOnIntegratedGpu { get; set; } = true;
    }
    public sealed class WindowsSection
    {
        public bool EnableGameMode { get; set; } = true;
        public bool RemindDoNotDisturb { get; set; } = true;
    }
    public sealed class NetworkSection
    {
        public NetworkMode Mode { get; set; } = NetworkMode.Passive;
        public string ExternalPingTarget { get; set; } = "";
        public bool WarnOnWifi { get; set; }
        public double GatewayLatencyWarnMs { get; set; } = 10;
        public double ExternalJitterWarnMs { get; set; } = 15;
        public double PacketLossWarnPercent { get; set; } = 1;
        public double ReceiveGapWarnMs { get; set; } = 100;
    }
    public sealed class ThresholdSection
    {
        /// <summary>不足とみなす fps。0 ならメインモニターのリフレッシュレート</summary>
        public double TargetFps { get; set; }
        public double FrameTimeWarnMs { get; set; } = 25;
        /// <summary>大きなカクつき。60fps の2コマ分（33.3ms）と3コマ分（50ms）の間に置き、わずかな揺れで判定が変わらないようにする</summary>
        public double FrameTimeCritMs { get; set; } = 42;
        public double CpuSpikeWarnPercent { get; set; } = 85;
        public double GpuTempWarnC { get; set; } = 85;
    }

    /// <summary>このPCだけの音声の指定を重ねた写しを作る。元は変えない。</summary>
    public Profile WithAudio(AudioReturnSetting? o)
    {
        if (o is null) return this;
        var c = (Profile)MemberwiseClone();
        c.Audio = new()
        {
            BlockControllerAudioAsDefault = Audio.BlockControllerAudioAsDefault, ControllerAudioKeywords = Audio.ControllerAudioKeywords, AutoReturnDelaySeconds = Audio.AutoReturnDelaySeconds,
            PreferredOutputDeviceMatch = o.Device, AutoReturnOutput = o.Enabled,
        };
        return c;
    }

    /// <summary>一覧や記録に出す、選択中の内容。</summary>
    public string Summary => $"fps の基準: {(PerformanceThresholds.TargetFps > 0 ? $"{PerformanceThresholds.TargetFps:0}fps" : "モニターに合わせる")} / ネットワーク監視: {ModeText(Network.Mode)}";
    public static string ModeText(NetworkMode m) => m switch { NetworkMode.Active => "アクティブ監視（ping あり）", NetworkMode.Passive => "パッシブ監視（ping なし）", _ => "監視しない" };
    public static string PlanText(PowerPlan p) => p switch { PowerPlan.HighPerformance => "高パフォーマンス", PowerPlan.Balanced => "バランス", PowerPlan.UltimatePerformance => "究極のパフォーマンス", _ => "変更しない" };
}
