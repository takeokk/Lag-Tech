using LagTech.Core;
using LagTech.Profiles;
using LagTech.Providers;

namespace LagTech.UI;

// 各タブの組み立て
internal sealed partial class MainForm
{
    private TabPage ChecksPage()
    {
        int Column(MouseEventArgs e) => _checks.HitTest(e.Location) is { Item: { } it, SubItem: { } sub } ? it.SubItems.IndexOf(sub) : -1;
        _checks.MouseDoubleClick += (_, e) => { if (Column(e) != AckColumn && _checks.SelectedItems.Count > 0 && _checks.SelectedItems[0].Tag is CheckResult { FixId: { } f }) FixOne(f); };
        _checks.CellClick += (it, col) => { if (col == AckColumn && it.Tag is CheckResult r) ToggleAck(r); };
        _ackAll = Btn("すべて確認済みにする", () => { foreach (var r in _mon.Check()) _mon.Acks.Add(r, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()); RefreshUi(); });
        _undo = Btn("設定を元に戻す", UndoAll);
        // 最初に押してほしいものを緑で先頭に、たまにしか使わないものを控えめに右端へ置く
        var left = Bar(Flat(Btn($"{Profile.Name}を一括適用…", ApplyAll), Theme.Of(Level.Ok), Color.White), _undo, _ackAll, Btn("再確認", _mon.RefreshAll)); left.Dock = DockStyle.Fill;
        var mark = Flat(Btn("今ラグった！", Mark), Theme.Back, Theme.Sub); mark.Margin = new(4, 10, 12, 8);
        var bar = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, BackColor = Theme.Back };
        bar.ColumnStyles.Add(new(SizeType.Percent, 100)); bar.ColumnStyles.Add(new(SizeType.AutoSize));
        bar.Controls.Add(left); bar.Controls.Add(mark);
        return Page("健康診断", _checks, _board, bar);
    }

    private static readonly double[] FpsChoices = [0, 60, 120, 144, 240];
    private static readonly NetworkMode[] NetChoices = [NetworkMode.Active, NetworkMode.Passive, NetworkMode.Off];

    /// <summary>どのタブからでも変えられる、fps の基準とネットワークの選択欄。タブ見出しの右側に重ねる。</summary>
    private void BuildChoices()
    {
        ComboBox Add(string name, int width, IEnumerable<string> items, int selected, Action<int> changed)
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width, Font = Theme.Small, Margin = new(0, 2, 0, 0), AccessibleName = name };
            c.Items.AddRange(items.ToArray<object>()); c.SelectedIndex = Math.Max(0, selected);
            c.SelectionChangeCommitted += (_, _) =>
            {
                changed(c.SelectedIndex); _mon.Acks.Clear(); _mon.ReloadSettings(); SaveSettings();
                _tabs.Focus(); RefreshUi(); // 選んだ後のホイール操作で、値が変わらないようにする
            };
            _choices.Controls.Add(new Label { Text = name, AutoSize = true, Font = Theme.Small, Margin = new(10, 6, 4, 0) }); _choices.Controls.Add(c);
            return c;
        }
        var fps = FpsChoices.Contains(_settings.TargetFps) ? FpsChoices : [.. FpsChoices, _settings.TargetFps]; // settings.json で決めた値も残す
        Add("fps の基準", 130, fps.Select(f => f > 0 ? $"{f:0}fps" : "モニターに合わせる"), Array.IndexOf(fps, _settings.TargetFps), i => _settings.TargetFps = fps[i]);
        Add("ネットワーク監視", 190, NetChoices.Select(Profile.ModeText), Array.IndexOf(NetChoices, _settings.Network), i => _settings.Network = NetChoices[i]);
        void Place() { if (_tabs.TabCount > 0) _choices.Location = new(ClientSize.Width - _choices.Width - LogicalToDeviceUnits(6), Math.Max(0, (_tabs.GetTabRect(0).Bottom - _choices.Height) / 2)); }
        Layout += (_, _) => Place(); _choices.SizeChanged += (_, _) => Place(); Shown += (_, _) => Place();
    }

    private void ToggleAck(CheckResult r)
    {
        if (r.Level < Level.Warn) return;
        if (_mon.Acks.Has(r)) _mon.Acks.Remove(r); else _mon.Acks.Add(r, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        _checks.SelectedItems.Clear(); RefreshUi();
    }

    private TabPage EventsPage()
    {
        _showPast.CheckedChanged += (_, _) => RefreshUi();
        return Page("イベント", _events, Bar(_showPast, Btn("直前30分を書き出す", () => Run("書き出しました", () => _mon.SaveBlackBox()))));
    }

    private TabPage NetPage()
    {
        _pingTarget.Text = _settings.PingTarget ?? "";
        return Page("ネットワーク", _netGrid, Bar(Head("外部の確認先"), _pingTarget, Btn("設定", SetPingTarget)), Bar(_netHead));
    }

    private void SetPingTarget()
    {
        string t = _pingTarget.Text.Trim();
        if (!PingProvider.IsValidTarget(t)) { MessageBox.Show(this, "ホスト名か IP アドレスだけを入力してください。\n例: www.example.jp", "Lag-Tech"); return; }
        if (t.Length > 0 && MessageBox.Show(this, $"「アクティブ監視」の間、{t} へ毎秒1回 ping を送ります。\n送るのは接続の確認だけで、診断の内容は送りません。", "外部の確認先", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
        _settings.PingTarget = t; _mon.ReloadSettings(); SaveSettings();
    }

    private void RefreshNet(List<CheckResult> r)
    {
        var mode = _mon.Profile.Network.Mode; var (place, text) = _mon.Locate();
        _pingTarget.Enabled = mode == NetworkMode.Active;
        _netHead.Text = place != LagPlace.None ? "疑わしい場所: " + text : mode switch
        {
            NetworkMode.Active => "直近30秒に問題は見当たりません", NetworkMode.Off => "ネットワークを監視していません（右上の「ネットワーク監視」で変えられます）",
            _ => "通信を発生させずに監視中（ping を使うには、右上の「ネットワーク監視」で「アクティブ監視」を選びます）",
        };
        _netHead.ForeColor = place == LagPlace.None ? Theme.Text : Theme.Of(Level.Warn);
        _netGrid.SetRows(r.Where(x => x.Category == "ネットワーク").Select(x => new Grid.Row([x.Level.Mark(), x.Item, x.Value, x.Advice], x.Level)));
    }

    private TabPage PadsPage() => Page("コントローラー", _pads, Bar(Btn("再確認", _mon.NotifyDevicesChanged)));
    private TabPage ReadyPage() => Page("開場前チェック", _ready, Bar(Btn("チェックして保存", RunReady), _readyHead));
    private TabPage FleetPage() => Page("全台比較", _fleet, Bar(Btn("保存先から読み込む", () => LoadFleet(_settings.ChecksDir)), Btn("フォルダを選ぶ", () => { if (PickFolder("診断ファイル（check-*.json）のあるフォルダ") is { } d) LoadFleet(d); }), _fleetHead));

    private TabPage SettingsPage()
    {
        _station.Text = _settings.Station(_mon.Machine);
        _station.Leave += (_, _) => { if (_station.Text.Trim() == _settings.Station(_mon.Machine)) return; _settings.Stations[_mon.Machine.Key] = _station.Text.Trim(); SaveSettings(); };
        _dataDir.Text = _settings.DataDir;
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new(16), AutoScroll = true };
        t.ColumnStyles.Add(new(SizeType.AutoSize)); t.ColumnStyles.Add(new(SizeType.Percent, 100));
        void Row(string name, params Control[] c)
        {
            var f = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true }; f.Controls.AddRange(c);
            t.Controls.Add(new Label { Text = name, AutoSize = true, Font = Theme.Bold, Margin = new(3, 10, 24, 14) }); t.Controls.Add(f);
        }
        Label Note(string s) => new() { Text = s, AutoSize = true, ForeColor = Theme.Sub, Font = Theme.Small, Margin = new(6, 10, 3, 3) };
        Row("台番号", _station, Note("全台比較で使います。例: 12"));
        Row("記録の保存先", _dataDir, Btn("変更", ChangeDataDir), Btn("EXE と同じ場所に戻す", () => SetDataDir(null)));
        Row("電源プラン", PlanControls());
        Row("音声の自動復帰", AudioReturnControls());
        Row("ショートカットキー", HotkeyControls());
        Row("返却前の後片付け", Btn("後片付けを始める", CleanupAll), Note("設定を戻し、記録をコピーして、本体の記録を消します"));
        Row("この起動", Note($"{_mon.Boot.StartedUtc.ToLocalTime():M/d HH:mm:ss} {_mon.Boot.TypeText}"));
        Row("Lag-Tech の終了", Btn("完全に終了する", Quit), Note("監視と記録も止まります。× は画面を閉じるだけで、監視は続きます"));
        t.RowStyles.Clear(); for (int i = 0; i < 8; i++) t.RowStyles.Add(new(SizeType.AutoSize));
        t.Controls.Add(new Label { AutoSize = true });
        return Page("設定", t);
    }

    private static readonly PowerPlan[] PlanChoices = [PowerPlan.HighPerformance, PowerPlan.Balanced, PowerPlan.UltimatePerformance, PowerPlan.KeepCurrent];

    private Control[] PlanControls()
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200, Font = Theme.Body, Margin = new(3, 7, 3, 3) };
        c.Items.AddRange(PlanChoices.Select(Profile.PlanText).ToArray<object>()); c.SelectedIndex = Math.Max(0, Array.IndexOf(PlanChoices, _settings.PowerPlan));
        c.SelectionChangeCommitted += (_, _) => { _settings.PowerPlan = PlanChoices[c.SelectedIndex]; _mon.ReloadSettings(); SaveSettings(); };
        return [c, new Label { Text = "一括適用と健康診断で使います。選んだだけでは変わりません", AutoSize = true, ForeColor = Theme.Sub, Font = Theme.Small, Margin = new(6, 10, 3, 3) }];
    }

    private Control[] HotkeyControls()
    {
        const string Help = "欄を押してから、新しいキーを押します（Delete で「なし」、Esc で中止）";
        var note = new Label { Text = Help, AutoSize = true, ForeColor = Theme.Sub, Font = Theme.Small, Margin = new(6, 6, 3, 3) };
        void Say(string? error) { note.Text = error ?? Help; note.ForeColor = error is null ? Theme.Sub : Theme.Of(Level.Warn); }
        HotkeyBox Box(int id, Func<string> get, Func<string> other, Action<string> set)
        {
            var b = new HotkeyBox { Value = get(), Margin = new(3, 6, 14, 3) };
            b.Capturing += on => { if (on) { Say(null); ReleaseHotkeys(); } else if (!_exit) RegisterHotkeys(); }; // 今のキーを押しても、画面が隠れないようにする
            b.Pressed += text =>
            {
                if (text is null) { Say(Hotkey.Rule); return; }
                if (text.Length > 0 && text == other()) { Say($"{text} は、もう一方で使っています"); return; }
                if (!RegisterHotkey(id, text)) { Say($"{text} は、ほかのソフトが使っています"); return; }
                b.Value = text; set(text); SaveSettings(); RefreshUi();
            };
            return b;
        }
        var show = Box(HkShow, () => _settings.ShowHotkey, () => _settings.MarkerHotkey, v => _settings.ShowHotkey = v);
        var mark = Box(HkMark, () => _settings.MarkerHotkey, () => _settings.ShowHotkey, v => _settings.MarkerHotkey = v);
        var reset = Btn("初期値に戻す", () =>
        {
            var d = new AppSettings(); Say(null);
            show.Value = _settings.ShowHotkey = d.ShowHotkey; mark.Value = _settings.MarkerHotkey = d.MarkerHotkey;
            RegisterHotkeys(); SaveSettings(); RefreshUi();
        });
        Label Name(string s) => new() { Text = s, AutoSize = true, Margin = new(3, 9, 3, 3) };
        return [Name("画面の出し入れ"), show, Name("今ラグった！"), mark, reset, note];
    }

    private Control[] AudioReturnControls()
    {
        var a = _mon.Profile.Audio;
        var on = new CheckBox { Text = "出力先が変わったら、約5秒後に戻す", AutoSize = true, Checked = a.AutoReturnOutput, Margin = new(3, 9, 12, 3) };
        var device = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 380, Font = Theme.Body, Margin = new(3, 7, 3, 3) };
        void Fill(string select)
        {
            var names = _mon.State.Audio.Where(d => d.IsOutput && !Diagnosis.IsControllerAudio(d.Name, _mon.Profile)).Select(d => d.Name).ToList();
            if (select.Length > 0 && !names.Contains(select)) names.Insert(0, select); // 今つながっていない機器も選択を残す
            device.Items.Clear(); device.Items.AddRange(names.ToArray<object>());
            if (select.Length > 0) device.SelectedItem = select;
        }
        Fill(a.PreferredOutputDeviceMatch);
        device.DropDown += (_, _) => Fill(device.SelectedItem as string ?? "");
        void Save()
        {
            string name = device.SelectedItem as string ?? "";
            if (on.Checked && name.Length == 0) { on.Checked = false; MessageBox.Show(this, "先に、戻す先の機器を選んでください。", "Lag-Tech"); return; }
            _mon.SetAudioReturn(on.Checked, name); SaveSettings();
        }
        on.Click += (_, _) => Save(); device.SelectionChangeCommitted += (_, _) => Save();
        return [device, on];
    }
}
