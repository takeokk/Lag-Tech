using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

namespace LagTech.Providers;

/// <summary>一括適用のウィンドウを開くときに読む、Windows の設定。</summary>
/// <param name="ShortcutKeys">固定キーなどのショートカットが有効か。読めなければ null</param>
/// <param name="PausedUntil">Windows Update を止めている期限（UTC）</param>
/// <param name="AcMode">電源接続中の電源モード。対応していない Windows では null</param>
/// <param name="MouseAccel">ポインターの精度を高める（マウス加速）が有効か。読めなければ null</param>
/// <param name="ToastEnabled">通知ポップアップ（トースト通知）が有効か</param>
/// <param name="AutoPlay">USB メモリなどを挿したときの自動再生が有効か</param>
/// <param name="Suggestions">初期設定の続きやヒントの案内が、1つでも有効か</param>
/// <param name="Hags">GPU スケジューリングの状態。分からなければ null</param>
/// <param name="Rates">メインモニターで選べるリフレッシュレート。読めなければ null</param>
/// <param name="WindowedOpt">ウィンドウゲームの最適化がオンか。対応していない Windows では null</param>
public sealed record WindowsState(bool? ShortcutKeys, bool Recording, DateTime? PausedUntil, Guid? AcMode, bool? MouseAccel, bool ToastEnabled, bool? WindowedOpt, bool AutoPlay = false, bool Suggestions = false, HagsState? Hags = null, RefreshRates? Rates = null);

/// <summary>GPU スケジューリングの状態。Pending は、再起動するとオンになる</summary>
public enum HagsState { Unsupported, Off, Pending, On }

/// <summary>固定キー・バックグラウンド録画・Windows Update・マウス加速・通知・ウィンドウゲーム最適化の設定。変更前の値の保存は SettingsApplier が行う。</summary>
public static unsafe class WindowsSettings
{
    private const string GameDvr = @"Software\Microsoft\Windows\CurrentVersion\GameDVR", Recording = "HistoricalCaptureEnabled";
    private const string UpdateUx = @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings", PauseEnd = "PauseUpdatesExpiryTime";
    private const string PushNotify = @"Software\Microsoft\Windows\CurrentVersion\PushNotifications", ToastValue = "ToastEnabled";
    private const string DirectXPrefs = @"Software\Microsoft\DirectX\UserGpuPreferences", DirectXGlobal = "DirectXUserGlobalSettings", SwapEffectKey = "SwapEffectUpgradeEnable";
    // 「設定」アプリの「更新の一時停止」が書く値。公開された仕様ではない
    private static readonly string[] Starts = ["PauseUpdatesStartTime", "PauseFeatureUpdatesStartTime", "PauseQualityUpdatesStartTime"], Ends = [PauseEnd, "PauseFeatureUpdatesEndTime", "PauseQualityUpdatesEndTime"];

    public static bool SupportsWindowedOpt => Environment.OSVersion.Version.Build >= 22000;

    public static WindowsState Read() => new(
        ReadShortcutFlags() is { } f ? f.Any(IsActive) : null,
        ReadRecording() == 1,
        PausedUntil(),
        PowerProvider.ReadUserMode(true),
        ReadMouseParams() is { } m ? IsMouseAccel(m) : null,
        ReadToastEnabled() != 0,
        SupportsWindowedOpt ? IsWindowedOptOn(ReadDirectXGlobalSettings()) : null,
        ReadValues(AutoPlayOff)[AutoPlayValue] != 1,
        ReadValues(SuggestionsOff).Any(v => v.Value != 0),
        ReadHags(),
        DisplayProvider.ReadRates());

    // ── 固定キー・フィルターキー・切り替えキー ──
    private const uint On = 1, HotkeyActive = 4, ConfirmHotkey = 8;
    private static readonly (uint get, uint set, int size)[] Keys = [(0x3A, 0x3B, 8), (0x32, 0x33, 24), (0x34, 0x35, 8)];

    /// <summary>機能そのものを使っている人の設定には触れない。</summary>
    public static bool IsActive(uint flags) => (flags & On) == 0 && (flags & HotkeyActive) != 0;
    public static uint WithoutShortcut(uint flags) => IsActive(flags) ? flags & ~(HotkeyActive | ConfirmHotkey) : flags;

