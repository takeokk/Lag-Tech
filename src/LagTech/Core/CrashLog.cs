namespace LagTech.Core;

/// <summary>想定外のエラーを記録の保存先へ残す。他の人のPCで落ちても、後から原因を調べられるようにする。</summary>
public static class CrashLog
{
    private static readonly HashSet<string> Written = [];
    private static readonly Lock Gate = new();

    /// <summary>同じ種類のエラーは、1回の起動につき1つだけ書く。</summary>
    /// <returns>書いたファイル。書かなかったときは null</returns>
    public static string? Write(string dataDir, string where, Exception e)
    {
        lock (Gate)
        {
            if (Written.Count >= 20 || !Written.Add($"{where}/{e.GetType()}/{e.StackTrace}")) return null;
            try
            {
                Directory.CreateDirectory(dataDir);
                string path = Path.Combine(dataDir, $"crash-{DateTime.Now:yyyyMMdd-HHmmss}-{Written.Count}.txt");
                File.WriteAllText(path, $"Lag-Tech {Application.ProductVersion.Split('+')[0]} / {Environment.OSVersion.VersionString}\n{DateTime.Now:yyyy-MM-dd HH:mm:ss} {where}\n\n{e}\n");
                return path;
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return null; }
        }
    }
}
