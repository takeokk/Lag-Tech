using LagTech.Providers;

namespace LagTech.UI;

/// <summary>
/// リフレッシュレートを一時的に変え、映っているかを確かめるウィンドウ。
/// 画面が映らなくなっても操作なしで戻るように、返事がなければ元の値にする。
/// </summary>
internal sealed class RateConfirm : Form
{
    private const int Seconds = 15;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };

    /// <summary>変更を続けてよければ true。false なら、画面は元の値に戻してある。</summary>
    public static bool Try(IWin32Window owner, RateChange c)
    {
        if (!DisplayProvider.SetRate(c.Device, c.Hz, false))
        {
            MessageBox.Show(owner, $"{c.Hz}Hz に変更できませんでした。リフレッシュレートは変えずに、ほかの設定を適用します。", "リフレッシュレート", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        bool keep = false;
        try { using var d = new RateConfirm(c); keep = d.ShowDialog(owner) == DialogResult.OK; }
        finally { if (!keep) DisplayProvider.SetRate(c.Device, c.Before, false); }
        return keep;
    }

    internal RateConfirm(RateChange c)
    {
        SuspendLayout();
        AutoScaleDimensions = new(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        Text = "リフレッシュレートの確認"; Font = Theme.Body; BackColor = Theme.Back; FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false; TopMost = true; StartPosition = FormStartPosition.CenterScreen; AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        int left = Seconds; string Count() => $"あと {left} 秒で {c.Before}Hz に戻ります。";
        var count = new Label { Text = Count(), AutoSize = true, ForeColor = Theme.Sub, Margin = new(3, 0, 3, 14) };
        var keep = new Button { Text = "このまま使う", AutoSize = true, DialogResult = DialogResult.OK, Padding = new(12, 2, 12, 2) };
        var back = new Button { Text = "元に戻す", AutoSize = true, DialogResult = DialogResult.Cancel, Padding = new(8, 2, 8, 2) };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Anchor = AnchorStyles.Right, Margin = Padding.Empty };
        buttons.Controls.AddRange([back, keep]);
        var t = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Padding = new(20, 16, 20, 12), Dock = DockStyle.Fill };
        t.Controls.AddRange([new Label { Text = $"{c.Hz}Hz に変えました。画面は正しく映っていますか？", AutoSize = true, Margin = new(3, 0, 3, 8) }, count, buttons]);
        Controls.Add(t); CancelButton = back; ActiveControl = back;
        _timer.Tick += (_, _) => { if (--left <= 0) DialogResult = DialogResult.Cancel; else count.Text = Count(); };
        Shown += (_, _) => _timer.Start();
        ResumeLayout(false); PerformLayout();
    }

    protected override void Dispose(bool disposing) { if (disposing) _timer.Dispose(); base.Dispose(disposing); }
}
