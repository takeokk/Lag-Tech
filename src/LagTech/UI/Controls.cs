using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using LagTech.Core;

namespace LagTech.UI;

internal static class Theme
{
    public static readonly Color Back = Color.FromArgb(245, 246, 248), Text = Color.FromArgb(28, 32, 38), Sub = Color.FromArgb(96, 104, 115), Line = Color.FromArgb(218, 222, 228);
    public static readonly Font Body = new("Yu Gothic UI", 10f), Bold = new("Yu Gothic UI", 10f, FontStyle.Bold), Big = new("Yu Gothic UI", 20f, FontStyle.Bold), Small = new("Yu Gothic UI", 9f);
    public static Color Of(Level l) => l switch { Level.Ok => Color.FromArgb(22, 128, 72), Level.Info => Color.FromArgb(70, 88, 112), Level.Warn => Color.FromArgb(176, 104, 0), _ => Color.FromArgb(196, 32, 38) };
    public static Color Tint(Level l) => l switch { Level.Ok => Color.White, Level.Info => Color.White, Level.Warn => Color.FromArgb(255, 246, 224), _ => Color.FromArgb(255, 232, 232) };
}

/// <summary>全体の判定と、カテゴリ別の状態を並べた帯。色だけに頼らず文字でも示す。</summary>
internal sealed class HealthBoard : Control
{
    private List<CheckResult> _results = []; private Func<string, string> _headline = _ => "";
    private string _signature = ""; private int _acked;
    public HealthBoard() { DoubleBuffered = true; ResizeRedraw = true; Height = 190; Dock = DockStyle.Top; }

    /// <param name="acked">確認済みの件数。r では「参考」に下げて渡す</param>
    /// <param name="headline">分類名の下に出す短い値</param>
    public void Set(List<CheckResult> r, int acked, Func<string, string> headline)
    {
        string sig = string.Join("|", r.Select(x => $"{x.Category}{(int)x.Level}{(x.Level >= Level.Warn ? x.Item + x.Value : "")}")) + acked + string.Join("|", r.Select(x => x.Category).Distinct().Select(headline));
        _results = r; _headline = headline; _acked = acked;
        if (sig == _signature) return;
        _signature = sig; Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Theme.Back);
        float k = DeviceDpi / 96f; int pad = (int)(12 * k), bannerH = (int)(66 * k);
        var worst = Diagnosis.Worst(_results); int bad = _results.Count(x => x.Level == Level.Bad), warn = _results.Count(x => x.Level == Level.Warn);
        var shown = worst == Level.Info ? Level.Ok : worst;
        var banner = new Rectangle(pad, pad, Width - pad * 2, bannerH);
        using (var b = new SolidBrush(Theme.Of(shown))) g.FillRectangle(b, banner);
        string head = _results.Count == 0 ? "計測を始めています" : shown switch { Level.Ok => "正常", Level.Warn => $"注意 {warn}件", _ => $"異常 {bad}件" + (warn > 0 ? $"・注意 {warn}件" : "") } + (_acked > 0 ? $"（確認済み {_acked}件）" : "");
        var top = _results.Where(x => x.Level >= Level.Warn).MaxBy(x => x.Level);
        TextRenderer.DrawText(g, head, Theme.Big, new Rectangle(banner.X + pad, banner.Y, top is null ? banner.Width - pad : banner.Width * 3 / 5, bannerH), Color.White, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        if (top is not null) TextRenderer.DrawText(g, $"{top.Category}: {top.Item}\n{top.Value}", Theme.Bold, new Rectangle(banner.X + banner.Width * 3 / 5, banner.Y, banner.Width * 2 / 5 - pad, bannerH), Color.White, TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.EndEllipsis);

        var cats = _results.GroupBy(x => x.Category).Select(c => (c.Key, L: c.Max(x => x.Level))).ToList();
        if (cats.Count == 0) return;
        int y0 = banner.Bottom + pad, gap = (int)(6 * k), cols = (cats.Count + 1) / 2, w = (Width - pad * 2 - gap * (cols - 1)) / cols, h = (Height - y0 - gap * 2) / 2;
        using var line = new Pen(Theme.Line);
        for (int i = 0; i < cats.Count; i++)
        {
            var (name, l) = cats[i];
            var r = new Rectangle(pad + i % cols * (w + gap), y0 + i / cols * (h + gap), w, h);
            using (var b = new SolidBrush(Theme.Tint(l))) g.FillRectangle(b, r);
            g.DrawRectangle(line, r);
            string value = _headline(name); var area = new Rectangle(r.X + gap, r.Y, r.Width - gap - (int)(40 * k), r.Height);
            if (value.Length > 0) { var half = area with { Height = area.Height / 2 }; TextRenderer.DrawText(g, value, Theme.Bold, half with { Y = area.Y + half.Height }, Theme.Text, TextFormatFlags.Top | TextFormatFlags.EndEllipsis); area = half; }
            TextRenderer.DrawText(g, name, Theme.Small, area, Theme.Text, (value.Length > 0 ? TextFormatFlags.Bottom : TextFormatFlags.VerticalCenter) | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, l.Mark(), Theme.Bold, new Rectangle(r.X, r.Y, r.Width - gap, r.Height), Theme.Of(l), TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
        }
    }
}

/// <summary>ちらつかず、内容が変わったときだけ描き直す一覧。</summary>
internal sealed class Grid : ListView
{
    private List<string> _signs = [];
    private readonly int[] _weights;

