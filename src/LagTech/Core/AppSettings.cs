using LagTech.Providers;

namespace LagTech.Core;

public sealed record AudioReturnSetting(bool Enabled, string Device);

/// <summary>EXE と同じ場所に置く設定。1本の USB メモリを複数台で使えるよう、台番号は本体ごとに持つ。</summary>
public sealed class AppSettings
{
    public string? Profile { get; set; }
    public string? DataDirectory { get; set; }
    /// <summary>外部の ping 先。プロファイルの指定より優先する</summary>
    public string? PingTarget { get; set; }
    /// <summary>音声の自動復帰。機器名はPCごとに違うため、本体ごとに持つ。なければプロファイルに従う</summary>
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

    public string DataDir => string.IsNullOrWhiteSpace(DataDirectory) ? DefaultDataDir : DataDirectory;
    public string MachineDir(MachineInfo m) => Path.Combine(DataDir, m.Key);
    public string ChecksDir => Path.Combine(DataDir, "checks");
    public string Station(MachineInfo m) => Stations.GetValueOrDefault(m.Key, "");
    public static bool OnSystemDrive(string path) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(path)), Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase);
}
