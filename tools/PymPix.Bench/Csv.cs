using System.Text;

namespace PymPix.Bench;

internal static class Csv
{
    /// <summary>Reads a CSV with a header row into dictionaries keyed by column name.</summary>
    public static List<Dictionary<string, string>> Read(string path)
    {
        var lines = File.ReadLines(path).Where(l => l.Length > 0).ToList();
        var header = Split(lines[0]);
        return lines.Skip(1)
            .Select(Split)
            .Select(f => header.Select((h, i) => (h, v: i < f.Count ? f[i] : "")).ToDictionary(x => x.h, x => x.v))
            .ToList();
    }

    public static List<string> Split(string line)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { current.Append('"'); i++; }
                else if (ch == '"') { quoted = false; }
                else { current.Append(ch); }
            }
            else if (ch == '"') { quoted = true; }
            else if (ch == ',') { fields.Add(current.ToString()); current.Clear(); }
            else { current.Append(ch); }
        }

        fields.Add(current.ToString());
        return fields;
    }
}