    public Grid(params (string title, int weight)[] cols)
    {
        DoubleBuffered = true; View = View.Details; FullRowSelect = true; Dock = DockStyle.Fill; Font = Theme.Body; BorderStyle = BorderStyle.None; HeaderStyle = ColumnHeaderStyle.Nonclickable; ShowItemToolTips = true; MultiSelect = false;
        foreach (var (t, _) in cols) Columns.Add(t);
        _weights = cols.Select(c => c.weight).ToArray();
        SmallImageList = new ImageList { ImageSize = new Size(1, LogicalToDeviceUnits(26)) }; // 行の高さを確保する
    }

    /// <summary>クリックされた行と列。標準の MouseClick はカーソルの現在位置を返すため、Windows の通知から直接受け取る。</summary>
    public event Action<ListViewItem, int>? CellClick;

    protected override void WndProc(ref Message m)
    {
        const int ReflectNotify = 0x204E, NmClick = -2;
        base.WndProc(ref m);
        if (m.Msg != ReflectNotify || Marshal.ReadInt32(m.LParam, 16) != NmClick) return;
        int row = Marshal.ReadInt32(m.LParam, 24), col = Marshal.ReadInt32(m.LParam, 28); // NMITEMACTIVATE（64bit）
        if (row >= 0 && row < Items.Count) { var it = Items[row]; BeginInvoke(() => { if (!IsDisposed) CellClick?.Invoke(it, col); }); } // 通知の処理中に一覧を作り直さない
    }

    protected override void OnClientSizeChanged(EventArgs e)
    {
        base.OnClientSizeChanged(e);
        int total = _weights.Sum(), width = ClientSize.Width - 4;
        for (int i = 0; i < _weights.Length && i < Columns.Count; i++) Columns[i].Width = Math.Max(40, width * _weights[i] / total);
    }

    /// <summary>変わった行だけを書き換える。全部を作り直すと、スクロール位置が先頭に戻ってしまう。</summary>
    public void SetRows(IEnumerable<Row> rows)
    {
        var list = rows.ToList();
        var signs = list.Select(r => $"{string.Join("\t", r.Cells)}|{(int)r.Level}|{r.LevelColumn}|{r.Faded}").ToList();
        for (int i = 0; i < list.Count && i < Items.Count; i++) Items[i].Tag = list[i].Tag;
        if (signs.SequenceEqual(_signs)) return;
        BeginUpdate();
        while (Items.Count > list.Count) Items.RemoveAt(Items.Count - 1);
        for (int i = 0; i < list.Count; i++)
        {
            if (i >= Items.Count) Items.Add(Fill(new ListViewItem(new string[Columns.Count]) { UseItemStyleForSubItems = false }, list[i]));
            else if (signs[i] != _signs[i]) Fill(Items[i], list[i]);
        }
        _signs = signs;
        EndUpdate();
    }

    private static ListViewItem Fill(ListViewItem it, Row r)
    {
        it.Tag = r.Tag; it.ToolTipText = string.Join("\n", r.Cells.Where(c => c.Length > 0));
        var back = r.Faded ? Color.FromArgb(240, 241, 243) : Theme.Tint(r.Level);
        for (int i = 0; i < it.SubItems.Count; i++)
        {
            var c = it.SubItems[i]; string text = i < r.Cells.Length ? r.Cells[i] : "";
            if (c.Text != text) c.Text = text;
            c.BackColor = back; c.ForeColor = r.Faded ? Theme.Sub : i == r.LevelColumn ? Theme.Of(r.Level) : Theme.Text;
            c.Font = i == r.LevelColumn && !r.Faded ? Theme.Bold : Theme.Body;
        }
        return it;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) SmallImageList?.Dispose();
        base.Dispose(disposing);
    }

    public sealed record Row(string[] Cells, Level Level, int LevelColumn = 0, bool Faded = false, object? Tag = null);
}
