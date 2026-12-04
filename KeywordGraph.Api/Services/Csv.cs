using System.Globalization;
using System.Text;

namespace KeywordGraph.Api.Services;

/// <summary>Мінімальне читання/запис CSV (UTF-8, лапки, кома).</summary>
public static class Csv
{
    public static List<string> ParseLine(string line)
    {
        var cells = new List<string>();
        var sb = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (ch == '"') quoted = false;
                else sb.Append(ch);
            }
            else if (ch == '"') quoted = true;
            else if (ch == ',') { cells.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(ch);
        }
        cells.Add(sb.ToString());
        return cells;
    }

    /// <summary>Читає CSV з заголовком; повертає (колонки, рядки як словники без урахування регістру). Підтримує переноси рядків у лапках.</summary>
    public static (List<string> Header, List<Dictionary<string, string>> Rows) Read(string text)
    {
        var records = SplitRecords(text.TrimStart('﻿'));
        if (records.Count == 0) return (new(), new());
        var header = ParseLine(records[0]).Select(h => h.Trim().TrimStart('﻿')).ToList();
        var rows = new List<Dictionary<string, string>>();
        for (int i = 1; i < records.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(records[i])) continue;
            var cells = ParseLine(records[i]);
            var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int c = 0; c < header.Count; c++) row[header[c]] = c < cells.Count ? cells[c] : "";
            rows.Add(row);
        }
        return (header, rows);
    }

    private static List<string> SplitRecords(string text)
    {
        var res = new List<string>();
        var sb = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch == '"') quoted = !quoted;
            if (!quoted && (ch == '\n' || ch == '\r'))
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                res.Add(sb.ToString()); sb.Clear();
            }
            else sb.Append(ch);
        }
        if (sb.Length > 0) res.Add(sb.ToString());
        return res;
    }

    public static string Escape(object? v)
    {
        var s = v switch
        {
            null => "",
            double d => d.ToString("R", CultureInfo.InvariantCulture),
            float f => f.ToString("R", CultureInfo.InvariantCulture),
            DateTime dt => dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            IFormattable fm => fm.ToString(null, CultureInfo.InvariantCulture),
            _ => v.ToString() ?? "",
        };
        return s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    /// <summary>Записує CSV з BOM (Excel відкриває кирилицю правильно).</summary>
    public static void Write(Stream stream, IEnumerable<string> header, IEnumerable<IEnumerable<object?>> rows)
    {
        using var w = new StreamWriter(stream, new UTF8Encoding(true), 4096, leaveOpen: true) { NewLine = "\r\n" };
        w.WriteLine(string.Join(",", header.Select(h => Escape(h))));
        foreach (var r in rows) w.WriteLine(string.Join(",", r.Select(Escape)));
        w.Flush();
    }
}
