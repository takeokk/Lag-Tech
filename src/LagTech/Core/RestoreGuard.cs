using LagTech.Providers;

namespace LagTech.Core;

/// <summary>
/// 再起動で本体が元に戻る PC（復元ソフト等）を、製品名に頼らず見つける。
/// 本体と保存先（USB メモリ等）の両方に目印を置き、再起動後に本体側だけ消えていれば「復元が働いている」と判定する。
/// </summary>
public static class RestoreGuard
{
    /// <param name="Id">保存先ごとに固定。同じPCに複数の Lag-Tech があっても混ざらない</param>
    /// <param name="Stamp">起動のたびに変わる値</param>
    public sealed record Canary(string Id, string BootId, string? Stamp);
#if DEV
    private const string Folder = "LagTech-Dev";
#else
    private const string Folder = "LagTech";
#endif
    public static string LocalDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Folder);

    public static bool CheckAndMark(string machineDir, string bootId, string? localDir = null)
    {
        string saved = Path.Combine(machineDir, "canary.json"); var s = Json.Load<Canary>(saved);
        string id = s?.Id is { Length: 32 } x && x.All(char.IsAsciiHexDigitLower) ? x : Guid.NewGuid().ToString("N");
        string local = Path.Combine(localDir ?? LocalDir, $"canary-{id}.json"); var l = Json.Load<Canary>(local);
        bool restored = IsRestored(l, s, bootId);
        try
        {
            var c = new Canary(id, bootId, Guid.NewGuid().ToString("N"));
            Json.Save(local, c); Json.Save(saved, c);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return restored;
    }

    internal static bool IsRestored(Canary? local, Canary? saved, string bootId) =>
        saved?.Stamp is not null && saved.BootId != bootId && local?.Stamp != saved.Stamp;
}
