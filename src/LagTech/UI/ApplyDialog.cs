using LagTech.Actions;
using LagTech.Profiles;
using LagTech.Providers;

namespace LagTech.UI;

/// <summary>基本ゲーミング設定のうち、適用するものを選ぶウィンドウ。変更が必要なものだけを、最初から選んでおく。</summary>
internal sealed class ApplyDialog : Form
{
    private readonly List<(CheckBox box, ApplyItem item)> _boxes = [];
    private readonly CheckBox _all = new() { Text = "すべて選ぶ", AutoSize = true, AutoCheck = false, Font = Theme.Bold, Margin = new(3, 3, 3, 10) };
    private readonly Button _ok = new() { Text = "適用", AutoSize = true, DialogResult = DialogResult.OK, Padding = new(12, 2, 12, 2) };

    public ApplyItem Selected => _boxes.Where(b => b.box.Checked).Aggregate(ApplyItem.None, (a, b) => a | b.item);

    private RateChange? _rate;
    /// <summary>選んだリフレッシュレート。変えないなら null</summary>
    public RateChange? Rate => Selected.HasFlag(ApplyItem.RefreshRate) ? _rate : null;

    /// <param name="maxHeight">高さの上限。0 なら画面に合わせる（表示の確認用）</param>
    public ApplyDialog(IReadOnlyList<ApplyOption> options, int maxHeight = 0)
    {
        SuspendLayout();
        AutoScaleDimensions = new(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        Text = Profile.Name + "の一括適用"; Font = Theme.Body; BackColor = Theme.Back; FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false; StartPosition = FormStartPosition.CenterParent; AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var t = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Padding = new(20, 16, 20, 12), Dock = DockStyle.Fill };
        void Wide(Control c) { t.Controls.Add(c); t.SetColumnSpan(c, 2); }
        Label Note(string s, Padding margin) => new() { Text = s, AutoSize = true, ForeColor = Theme.Sub, Font = Theme.Small, MaximumSize = new(560, 0), Margin = margin };
        Wide(new Label { Text = "適用する設定を選んでください。", AutoSize = true, Margin = new(3, 0, 3, 12) });
        Wide(_all);
        // 項目が多いので、画面が低いPCでは項目の部分だけをスクロールさせ、「適用」が画面の外に出ないようにする
        var list = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Margin = Padding.Empty };
        var scroll = new Panel { AutoScroll = true, Margin = Padding.Empty };
        scroll.Controls.Add(list); Wide(scroll);
        foreach (var o in options)
        {
            var box = new CheckBox { Text = o.Title, AutoSize = true, Checked = o.Needed && !o.Optional, Enabled = o.Needed && o.Rates is null, Margin = new(20, 3, 24, 3) };
            box.CheckedChanged += (_, _) => Sync();
            list.Controls.Add(box); list.Controls.Add(o.Rates is { } rates ? RatePicker(box, rates) : Note(o.Current, new(3, 6, 3, 2)));
            if (o.Note.Length > 0) { var n = Note(o.Note, new(40, 0, 3, 6)); list.Controls.Add(n); list.SetColumnSpan(n, 2); }
            _boxes.Add((box, o.Item));
        }
        Wide(Note("変更前の値を保存し、「設定を元に戻す」で戻せます（音声の切り替えを除く）。", new(3, 14, 3, 12)));
        var cancel = new Button { Text = "キャンセル", AutoSize = true, DialogResult = DialogResult.Cancel, Padding = new(8, 2, 8, 2) };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Anchor = AnchorStyles.Right, Margin = Padding.Empty };
        buttons.Controls.AddRange([cancel, _ok]); Wide(buttons);
        Controls.Add(t); AcceptButton = _ok; CancelButton = cancel;

        _all.Click += (_, _) => { bool on = _all.CheckState != CheckState.Checked; foreach (var (b, _) in _boxes) if (b.Enabled) b.Checked = on; };
        Sync();
        Load += (_, _) =>
        {
            var area = Screen.FromControl(Owner ?? this).WorkingArea; scroll.Size = list.Size; PerformLayout();
            int over = Height - (maxHeight > 0 ? maxHeight : area.Height - 20);
            if (over > 0) scroll.Size = new(list.Width + SystemInformation.VerticalScrollBarWidth, Math.Max(100, list.Height - over));
            PerformLayout(); Location = new(area.X + (area.Width - Width) / 2, area.Y + Math.Max(0, (area.Height - Height) / 2));
        };
        ResumeLayout(false); PerformLayout();
    }

    /// <summary>今と違う値を選んだときだけ、項目を選べるようにする。</summary>
    private ComboBox RatePicker(CheckBox box, RefreshRates rates)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150, Font = Theme.Small, Margin = new(3, 2, 3, 2), AccessibleName = box.Text };
        foreach (int hz in rates.Choices) c.Items.Add(hz == rates.Now ? $"{hz}Hz（今）" : $"{hz}Hz");
        c.SelectedIndex = rates.Choices.ToList().IndexOf(rates.Now);
        c.MouseWheel += (_, e) => ((HandledMouseEventArgs)e).Handled = true; // 一覧をスクロールするつもりの操作で変えない
        c.SelectedIndexChanged += (_, _) =>
        {
            int hz = rates.Choices[c.SelectedIndex]; bool change = hz != rates.Now;
            _rate = change ? new(rates.Device, rates.Now, hz) : null; box.Enabled = change; box.Checked = change; Sync();
        };
        return c;
    }

    private void Sync()
    {
        int can = _boxes.Count(b => b.box.Enabled), on = _boxes.Count(b => b.box.Checked);
        _all.Enabled = can > 0; _all.CheckState = on == 0 ? CheckState.Unchecked : on == can ? CheckState.Checked : CheckState.Indeterminate;
        _ok.Enabled = on > 0;
        _all.Text = can == 0 ? "変更が必要な設定はありません" : "すべて選ぶ";
    }
}
