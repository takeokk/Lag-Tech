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
        return Page("健康診断", _checks, _board, Bar(Btn("今ラグった", Mark), Btn("プロファイルの設定を一括適用", ApplyAll), _undo, _ackAll, Btn("再確認", _mon.RefreshAll)));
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
        _pingTarget.Text = _settings.PingTarget ?? _mon.Profile.Network.ExternalPingTarget;
        return Page("ネットワーク", _netGrid, Bar(Head("外部の確認先"), _pingTarget, Btn("設定", SetPingTarget)), Bar(_netHead));
    }

    private void SetPingTarget()
    {
        string t = _pingTarget.Text.Trim();
        if (!PingProvider.IsValidTarget(t)) { MessageBox.Show(this, "ホスト名か IP アドレスだけを入力してください。\n例: www.example.jp", "Lag-Tech"); return; }
        if (t.Length > 0 && MessageBox.Show(this, $"オンライン用プロファイルの使用中、{t} へ毎秒1回 ping を送ります。\n送るのは接続の確認だけで、診断の内容は送りません。", "外部の確認先", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
        _settings.PingTarget = t; SaveSettings();
    }

    private void RefreshNet(List<CheckResult> r)
    {
        var mode = _mon.Profile.Network.Mode; var (place, text) = _mon.Locate();
        _pingTarget.Enabled = mode == NetworkMode.Active;
        _netHead.Text = place != LagPlace.None ? "疑わしい場所: " + text : mode switch
        {
            NetworkMode.Active => "直近30秒に問題は見当たりません", NetworkMode.Off => "このプロファイルではネットワークを監視しません",
            _ => "通信を発生させずに監視中（ping を使うには、設定タブでオンライン用のプロファイルを選びます）",
        };
        _netHead.ForeColor = place == LagPlace.None ? Theme.Text : Theme.Of(Level.Warn);
        _netGrid.SetRows(r.Where(x => x.Category == "ネットワーク").Select(x => new Grid.Row([x.Level.Mark(), x.Item, x.Value, x.Advice], x.Level)));
    }

    private TabPage PadsPage() => Page("コントローラー", _pads, Bar(Btn("再確認", _mon.NotifyDevicesChanged)));
    private TabPage ReadyPage() => Page("開場前チェック", _ready, Bar(Btn("チェックして保存", RunReady), _readyHead));
    private TabPage FleetPage() => Page("全台比較", _fleet, Bar(Btn("保存先から読み込む", () => LoadFleet(_settings.ChecksDir)), Btn("フォルダを選ぶ", () => { if (PickFolder("診断ファイル（check-*.json）のあるフォルダ") is { } d) LoadFleet(d); }), _fleetHead));

    private TabPage SettingsPage(Profile current)
    {
        var profile = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 320, Font = Theme.Body };
        profile.Items.AddRange(_profiles.Select(p => (object)p.ProfileName).ToArray()); profile.SelectedIndex = _profiles.IndexOf(current);
        profile.SelectedIndexChanged += (_, _) => { var p = _profiles[profile.SelectedIndex]; _mon.Acks.Clear(); _mon.Profile = p; _reloadAudio?.Invoke(); if (_settings.PingTarget is null) _pingTarget.Text = p.Network.ExternalPingTarget; _settings.Profile = p.ProfileName; SaveSettings(); RegisterHotkeys(); };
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
        Row("プロファイル", profile);
        Row("台番号", _station, Note("全台比較で使います。例: 12"));
        Row("記録の保存先", _dataDir, Btn("変更", ChangeDataDir), Btn("EXE と同じ場所に戻す", () => SetDataDir(null)));
        Row("音声の自動復帰", AudioReturnControls());
        Row("返却前の後片付け", Btn("後片付けを始める", CleanupAll), Note("設定を戻し、記録をコピーして、本体の記録を消します"));
        Row("この起動", Note($"{_mon.Boot.StartedUtc.ToLocalTime():M/d HH:mm:ss} {_mon.Boot.TypeText}"));
        Row("Lag-Tech の終了", Btn("完全に終了する", Quit), Note("監視と記録も止まります。× は画面を閉じるだけで、監視は続きます"));
        t.RowStyles.Clear(); for (int i = 0; i < 7; i++) t.RowStyles.Add(new(SizeType.AutoSize));
        t.Controls.Add(new Label { AutoSize = true });
        return Page("設定", t);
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
        _reloadAudio = () => { on.Checked = _mon.Profile.Audio.AutoReturnOutput; Fill(_mon.Profile.Audio.PreferredOutputDeviceMatch); };
        return [device, on];
    }
}