    public static uint[]? ReadShortcutFlags()
    {
        var r = new uint[Keys.Length]; uint* b = stackalloc uint[6];
        for (int i = 0; i < Keys.Length; i++)
        {
            b[0] = (uint)Keys[i].size;
            if (!SystemParametersInfoW(Keys[i].get, b[0], b, 0)) return null;
            r[i] = b[1];
        }
        return r;
    }

    public static bool WriteShortcutFlags(uint[] flags)
    {
        bool ok = flags.Length == Keys.Length; uint* b = stackalloc uint[6];
        for (int i = 0; ok && i < Keys.Length; i++)
        {
            b[0] = (uint)Keys[i].size; // 待ち時間などのほかの値は、今のものを残す
            ok = SystemParametersInfoW(Keys[i].get, b[0], b, 0);
            if (!ok || b[1] == flags[i]) continue;
            b[1] = flags[i]; ok = SystemParametersInfoW(Keys[i].set, b[0], b, 3);
        }
        return ok;
    }

    // ── バックグラウンド録画 ──
    public static int? ReadRecording(RegistryKey? root = null) { using var k = (root ?? Registry.CurrentUser).OpenSubKey(GameDvr); return k?.GetValue(Recording) as int?; }
    public static bool WriteRecording(int v, RegistryKey? root = null) => Try(() => { using var k = (root ?? Registry.CurrentUser).CreateSubKey(GameDvr); k.SetValue(Recording, v, RegistryValueKind.DWord); });

