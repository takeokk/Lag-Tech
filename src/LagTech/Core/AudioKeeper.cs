using LagTech.Providers;

namespace LagTech.Core;

public enum KeeperAction { None, Return, GiveUp }

/// <summary>
/// 音声の出力先を、事前に決めた機器へ自動で戻す判断。実際の切替は呼び出し側が行う。
/// スタッフの操作や他のソフトと取り合いにならないよう、短時間に繰り返すときは止める。
/// </summary>
public sealed class AudioKeeper
{
    private const int MaxReturns = 2; private const long WindowMs = 60_000;
    private readonly List<long> _returns = [];
    private long _since = -1; private string _wrongId = "";
    public bool Stopped { get; private set; }
    public string Status { get; private set; } = "オフ";

    /// <summary>名前が完全に一致するものを優先し、なければ部分一致で探す。コントローラーは選ばない。</summary>
    public static AudioDevice? FindTarget(IReadOnlyList<AudioDevice> devices, Profiles.Profile p)
    {
        string want = p.Audio.PreferredOutputDeviceMatch;
        if (want.Length == 0) return null;
        AudioDevice? partial = null;
        for (int i = 0; i < devices.Count; i++)
        {
            var d = devices[i];
            if (!d.IsOutput || Diagnosis.IsControllerAudio(d.Name, p)) continue;
            if (d.Name.Equals(want, StringComparison.OrdinalIgnoreCase)) return d;
            if (partial is null && d.Name.Contains(want, StringComparison.OrdinalIgnoreCase)) partial = d;
        }
        return partial;
    }

    /// <param name="now">時計の変更に影響されない経過時間（ミリ秒）</param>
    public (KeeperAction action, AudioDevice? target) Step(long now, IReadOnlyList<AudioDevice> devices, Profiles.Profile p)
    {
        if (!p.Audio.AutoReturnOutput) { Reset(); Status = "オフ"; return default; }
        if (p.Audio.PreferredOutputDeviceMatch.Length == 0) { Reset(); Status = "戻す先が決まっていません"; return default; }
        var target = FindTarget(devices, p); var current = devices.FirstOrDefault(d => d.IsOutput && d.IsDefault);
        if (target is null) { _since = -1; Status = "戻す先の機器を待っています"; return default; }
        if (current?.Id == target.Id) { _since = -1; Stopped = false; Status = "監視中"; return default; }
        if (Stopped) return default;

        // 変わった先がさらに変わったら、落ち着くまで数え直す
        string id = current?.Id ?? "";
        if (_since < 0 || id != _wrongId) { _since = now; _wrongId = id; }
        Status = "まもなく戻します";
        if (now - _since < p.Audio.AutoReturnDelaySeconds * 1000L) return default;
        _since = -1;
        _returns.RemoveAll(t => now - t > WindowMs);
        if (_returns.Count >= MaxReturns)
        {
            _returns.Clear(); Stopped = true; Status = "停止中（短時間に何度も変わったため）";
            return (KeeperAction.GiveUp, target);
        }
        _returns.Add(now);
        return (KeeperAction.Return, target);
    }

    /// <summary>設定を変えたときなどに、停止を解いて最初からやり直す。</summary>
    public void Reset() { _since = -1; _returns.Clear(); Stopped = false; }
}
