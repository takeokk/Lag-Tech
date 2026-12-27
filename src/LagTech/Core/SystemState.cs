using LagTech.Providers;

namespace LagTech.Core;

/// <summary>判定に使う現在の状態。判定側は OS に触れず、これだけを見る。</summary>
public sealed record SystemState
{
    public bool Elevated { get; init; }
    public Sample Now { get; init; }
    public PowerInfo? Power { get; init; }
    public string? GpuName { get; init; }
    public string GpuDriver { get; init; } = "";
    public IReadOnlyList<DisplayInfo> Displays { get; init; } = [];
    public IReadOnlyList<string> Adapters { get; init; } = [];
    public IReadOnlyList<AudioDevice> Audio { get; init; } = [];
    /// <summary>自動復帰の状態。オフなら null</summary>
    public string? AudioReturn { get; init; }
    public bool AudioReturnProblem { get; init; }
    public IReadOnlyList<ControllerInfo> Controllers { get; init; } = [];
    public NetworkState Network { get; init; } = NetworkState.None;
    public float WifiDbm { get; init; } = float.NaN;
    /// <summary>ping を送る設定のときだけ入る</summary>
    public PingStats? Gateway { get; init; }
    public PingStats? External { get; init; }
    public FlowStats Flow { get; init; }
    public FaultHistory Faults { get; init; } = new([], null, false);
    public bool? GameMode { get; init; }
    public bool SameUser { get; init; } = true;
    public string? FrameError { get; init; }
    public string? GameName { get; init; }
    /// <summary>不足とみなす fps。決められないときは 0</summary>
    public double TargetFps { get; init; }
    /// <summary>fps が基準に届かない状態が続いている</summary>
    public bool LowFps { get; init; }
    /// <summary>fps が足りない間、上限に近い状態が続いているもの</summary>
    public HighLoad HighLoad { get; init; }
    /// <summary>今回の Lag-Tech 起動後、直近5分のイベント</summary>
    public IReadOnlyList<LagEvent> Recent { get; init; } = [];
    public bool PreviousCrashed { get; init; }
    public SuddenStop? Sudden { get; init; }
    public bool RestoreDetected { get; init; }
    public bool DataOnSystemDrive { get; init; }
    public string? StoreError { get; init; }
    /// <summary>設定を適用した記録があるのに、今の値が違う</summary>
    public bool SettingsReverted { get; init; }
}
