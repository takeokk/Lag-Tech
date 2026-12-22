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
}
