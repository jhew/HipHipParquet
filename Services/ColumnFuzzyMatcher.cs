namespace HipHipParquet.Services;

/// <summary>
/// Ranks column names against a typed query for the "Go to" box: exact, then prefix, then
/// substring, then the query's characters in order (so "cstnm" finds customer_name). Case,
/// spaces, underscores and dashes are ignored.
/// </summary>
public static class ColumnFuzzyMatcher
{
    /// <summary>The names that match <paramref name="query"/>, best first; all names, in order, for a blank query.</summary>
    public static List<string> Rank(string query, IEnumerable<string> names, int maxResults = 50)
    {
        var list = names.ToList();
        if (string.IsNullOrWhiteSpace(query))
            return list.Take(maxResults).ToList();

        return list
            .Select((name, index) => (name, index, score: Score(query, name)))
            .Where(match => match.score > 0)
            .OrderByDescending(match => match.score)
            .ThenBy(match => match.index)
            .Take(maxResults)
            .Select(match => match.name)
            .ToList();
    }

    /// <summary>Higher is better; 0 means no match.</summary>
    public static int Score(string query, string name)
    {
        var q = Normalize(query);
        var n = Normalize(name);
        if (q.Length == 0 || n.Length == 0)
            return 0;

        if (n == q)
            return 10_000;
        if (n.StartsWith(q, StringComparison.Ordinal))
            return 8_000 - Math.Min(n.Length - q.Length, 999);

        var index = n.IndexOf(q, StringComparison.Ordinal);
        if (index >= 0)
        {
            // A match at a word start ("cust" in "dim_customer") ranks above one mid-word.
            var wordStart = IsWordStart(name, q);
            return (wordStart ? 6_500 : 6_000) - Math.Min(index * 10, 900) - Math.Min(n.Length - q.Length, 99);
        }

        // Subsequence: every query character, in order. Fewer gaps and earlier starts rank higher.
        var position = -1;
        var first = -1;
        var gaps = 0;
        foreach (var ch in q)
        {
            var next = n.IndexOf(ch, position + 1);
            if (next < 0)
                return 0;
            if (first < 0)
                first = next;
            else if (next != position + 1)
                gaps++;
            position = next;
        }

        return Math.Max(1, 3_000 - gaps * 100 - first * 10 - Math.Min(n.Length - q.Length, 99));
    }

    private static string Normalize(string text)
    {
        var chars = new List<char>(text.Length);
        foreach (var ch in text)
        {
            if (ch is ' ' or '_' or '-' or '.')
                continue;
            chars.Add(char.ToLowerInvariant(ch));
        }
        return new string(chars.ToArray());
    }

    /// <summary>True when <paramref name="normalizedQuery"/> starts at a word boundary in <paramref name="name"/>.</summary>
    private static bool IsWordStart(string name, string normalizedQuery)
    {
        for (var i = 0; i < name.Length; i++)
        {
            var boundary = i == 0
                || name[i - 1] is ' ' or '_' or '-' or '.'
                || (char.IsUpper(name[i]) && char.IsLower(name[i - 1]));
            if (boundary && Normalize(name[i..]).StartsWith(normalizedQuery, StringComparison.Ordinal))
                return true;
        }
        return false;
    }
}
