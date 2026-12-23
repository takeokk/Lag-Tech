using LagTech.Profiles;
using LagTech.Providers;

namespace LagTech.Core;

public sealed record AudioReturnSetting(bool Enabled, string Device);

/// <summary>EXE と同じ場所に置く設定。1本の USB メモリを複数台で使えるよう、台番号は本体ごとに持つ。</summary>
public sealed class AppSettings
{
    /// <summary>不足とみなす fps。0 ならメインモニターのリフレッシュレートに合わせる</summary>
    public double TargetFps { get; set; }
    public NetworkMode Network { get; set; } = NetworkMode.Active;
    /// <summary>基本ゲーミング設定で使う電源プラン</summary>
    public PowerPlan PowerPlan { get; set; } = PowerPlan.HighPerformance;
    /// <summary>ショートカットキー。空なら使わない</summary>
    public string ShowHotkey { get; set; } = "Ctrl+Shift+L";
    public string MarkerHotkey { get; set; } = "Ctrl+Shift+M";
    public string? DataDirectory { get; set; }
    /// <summary>外部の ping 先。空ならルーターだけを確認する</summary>
    public string? PingTarget { get; set; }
    /// <summary>音声の自動復帰。機器名はPCごとに違うため、本体ごとに持つ</summary>
    public Dictionary<string, AudioReturnSetting> AudioReturn { get; set; } = [];
    public Dictionary<string, string> Stations { get; set; } = [];

    public static string BaseDir => Path.GetDirectoryName(Environment.ProcessPath)!;
    private static string FilePath => Path.Combine(BaseDir, "settings.json");
    public static string DefaultDataDir => Path.Combine(BaseDir, "logs");

    public static AppSettings Load() => Json.Load<AppSettings>(FilePath) ?? new();
    public string? Save()
    {
        try { Json.Save(FilePath, this); return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
    }

    /// <summary>選んだ値を、共通の「基本ゲーミング設定」に重ねる。</summary>
    public Profile ToProfile()
    {
        var p = new Profile();
        p.PerformanceThresholds.TargetFps = TargetFps; p.Power.TargetPlan = PowerPlan;
        p.Network.Mode = Network; p.Network.WarnOnWifi = Network == NetworkMode.Active; p.Network.ExternalPingTarget = PingTarget ?? "";
        return p;
    }

    public string DataDir => string.IsNullOrWhiteSpace(DataDirectory) ? DefaultDataDir : DataDirectory;
    public string MachineDir(MachineInfo m) => Path.Combine(DataDir, m.Key);
    public string ChecksDir => Path.Combine(DataDir, "checks");
    public string Station(MachineInfo m) => Stations.GetValueOrDefault(m.Key, "");
    public static bool OnSystemDrive(string path) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(path)), Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase);
}