    // ── Windows Update の一時停止 ──
    public static DateTime? PausedUntil(RegistryKey? root = null)
    {
        using var k = (root ?? Registry.LocalMachine).OpenSubKey(UpdateUx);
        return DateTime.TryParse(k?.GetValue(PauseEnd) as string, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : null;
    }

    /// <summary>変更前の値。値がなかったものは null。</summary>
    public static Dictionary<string, string?> ReadPause(RegistryKey? root = null)
    {
        using var k = (root ?? Registry.LocalMachine).OpenSubKey(UpdateUx);
        return Starts.Concat(Ends).ToDictionary(n => n, n => k?.GetValue(n) as string);
    }

    public static Dictionary<string, string?> PauseValues(DateTime utcNow, int days)
    {
        static string S(DateTime t) => t.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        string start = S(utcNow), end = S(utcNow.AddDays(days));
        var map = new Dictionary<string, string?>(Starts.Length + Ends.Length);
        foreach (var n in Starts) map[n] = start;
        foreach (var n in Ends) map[n] = end;
        return map;
    }

    public static bool WritePause(IReadOnlyDictionary<string, string?> values, RegistryKey? root = null) => Try(() =>
    {
        using var k = (root ?? Registry.LocalMachine).CreateSubKey(UpdateUx);
        foreach (var (n, v) in values) if (v is null) k.DeleteValue(n, false); else k.SetValue(n, v, RegistryValueKind.String);
    });

    // ── 自動再生・案内・GPU スケジューリング（数値の設定。名前は「キー|値の名前」） ──
    private const string AutoPlayValue = @"Software\Microsoft\Windows\CurrentVersion\Explorer\AutoplayHandlers|DisableAutoplay";
    private const string Content = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager|SubscribedContent-";

    public static readonly IReadOnlyDictionary<string, int?> AutoPlayOff = new Dictionary<string, int?> { [AutoPlayValue] = 1 };

    /// <summary>「設定」の 通知 → 追加の設定 にある3つ。公開された仕様ではない</summary>
    public static readonly IReadOnlyDictionary<string, int?> SuggestionsOff = new Dictionary<string, int?>
    {
        [Content + "310093Enabled"] = 0, [Content + "338389Enabled"] = 0, [@"Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement|ScoobeSystemSettingEnabled"] = 0,
    };

    private const string HagsValue = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers|HwSchMode";
    /// <summary>ハードウェア アクセラレータによる GPU スケジューリング（1 = オフ、2 = オン）。再起動後に効く</summary>
    public static readonly IReadOnlyDictionary<string, int?> HagsOn = new Dictionary<string, int?> { [HagsValue] = 2 };

    /// <summary>値がない PC の既定はドライバー次第なので、実際に効いているかを Windows に尋ねる。</summary>
    private static HagsState? ReadHags() => DisplayProvider.ReadGpuScheduling() is { } g ? HagsStateOf(g.supported, g.enabled, ReadValues(HagsOn, Registry.LocalMachine)[HagsValue]) : null;

    public static HagsState HagsStateOf(bool supported, bool enabled, int? value) =>
        !supported ? HagsState.Unsupported : value == 2 && !enabled ? HagsState.Pending : enabled && value != 1 ? HagsState.On : HagsState.Off;

    /// <summary>今の値。値がないものは null。</summary>
    public static Dictionary<string, int?> ReadValues(IReadOnlyDictionary<string, int?> names, RegistryKey? root = null) => names.Keys.ToDictionary(n => n, n =>
    {
        int i = n.IndexOf('|'); using var k = (root ?? Registry.CurrentUser).OpenSubKey(n[..i]);
        return k?.GetValue(n[(i + 1)..]) as int?;
    });

    /// <summary>null の値は消す。</summary>
    public static bool WriteValues(IReadOnlyDictionary<string, int?> values, RegistryKey? root = null) => Try(() =>
    {
        foreach (var (n, v) in values)
        {
            int i = n.IndexOf('|'); using var k = (root ?? Registry.CurrentUser).CreateSubKey(n[..i]);
            if (v is { } x) k.SetValue(n[(i + 1)..], x, RegistryValueKind.DWord); else k.DeleteValue(n[(i + 1)..], false);
        }
    });

    // ── ポインターの精度を高める（マウス加速） ──
    private const uint SpiGetMouse = 0x0003, SpiSetMouse = 0x0004;
    public static bool IsMouseAccel(int[] p) => p.Length >= 3 && p[2] != 0;

    public static int[]? ReadMouseParams()
    {
        int* b = stackalloc int[3];
        return SystemParametersInfoW(SpiGetMouse, 0, b, 0) ? [b[0], b[1], b[2]] : null;
    }

    public static bool WriteMouseParams(int[] p)
    {
        if (p.Length < 3) return false;
        int* b = stackalloc int[3];
        b[0] = p[0]; b[1] = p[1]; b[2] = p[2];
        return SystemParametersInfoW(SpiSetMouse, 0, b, 3);
    }

    // ── 通知ポップアップ（トースト通知） ──
    public static int? ReadToastEnabled(RegistryKey? root = null) { using var k = (root ?? Registry.CurrentUser).OpenSubKey(PushNotify); return k?.GetValue(ToastValue) as int?; }
    public static bool WriteToastEnabled(int? v, RegistryKey? root = null) => Try(() =>
    {
        using var k = (root ?? Registry.CurrentUser).CreateSubKey(PushNotify);
        if (v is { } x) k.SetValue(ToastValue, x, RegistryValueKind.DWord); else k.DeleteValue(ToastValue, false);
    });

    // ── ウィンドウゲームの最適化（Windows 11。DirectX 10・11 のゲームに効く） ──
    public static string? ReadDirectXGlobalSettings(RegistryKey? root = null) { using var k = (root ?? Registry.CurrentUser).OpenSubKey(DirectXPrefs); return k?.GetValue(DirectXGlobal) as string; }

    private static string[] Entries(string? raw) => (raw ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>値がないときは、オンとはみなさない（Windows の既定はオフとされる）。</summary>
    public static bool IsWindowedOptOn(string? raw) => Entries(raw).Contains(SwapEffectKey + "=1", StringComparer.OrdinalIgnoreCase);

    /// <summary>ほかの DirectX の設定（VRR など）を残したまま、最適化をオンにした値。</summary>
    public static string WithWindowedOpt(string? raw) =>
        string.Join(";", [.. Entries(raw).Where(e => !e.StartsWith(SwapEffectKey + "=", StringComparison.OrdinalIgnoreCase)), SwapEffectKey + "=1"]) + ";";

    public static bool WriteDirectXGlobalSettings(string? v, RegistryKey? root = null) => Try(() =>
    {
        using var k = (root ?? Registry.CurrentUser).CreateSubKey(DirectXPrefs);
        if (v is null) k.DeleteValue(DirectXGlobal, false); else k.SetValue(DirectXGlobal, v, RegistryValueKind.String);
    });

    private static bool Try(Action a)
    {
        try { a(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException) { return false; }
    }

    [DllImport("user32", SetLastError = true)] private static extern bool SystemParametersInfoW(uint action, uint param, void* data, uint ini);
}
