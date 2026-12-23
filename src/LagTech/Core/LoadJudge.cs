namespace LagTech.Core;

[Flags] public enum HighLoad { None = 0, Gpu = 1, Cpu = 2 }

/// <summary>
/// fps が基準に届かない状態が続いているか、その間 GPU と CPU のどちらが上限に近いかを見る。
/// fps の上限を自分で決めているゲームは負荷に余裕があるため、fps が低いだけでは高負荷とみなさない。
/// </summary>
public sealed class LoadJudge
{
    // 10秒ほど続いたら知らせ、5秒ほど収まったら取り消す。1〜2秒の揺れでは切り替えない
    private const int On = 10, FallPerSecond = 2;
    // 59.94Hz や、垂直同期・可変リフレッシュレートによるわずかな差は不足とみなさない
    private const double Tolerance = 0.95;
    private const float GpuBusyPercent = 95;

    private struct Score { private int _n; public bool Active { get; private set; } public void Step(bool hit) { _n = Math.Clamp(_n + (hit ? 1 : -FallPerSecond), 0, On); if (_n == On) Active = true; else if (_n == 0) Active = false; } }
    private Score _low, _gpu, _cpu;

    public bool LowFps => _low.Active;
    public HighLoad Load => (_gpu.Active ? HighLoad.Gpu : 0) | (_cpu.Active ? HighLoad.Cpu : 0);

    public void Reset() => _low = _gpu = _cpu = default;

    /// <summary>毎秒1回呼ぶ。</summary>
    /// <param name="targetFps">0 なら判定しない</param>
    public void Step(in Sample s, double targetFps, double cpuBusyPercent)
    {
        bool low = targetFps > 0 && !s.Loading && s.Fps > 0 && s.Fps < targetFps * Tolerance;
        _low.Step(low); _gpu.Step(low && s.GpuUtil >= GpuBusyPercent); _cpu.Step(low && s.Cpu >= cpuBusyPercent);
    }
}
