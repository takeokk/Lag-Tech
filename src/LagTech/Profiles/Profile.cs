using System.Text.Json;
using LagTech.Core;

namespace LagTech.Profiles;

public enum PowerPlan { KeepCurrent, Balanced, HighPerformance, UltimatePerformance }
public enum NetworkMode { Off, Passive, Active }

public sealed class Profile
{
    public int SchemaVersion { get; set; } = 1;
    public string ProfileName { get; set; } = "標準";
    public List<string> GameProcesses { get; set; } = ["StreetFighter6"];
    public PowerSection Power { get; set; } = new();
    public AudioSection Audio { get; set; } = new();
    public DisplaySection Display { get; set; } = new();
    public WindowsSection Windows { get; set; } = new();
    public NetworkSection Network { get; set; } = new();
    public UiSection Ui { get; set; } = new();
    public ThresholdSection PerformanceThresholds { get; set; } = new();

    public sealed class PowerSection
    {
        public PowerPlan TargetPlan { get; set; } = PowerPlan.Balanced;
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
    public sealed class UiSection
    {
        public string ShowHotkey { get; set; } = "Ctrl+Shift+L";
        public string MarkerHotkey { get; set; } = "Ctrl+Shift+M";
    }
    public sealed class ThresholdSection
    {
        public double FrameTimeWarnMs { get; set; } = 25;
        public double FrameTimeCritMs { get; set; } = 33.3;
        public double CpuSpikeWarnPercent { get; set; } = 85;
        public double GpuTempWarnC { get; set; } = 85;
    }

    /// <summary>このPCだけの音声の指定を重ねた写しを作る。元のプロファイルは変えない。</summary>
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

    /// <summary>profiles/*.json を読む。壊れたファイルは errors に入れて続行する。</summary>
    public static List<Profile> LoadAll(string dir, List<string> errors)
    {
        var list = new List<Profile>();
        if (Directory.Exists(dir))
            foreach (var f in Directory.GetFiles(dir, "*.json").Order())
                try
                {
                    var p = JsonSerializer.Deserialize<Profile>(File.ReadAllText(f), Json.Pretty);
                    if (p is null || p.SchemaVersion != 1) errors.Add($"{Path.GetFileName(f)}: 対応していない形式です");
                    else list.Add(p);
                }
                catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { errors.Add($"{Path.GetFileName(f)}: {e.Message}"); }
        if (list.Count == 0) list.Add(new Profile { ProfileName = "SF6 オフライン大会 標準（内蔵）" });
        return list;
    }
}
