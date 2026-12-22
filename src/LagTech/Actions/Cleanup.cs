using System.Security.Cryptography;
using LagTech.Core;

namespace LagTech.Actions;

/// <summary>返却前の後片付け。記録のコピーを確認できた場合だけ、Lag-Tech が作ったファイルを消す。</summary>
public static class Cleanup
{
    /// <summary>dataDir が copyTo と違う場合にコピーと照合を行う。戻り値の ok が false なら何も削除していない。</summary>
    public static (bool ok, List<string> log) CopyLogs(string dataDir, string copyTo)
    {
        var log = new List<string>();
        try
        {
            int n = 0;
            foreach (var src in OwnFiles(dataDir))
            {
                string dst = Path.Combine(copyTo, Path.GetRelativePath(dataDir, src));
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(src, dst, true);
                if (!Hash(src).AsSpan().SequenceEqual(Hash(dst))) { log.Add($"失敗: {Path.GetFileName(src)} のコピーが一致しません"); return (false, log); }
                n++;
            }
            log.Add($"完了: 記録 {n}件をコピーし、内容の一致を確認");
            return (true, log);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Add("失敗: コピーできません（" + e.Message + "）"); return (false, log); }
    }

    public static List<string> DeleteLocal(string dataDir, string canaryDir)
    {
        var log = new List<string>(); int n = 0;
        try
        {
            foreach (var f in OwnFiles(dataDir).ToList()) { File.Delete(f); n++; }
            if (Directory.Exists(canaryDir)) foreach (var f in Directory.GetFiles(canaryDir, "canary*.json")) { File.Delete(f); n++; }
            foreach (var d in (Directory.Exists(dataDir) ? Directory.GetDirectories(dataDir) : []).Append(dataDir).Append(canaryDir))
                if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
            log.Add($"完了: 本体の記録 {n}件を削除");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Add("失敗: 一部を削除できません（" + e.Message + "）"); }
        return log;
    }

    /// <summary>Lag-Tech が作った名前のファイルだけを対象にし、同じ場所に置かれた他のファイルには触れない。</summary>
    public static IEnumerable<string> OwnFiles(string dataDir)
    {
        if (!Directory.Exists(dataDir)) yield break;
        foreach (var f in Directory.GetFiles(dataDir, "crash-*.txt")) yield return f;
        foreach (var d in Directory.GetDirectories(dataDir))
        {
            string name = Path.GetFileName(d);
            if (name == "checks") { foreach (var f in Directory.GetFiles(d, "check-*.json")) yield return f; continue; }
            if (name.Length != 10 || !name.All(char.IsAsciiHexDigitLower)) continue; // 本体ごとの識別子フォルダだけ
            foreach (var f in Directory.GetFiles(d))
            {
                string n = Path.GetFileName(f);
                if (n is "canary.json" or "undo.json" || (n.StartsWith("session-", StringComparison.Ordinal) && n.EndsWith(".jsonl", StringComparison.Ordinal)) || (n.StartsWith("report-", StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.Ordinal))) yield return f;
            }
        }
    }

    private static byte[] Hash(string f) { using var s = File.OpenRead(f); return SHA256.HashData(s); }
}
