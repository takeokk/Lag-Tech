using System.Diagnostics;
using System.Runtime.InteropServices;
using LagTech.Actions;
using LagTech.Core;
using LagTech.Profiles;
using LagTech.Providers;
using Monitor = LagTech.Core.Monitor;

namespace LagTech.UI;

internal sealed partial class MainForm : Form
{
    private const int HkShow = 1, HkMark = 2, WM_HOTKEY = 0x312, WM_DEVICECHANGE = 0x219, WM_DISPLAYCHANGE = 0x7E, WM_POWERBROADCAST = 0x218;
    internal static readonly int WmShow = RegisterWindowMessageW("LagTech.Show");

    private readonly AppSettings _settings; private readonly Monitor _mon;
    private readonly NotifyIcon _tray; private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 }, _deviceDelay = new() { Interval = 800 };
    private readonly HealthBoard _board = new();
    private readonly Grid _checks = new(("状態", 7), ("分類", 12), ("項目", 15), ("内容", 26), ("対処（ダブルクリックで修復）", 30), ("確認", 10));
    private const int AckColumn = 5;
    private readonly Grid _events = new(("時刻", 13), ("起動", 13), ("程度", 8), ("内容", 66));
    private readonly Grid _pads = new(("名前", 30), ("モード", 16), ("接続", 12), ("ポート", 16), ("VID:PID", 12), ("備考", 14));
    private readonly Grid _ready = new(("判定", 8), ("分類", 16), ("項目", 18), ("内容", 28), ("対処", 30));
    private readonly Grid _fleet = new(("項目", 18), ("多数派", 32), ("違う台", 50));
    private readonly Grid _netGrid = new(("状態", 8), ("項目", 16), ("内容", 42), ("対処", 34));
    private readonly Label _netHead = Head("");
    private readonly TextBox _pingTarget = new() { Width = 220, Font = Theme.Body, Margin = new(4, 9, 4, 4), PlaceholderText = "例: 契約プロバイダーのサイト" };
    private readonly CheckBox _showPast = new() { Text = "過去の起動も表示", AutoSize = true, Font = Theme.Body, Margin = new(8, 10, 8, 4) };
    private readonly Label _status = new() { Dock = DockStyle.Bottom, Height = 28, Font = Theme.Small, ForeColor = Theme.Sub, TextAlign = ContentAlignment.MiddleLeft, Padding = new(12, 0, 0, 0) };
    private readonly Label _readyHead = Head("まだ実行していません"), _fleetHead = Head("各台で「開場前チェック」を保存した USB メモリなどを読み込みます");
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill, Font = Theme.Body, Padding = new(9, 6) };
    private readonly FlowLayoutPanel _choices = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, BackColor = Color.Transparent, Margin = Padding.Empty };
    private readonly TextBox _station = new() { Width = 160, Font = Theme.Body };
    private readonly Label _dataDir = new() { AutoSize = true, Font = Theme.Body, MaximumSize = new(700, 0) };
    private Button _undo = null!, _ackAll = null!; private bool _exit, _marking, _busy;

    public MainForm(AppSettings settings, Monitor mon)
    {
        _settings = settings; _mon = mon;
        SuspendLayout(); // 全部品を並べてから、画面の拡大率に合わせて一度だけ拡大する
        AutoScaleDimensions = new(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Lag-Tech " + Application.ProductVersion.Split('+')[0]; Font = Theme.Body; BackColor = Theme.Back;
        ClientSize = new(1080, 720); MinimumSize = new(1000, 560); StartPosition = FormStartPosition.CenterScreen; Icon = MakeIcon();

        _tabs.TabPages.AddRange([ChecksPage(), EventsPage(), NetPage(), PadsPage(), ReadyPage(), FleetPage(), SettingsPage()]);
        BuildChoices();
        Controls.Add(_choices); Controls.Add(_tabs); Controls.Add(_status);
        ResumeLayout(false); PerformLayout();

        var menu = new ContextMenuStrip();
        menu.Items.Add("開く", null, (_, _) => ShowWindow());
        menu.Items.Add("今ラグった", null, (_, _) => Mark());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("終了", null, (_, _) => Quit());
        _tray = new NotifyIcon { Icon = Icon, Text = "Lag-Tech", Visible = true, ContextMenuStrip = menu };
        _tray.DoubleClick += (_, _) => ShowWindow();
        _timer.Tick += (_, _) => RefreshUi();
        _deviceDelay.Tick += (_, _) => { _deviceDelay.Stop(); _mon.NotifyDevicesChanged(); };
        _mon.Notice += msg => { if (IsHandleCreated && !IsDisposed) try { BeginInvoke(() => _tray.ShowBalloonTip(5000, "Lag-Tech", msg, ToolTipIcon.Warning)); } catch (InvalidOperationException) { } };
        VisibleChanged += (_, _) => UpdateTimer(); Resize += (_, _) => UpdateTimer();
    }

    /// <summary>非表示・最小化中は画面の更新を完全に止める。</summary>
    private void UpdateTimer() { bool on = Visible && WindowState != FormWindowState.Minimized; if (_timer.Enabled != on) _timer.Enabled = on; if (on) RefreshUi(); }

    private static Label Head(string t) => new() { Text = t, AutoSize = true, Font = Theme.Bold, Margin = new(8, 11, 8, 4) };
    private static Button Btn(string t, Action a) { var b = new Button { Text = t, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Font = Theme.Body, Padding = new(10, 3, 10, 3), Margin = new(4), UseVisualStyleBackColor = true }; b.Click += (_, _) => a(); return b; }
    /// <summary>ほかのボタンと役割が違うことを、色で示す。</summary>
    private static Button Flat(Button b, Color back, Color fore)
    {
        bool main = back != Theme.Back;
        b.UseVisualStyleBackColor = false; b.FlatStyle = FlatStyle.Flat; b.BackColor = back; b.ForeColor = fore; b.Font = main ? Theme.Bold : Theme.Small; if (main) b.Padding = new(24, 3, 24, 3);
        b.FlatAppearance.BorderColor = main ? back : Theme.Line; b.FlatAppearance.MouseOverBackColor = main ? ControlPaint.Dark(back, 0.02f) : Color.White;
        return b;
    }
    private static FlowLayoutPanel Bar(params Control[] c) { var p = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new(8, 4, 8, 4), BackColor = Theme.Back }; p.Controls.AddRange(c); return p; }
    private static TabPage Page(string t, Control fill, params Control[] tops) { var p = new TabPage(t) { BackColor = Theme.Back }; p.Controls.Add(fill); foreach (var c in tops.Reverse()) p.Controls.Add(c); return p; }

    private void RefreshUi()
    {
        if (!Visible) return;
        var st = _mon.State; var r = _mon.Check();
        _undo.Enabled = _mon.Applier.HasUndo;
        switch (_tabs.SelectedIndex)
        {
            case 0:
                var acked = r.Where(_mon.Acks.Has).ToHashSet();
                _board.Set(r.Select(x => acked.Contains(x) ? x with { Level = Level.Info } : x).ToList(), acked.Count, c => Diagnosis.Headline(st, c));
                _ackAll.Enabled = r.Any(x => x.Level >= Level.Warn && !acked.Contains(x));
                _checks.SetRows(r.OrderByDescending(x => x.Level < Level.Warn ? 0 : acked.Contains(x) ? 1 : (int)x.Level)
                    .Select(x => new Grid.Row([x.Level.Mark(), x.Category, x.Item, x.Value, x.Advice + (x.FixId is not null ? "　▶修復" : ""), x.Level < Level.Warn ? "" : acked.Contains(x) ? "☑ 確認済み" : "☐ 確認"], x.Level, Faded: acked.Contains(x), Tag: x)));
                break;
            case 1: _events.SetRows(EventRows()); break;
            case 2: RefreshNet(r); break;
            case 3:
                _pads.SetRows(st.Controllers.OrderBy(c => c.Mode == "Keyboard").Select(c => new Grid.Row([c.Name, c.Mode, c.Connection, c.Port, c.IdText, c.Virtual ? "仮想コントローラー" : ""], c.Virtual ? Level.Warn : Level.Ok, -1)));
                break;
        }
        string where = _mon.Store.LastError is null ? "記録中" : "記録を保存できません（メモリに保持中）";
        _status.Text = $"{_mon.Profile.Summary}　|　{where}　|　{(st.Elevated ? "管理者" : "一般権限（フレームタイム計測なし）")}　|　表示 {Hotkey.Show(_settings.ShowHotkey)}　今ラグった {Hotkey.Show(_settings.MarkerHotkey)}";
    }

    private IEnumerable<Grid.Row> EventRows()
    {
        static Grid.Row Make(LagEvent e, string boot, bool faded) => new([faded ? e.LocalTime.ToString("M/d HH:mm:ss") : e.LocalTime.ToString("HH:mm:ss"), boot, e.Level.Mark(), e.Message], e.Level, 2, faded);
        foreach (var e in _mon.Events.Reverse()) yield return Make(e, "今回の起動", false);
        var same = _mon.Past.Where(p => p.BootId == _mon.Boot.BootId).ToList();
        if (same.Sum(p => p.Events.Count) > 0)
        {
            yield return new([$"{_mon.StartedLocal:HH:mm:ss}", "今回の起動", "", "── ここで Lag-Tech を起動（以下は、今回の Windows 起動後の以前の記録）──"], Level.Info, -1);
            foreach (var e in same.SelectMany(p => p.Events).OrderByDescending(e => e.UnixMs)) yield return Make(e, "今回の起動", false);
        }
        if (!_showPast.Checked) yield break;
        foreach (var p in _mon.Past.Where(p => p.BootId != _mon.Boot.BootId))
        {
            yield return new([$"{p.StartedUtc.ToLocalTime():M/d HH:mm}", "過去の起動", "", p.CleanExit ? "── この起動の記録（正常終了）──" : "── この起動の記録（異常終了: 以下は落ちる直前の記録）──"], Level.Info, -1, true);
            foreach (var e in p.Events.Reverse()) yield return Make(e, "過去の起動", true);
        }
    }

    private async void Mark()
    {
        if (_marking) return;
        _marking = true;
        try { await _mon.MarkAsync(); }
        finally { _marking = false; }
        if (!IsDisposed && Visible) RefreshUi();
    }

    private async void FixOne(string id)
    {
        if (id == Fix.All) { ApplyAll(); return; }
        if (id == Fix.DisplaySettings) { Open("ms-settings:display"); return; }
        await RunBusy("修復の結果", () => _mon.RunFix(id), log => { if (id == Fix.Audio && log.Any(l => l.StartsWith("失敗", StringComparison.Ordinal))) Open("ms-settings:sound"); });
    }

    /// <summary>設定を変える処理を1つずつ裏で実行し、結果を出す。実行中に押されたものは無視する。</summary>
    private async Task RunBusy(string title, Func<List<string>> work, Action<List<string>>? done = null)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var log = await Task.Run(work);
            if (IsDisposed) return;
            done?.Invoke(log);
            ShowLog(title, log);
        }
        finally { _busy = false; }
    }

    private async void ApplyAll()
    {
        if (_busy) return;
        ApplyItem items; RateChange? rate;
        using (var d = new ApplyDialog(ApplyOption.List(_mon.State, _mon.Profile, WindowsSettings.Read(), PowerProvider.ReadPlan, DateTime.UtcNow))) { if (d.ShowDialog(this) != DialogResult.OK) return; items = d.Selected; rate = d.Rate; }
        if (rate is not null && !RateConfirm.Try(this, rate)) items &= ~ApplyItem.RefreshRate;
        if (items == ApplyItem.None) return;
        bool rateApplied = items.HasFlag(ApplyItem.RefreshRate) && rate is not null;
        await RunBusy("適用の結果", () => _mon.Apply(items, rate), log =>
        {
            if (rateApplied && !log.Any(l => l.StartsWith("完了: リフレッシュレート", StringComparison.Ordinal)))
                DisplayProvider.SetRate(rate!.Device, rate.Before, false);
            if (!_mon.Profile.Windows.RemindDoNotDisturb) return;
            // 通知の設定は、サインインし直すまで効かないことがある
            log.Add((items.HasFlag(ApplyItem.Notifications) ? "確認: 通知の設定は、サインインし直すまで効かないことがあります。すぐに" : "確認: 通知を") + "止めるには、画面右下の時計を押して「応答不可」をオンにしてください");
        });
    }

    private async void UndoAll() => await RunBusy("元に戻した結果", _mon.UndoSettings);

    private async void RunReady()
    {
        _mon.RefreshAll();
        _readyHead.Text = "確認中…"; await Task.Delay(2500);
        if (IsDisposed) return;
        var r = _mon.BuildReport();
        _ready.SetRows(r.Checks.OrderByDescending(x => x.Level is Level.Warn or Level.Bad ? (int)x.Level : 0).Select(x => new Grid.Row([x.Level.Mark(), x.Category, x.Item, x.Value, x.Advice], x.Level)));
        string verdict = r.Worst switch { Level.Bad => "不合格", Level.Warn => "要確認", _ => "合格" }, st = r.Station.Length > 0 ? r.Station + "番台" : "台番号なし";
        try { _mon.SaveReport(); _readyHead.Text = $"{st}　{verdict}　{r.CheckedAt:M/d HH:mm} 保存しました"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _readyHead.Text = $"{st}　{verdict}　保存できません: {e.Message}"; }
        _readyHead.ForeColor = Theme.Of(r.Worst);
    }

    private void LoadFleet(string dir)
    {
        var reports = Fleet.Load(dir);
        if (reports.Count == 0) { _fleetHead.Text = "診断ファイルがありません"; _fleet.SetRows([]); return; }
        var rows = Fleet.Compare(reports);
        _fleetHead.Text = $"{reports.Count}台を比較: " + (reports.Count < 2 ? "2台以上で比べられます" : rows.Count == 0 ? "違いはありません" : $"{rows.Count}項目に違いがあります");
        _fleet.SetRows(rows.Select(r => new Grid.Row([r.Field, r.Majority, string.Join("、", r.Outliers.Select(o => $"{o.Key}: {o.Value}"))], Level.Warn, 2))
            .Concat(reports.Where(r => r.Worst >= Level.Warn).Select(r => new Grid.Row(["診断結果", r.Worst.Mark(), $"{Fleet.Label(r)}: " + string.Join("、", r.Checks.Where(c => c.Level >= Level.Warn).Select(c => c.Category + " " + c.Item))], r.Worst, 1))));
    }

    private string? PickFolder(string title) { using var d = new FolderBrowserDialog { Description = title, UseDescriptionForTitle = true }; return d.ShowDialog(this) == DialogResult.OK ? d.SelectedPath : null; }
    private void ChangeDataDir() { if (PickFolder("記録の保存先（USB メモリなど）") is { } d) SetDataDir(Path.Combine(d, "LagTech-logs")); }

    private void SetDataDir(string? dir)
    {
        string? old = _settings.DataDirectory;
        try { Directory.CreateDirectory(dir ?? AppSettings.DefaultDataDir); _settings.DataDirectory = dir; _mon.ChangeDataDirectory(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _settings.DataDirectory = old; MessageBox.Show(this, "この場所には保存できません。\n" + e.Message, "Lag-Tech"); return; }
        _dataDir.Text = _settings.DataDir; SaveSettings();
    }

    private void CleanupAll()
    {
        bool local = AppSettings.OnSystemDrive(_settings.DataDir); string? to = null;
        if (local)
        {
            to = PickFolder("記録のコピー先（USB メモリなど）");
            if (to is null) return;
            if (AppSettings.OnSystemDrive(to)) { MessageBox.Show(this, "本体以外の場所を選んでください。", "Lag-Tech"); return; }
            to = Path.Combine(to, "LagTech-logs");
        }
        if (MessageBox.Show(this, "次の順に実行し、Lag-Tech を終了します。\n\n1. 変更した設定を元に戻す\n" + (local ? $"2. 記録を {to} へコピーして照合する\n3. 本体に残した Lag-Tech の記録を削除する" : "2. 本体に残した目印ファイルを削除する（記録は保存先に残します）"), "返却前の後片付け", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        var log = _mon.Applier.HasUndo ? _mon.UndoSettings() : ["設定: 変更なし"];
        if (_mon.Applier.HasUndo) { log.Add("設定を戻しきれないため中止しました。記録は消していません"); ShowLog("後片付けの結果", log); return; }
        _timer.Stop(); _mon.Dispose();
        if (local)
        {
            var (ok, l) = Cleanup.CopyLogs(_settings.DataDir, to!); log.AddRange(l);
            if (ok) log.AddRange(Cleanup.DeleteLocal(_settings.DataDir, RestoreGuard.LocalDir)); else log.Add("本体の記録は消していません");
        }
        else log.AddRange(Cleanup.DeleteLocal(RestoreGuard.LocalDir, RestoreGuard.LocalDir));
        if (AppSettings.OnSystemDrive(AppSettings.BaseDir)) log.Add($"最後に、フォルダごと削除してください: {AppSettings.BaseDir}");
        ShowLog("後片付けの結果", log);
        _exit = true; Close();
    }

    private void Run(string done, Func<string> f)
    {
        try { MessageBox.Show(this, $"{done}\n{f()}", "Lag-Tech"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { MessageBox.Show(this, "保存できません。\n" + e.Message, "Lag-Tech"); }
    }

    private void ShowLog(string title, List<string> log) => MessageBox.Show(this, string.Join("\n", log), title, MessageBoxButtons.OK, log.Any(l => l.StartsWith("失敗", StringComparison.Ordinal)) ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
    private void SaveSettings() { if (_settings.Save() is { } err) MessageBox.Show(this, "設定を保存できません。\n" + err, "Lag-Tech"); }
    private static void Open(string uri) { try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch (System.ComponentModel.Win32Exception) { } }

    /// <summary>常駐をやめ、プロセスごと終了する。</summary>
    private void Quit() { _exit = true; Close(); }

    private void ShowWindow() { Show(); if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal; Activate(); }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); RegisterHotkeys(); }

#if DEV
    protected override bool ShowWithoutActivation => true; // 自動確認で、使用中のアプリの邪魔をしない
    private void RegisterHotkeys() { }
    private bool RegisterHotkey(int id, string text) => text.Length == 0 || Hotkey.TryParse(text, out _, out _);
#else
    private bool RegisterHotkey(int id, string text) => text.Length == 0 || (Hotkey.TryParse(text, out uint mod, out uint key) && RegisterHotKey(Handle, id, mod | 0x4000, key));
    private void RegisterHotkeys()
    {
        ReleaseHotkeys();
        var bad = new List<string>();
        foreach (var (id, text) in new[] { (HkShow, _settings.ShowHotkey), (HkMark, _settings.MarkerHotkey) })
            if (!RegisterHotkey(id, text)) bad.Add(text);
        if (bad.Count > 0) _tray.ShowBalloonTip(5000, "ホットキーを登録できません", string.Join("、", bad) + " は他のソフトが使用中か、書き方が正しくありません。「設定」タブで変えられます", ToolTipIcon.Warning);
    }
#endif

    private void ReleaseHotkeys() { UnregisterHotKey(Handle, HkShow); UnregisterHotKey(Handle, HkMark); }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY) { if ((int)m.WParam == HkMark) Mark(); else if (Visible && WindowState != FormWindowState.Minimized) Hide(); else ShowWindow(); }
        else if (m.Msg == WM_DEVICECHANGE) { _deviceDelay.Stop(); _deviceDelay.Start(); } // 連続して届くため、落ち着いてから1回だけ読む
        else if (m.Msg == WM_DISPLAYCHANGE) _mon.NotifyDisplayChanged();
        else if (m.Msg == WM_POWERBROADCAST) _mon.NotifyPowerChanged();
        else if (m.Msg == WmShow) ShowWindow();
        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_exit && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; } // × は常駐に戻す
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        ReleaseHotkeys();
        _timer.Dispose(); _deviceDelay.Dispose(); _tray.Visible = false; _tray.Dispose();
        base.OnFormClosed(e); Application.ExitThread();
    }

    private static Icon MakeIcon()
    {
        using var b = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(b))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var bg = new SolidBrush(Color.FromArgb(28, 32, 38)); g.FillRectangle(bg, 0, 0, 32, 32);
            using var p = new Pen(Color.FromArgb(90, 220, 140), 3) { LineJoin = System.Drawing.Drawing2D.LineJoin.Round };
            g.DrawLines(p, new Point[] { new(3, 18), new(10, 18), new(14, 7), new(19, 26), new(22, 18), new(29, 18) });
        }
        nint hIcon = b.GetHicon();
        try { using var tmp = Icon.FromHandle(hIcon); return (Icon)tmp.Clone(); }
        finally { DestroyIcon(hIcon); }
    }

    [DllImport("user32")] private static extern bool DestroyIcon(nint h);
    [DllImport("user32")] private static extern bool RegisterHotKey(nint h, int id, uint mod, uint vk);
    [DllImport("user32")] private static extern bool UnregisterHotKey(nint h, int id);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int RegisterWindowMessageW(string s);
}
