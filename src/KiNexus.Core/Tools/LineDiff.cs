using System.Text;

namespace KiNexus.Core.Tools;

/// <summary>
/// Kleiner Zeilen-Vergleich für „was hat sich an der Datei geändert“ (Bestätigung und Tool-Karte).
/// Gleicher Anfang und gleiches Ende werden abgeschnitten, nur der Rest wird verglichen.
/// </summary>
public static class LineDiff
{
    /// <summary>Mehr Zeilen in der Mitte vergleicht der Diff nicht genau (sonst zu langsam), dann zeigt er alles als ersetzt.</summary>
    private const int MaxExactLines = 1500;

    public sealed record Result(int Added, int Removed, string Text)
    {
        public bool Changed => Added > 0 || Removed > 0;

        public string Counts => $"+{Added} −{Removed}";
    }

    /// <summary>
    /// Vergleicht alt und neu. Text: Zeilen mit "+ ", "- " oder "  " (eine Zeile Umgebung), Lücken als "…".
    /// Höchstens <paramref name="maxLines"/> Zeilen, danach "… (n weitere Zeilen)".
    /// </summary>
    public static Result Compute(string oldText, string newText, int maxLines = 40)
    {
        var a = Split(oldText);
        var b = Split(newText);
        var start = 0;
        while (start < a.Length && start < b.Length && a[start] == b[start])
        {
            start++;
        }

        var endA = a.Length;
        var endB = b.Length;
        while (endA > start && endB > start && a[endA - 1] == b[endB - 1])
        {
            endA--;
            endB--;
        }

        var ops = new List<(char Op, int Index)>();
        for (var i = Math.Max(0, start - 1); i < start; i++)
        {
            ops.Add((' ', i));
        }

        var midA = endA - start;
        var midB = endB - start;
        if (midA > MaxExactLines || midB > MaxExactLines)
        {
            for (var i = start; i < endA; i++)
            {
                ops.Add(('-', i));
            }

            for (var j = start; j < endB; j++)
            {
                ops.Add(('+', j));
            }
        }
        else
        {
            ops.AddRange(Middle(a, b, start, endA, endB));
        }

        if (endA < a.Length)
        {
            ops.Add((' ', endA));
        }

        var added = ops.Count(o => o.Op == '+');
        var removed = ops.Count(o => o.Op == '-');
        return new Result(added, removed, Format(ops, a, b, maxLines));
    }

    private static string[] Split(string text) =>
        text.Length == 0 ? [] : text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n');

    /// <summary>Klassischer LCS-Vergleich über den mittleren Teil. ' ' = gleich (Index in a), '-' = weg (a), '+' = neu (b).</summary>
    private static IEnumerable<(char, int)> Middle(string[] a, string[] b, int start, int endA, int endB)
    {
        var n = endA - start;
        var m = endB - start;
        var lcs = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
        {
            for (var j = m - 1; j >= 0; j--)
            {
                lcs[i, j] = a[start + i] == b[start + j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            }
        }

        var result = new List<(char, int)>();
        int x = 0, y = 0;
        while (x < n || y < m)
        {
            if (x < n && y < m && a[start + x] == b[start + y])
            {
                result.Add((' ', start + x));
                x++;
                y++;
            }
            else if (x < n && (y == m || lcs[x + 1, y] >= lcs[x, y + 1]))
            {
                result.Add(('-', start + x));
                x++;
            }
            else
            {
                result.Add(('+', start + y));
                y++;
            }
        }

        // Gleiche Zeilen in der Mitte nur zeigen, wenn sie direkt neben einer Änderung stehen.
        return result.Where((op, i) => op.Item1 != ' '
            || (i > 0 && result[i - 1].Item1 != ' ') || (i < result.Count - 1 && result[i + 1].Item1 != ' '));
    }

    private static string Format(List<(char Op, int Index)> ops, string[] a, string[] b, int maxLines)
    {
        var text = new StringBuilder();
        var shown = 0;
        var lastA = -1;
        foreach (var (op, index) in ops)
        {
            if (shown == maxLines)
            {
                text.Append("… (").Append(ops.Count - shown).Append(" weitere Zeilen)\n");
                break;
            }

            if (op == ' ' && lastA >= 0 && index > lastA + 1)
            {
                text.Append("…\n");
            }

            if (op != '+')
            {
                lastA = index;
            }

            var line = op == '+' ? b[index] : a[index];
            text.Append(op).Append(' ').Append(line.Length > 160 ? line[..160] + " …" : line).Append('\n');
            shown++;
        }

        return text.ToString().TrimEnd('\n');
    }
}
