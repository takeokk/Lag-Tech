namespace LagTech.UI;

/// <summary>「Ctrl+Shift+L」のような表記を RegisterHotKey の値に変える。</summary>
internal static class Hotkey
{
    public static bool TryParse(string text, out uint mod, out uint key)
    {
        mod = 0; key = 0;
        foreach (var part in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            switch (part.ToLowerInvariant())
            {
                case "ctrl": mod |= 2; break;
                case "shift": mod |= 4; break;
                case "alt": mod |= 1; break;
                default:
                    if (key != 0) return false;
                    if (part.Length == 1 && char.IsAsciiLetterOrDigit(part[0])) key = char.ToUpperInvariant(part[0]);
                    else if (part.Length is 2 or 3 && part[0] is 'F' or 'f' && int.TryParse(part[1..], out int n) && n is >= 1 and <= 11) key = (uint)(0x70 + n - 1); // F12 は Windows のデバッガー用
                    else return false;
                    break;
            }
        return key != 0 && mod != 0;
    }

    public const string Rule = "Ctrl・Shift・Alt のうち2つ以上と英数字、または1つ以上と F1〜F11 を組み合わせてください";

    /// <summary>
    /// 押されたキーを表記に変える。使えない組み合わせは null。
    /// 登録したキーはほかのソフトに届かなくなるため、Ctrl+C のような普段使う組み合わせは受け付けない。
    /// </summary>
    public static string? FromKeys(Keys k)
    {
        var code = k & Keys.KeyCode; var parts = new List<string>(4);
        if ((k & Keys.Control) != 0) parts.Add("Ctrl");
        if ((k & Keys.Shift) != 0) parts.Add("Shift");
        if ((k & Keys.Alt) != 0) parts.Add("Alt");
        bool function = code is >= Keys.F1 and <= Keys.F11, letter = code is >= Keys.A and <= Keys.Z or >= Keys.D0 and <= Keys.D9;
        if (k == (Keys.Alt | Keys.F4) || !(function ? parts.Count >= 1 : letter && parts.Count >= 2)) return null;
        parts.Add(function ? code.ToString() : ((char)code).ToString());
        return string.Join("+", parts);
    }

    public static string Show(string text) => text.Length == 0 ? "なし" : text;
}

/// <summary>クリックしてからキーを押すと、その組み合わせを受け取る欄。</summary>
internal sealed class HotkeyBox : TextBox
{
    private string _value = "";
    public HotkeyBox() { ReadOnly = true; ShortcutsEnabled = false; TabStop = false; ImeMode = ImeMode.Disable; BackColor = Color.White; Cursor = Cursors.Hand; TextAlign = HorizontalAlignment.Center; Font = Theme.Body; Width = 190; }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Value { get => _value; set { _value = value; if (!Focused) Text = Hotkey.Show(value); } }

    /// <summary>入力を待っている間は true。</summary>
    public event Action<bool>? Capturing;
    /// <summary>押された組み合わせ。使えないときは null、使わないときは空</summary>
    public event Action<string?>? Pressed;

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Text = "キーを押してください"; BackColor = Theme.Tint(Core.Level.Warn); Capturing?.Invoke(true); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Text = Hotkey.Show(_value); BackColor = Color.White; Capturing?.Invoke(false); }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        var code = keyData & Keys.KeyCode;
        if (code is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin) return true; // 組み合わせの途中
        if (keyData == Keys.Escape) Done();
        else if (keyData is Keys.Delete or Keys.Back) { Pressed?.Invoke(""); Done(); }
        else if (Hotkey.FromKeys(keyData) is { } text) { Pressed?.Invoke(text); Done(); }
        else Pressed?.Invoke(null);
        return true;
    }

    private void Done() { if (FindForm() is { } f) f.ActiveControl = null; }
}
