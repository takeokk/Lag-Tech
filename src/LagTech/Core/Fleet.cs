namespace LagTech.Core;

public sealed record StationReport(string Station, string MachineKey, DateTime CheckedAt, string Profile, Level Worst,
    Dictionary<string, string> Config, List<CheckResult> Checks);

public sealed record FleetRow(string Field, string Majority, Dictionary<string, string> Outliers);

/// <summary>台ごとの診断ファイルを集め、多数派と違う台を探す。</summary>
public static class Fleet
{
    /// <summary>同じ台の結果が複数あれば新しいものだけを使う。</summary>
    public static List<StationReport> Load(string dir)
    {
        if (!Directory.Exists(dir)) return [];
        return Directory.GetFiles(dir, "check-*.json").Select(Json.Load<StationReport>).OfType<StationReport>().Where(r => r.Config is not null && r.Checks is not null)
            .GroupBy(r => r.MachineKey).Select(g => g.MaxBy(r => r.CheckedAt)!).OrderBy(r => r.Station, StringComparer.CurrentCulture).ToList();
    }

    public static string Label(StationReport r) => r.Station.Length > 0 ? r.Station : "台番号なし(" + r.MachineKey[..Math.Min(4, r.MachineKey.Length)] + ")";

    /// <summary>過半数が同じ値の項目について、違う台を返す。過半数がなければ「ばらばら」として返す。</summary>
    public static List<FleetRow> Compare(IReadOnlyList<StationReport> reports)
    {
        var rows = new List<FleetRow>();
        if (reports.Count < 2) return rows;
        foreach (var field in reports.SelectMany(r => r.Config.Keys).Distinct())
        {
            var values = reports.Select(r => (r, v: r.Config.GetValueOrDefault(field, "不明"))).ToList();
            var top = values.GroupBy(x => x.v).OrderByDescending(g => g.Count()).First();
            if (top.Count() == reports.Count) continue;
            bool majority = top.Count() * 2 > reports.Count;
            rows.Add(new(field, majority ? top.Key : "（ばらばら）", values.Where(x => !majority || x.v != top.Key).GroupBy(x => Label(x.r)).ToDictionary(g => g.Key, g => string.Join(" / ", g.Select(x => x.v)))));
        }
        return rows;
    }
}
