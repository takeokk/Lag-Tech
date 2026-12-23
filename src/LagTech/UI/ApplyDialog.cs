using LagTech.Actions;
using LagTech.Profiles;

namespace LagTech.UI;

/// <summary>基本ゲーミング設定のうち、適用するものを選ぶウィンドウ。変更が必要なものだけを、最初から選んでおく。</summary>
internal sealed class ApplyDialog : Form
{
    private readonly List<(CheckBox box, ApplyItem item)> _boxes = [];
    private readonly CheckBox _all = new() { Text = "すべて選ぶ", AutoSize = true, AutoCheck = false, Font = Theme.Bold, Margin = new(3, 3, 3, 10) };
    private readonly Button _ok = new() { Text = "適用", AutoSize = true, DialogResult = DialogResult.OK, Padding = new(12, 2, 12, 2) };

    public ApplyItem Selected => _boxes.Where(b => b.box.Checked).Aggregate(ApplyItem.None, (a, b) => a | b.item);

    public ApplyDialog(IReadOnlyList<ApplyOption> options)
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
        foreach (var o in options)
        {
            var box = new CheckBox { Text = o.Title, AutoSize = true, Checked = o.Needed, Enabled = o.Needed, Margin = new(20, 4, 24, 4) };
            box.CheckedChanged += (_, _) => Sync();
            t.Controls.Add(box); t.Controls.Add(Note(o.Current, new(3, 7, 3, 3)));
            _boxes.Add((box, o.Item));
        }
        Wide(Note("変更前の値を保存し、「設定を元に戻す」で戻せます（音声の切り替えを除く）。", new(3, 14, 3, 12)));
        var cancel = new Button { Text = "キャンセル", AutoSize = true, DialogResult = DialogResult.Cancel, Padding = new(8, 2, 8, 2) };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Anchor = AnchorStyles.Right, Margin = Padding.Empty };
        buttons.Controls.AddRange([cancel, _ok]); Wide(buttons);
        Controls.Add(t); AcceptButton = _ok; CancelButton = cancel;

        _all.Click += (_, _) => { bool on = _all.CheckState != CheckState.Checked; foreach (var (b, _) in _boxes) if (b.Enabled) b.Checked = on; };
        Sync();
        ResumeLayout(false); PerformLayout();
    }

    private void Sync()
    {
        int can = _boxes.Count(b => b.box.Enabled), on = _boxes.Count(b => b.box.Checked);
        _all.Enabled = can > 0; _all.CheckState = on == 0 ? CheckState.Unchecked : on == can ? CheckState.Checked : CheckState.Indeterminate;
        _ok.Enabled = on > 0;
        if (can == 0) _all.Text = "変更が必要な設定はありません";
    }
}
