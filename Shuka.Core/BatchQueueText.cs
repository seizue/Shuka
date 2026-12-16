using System.Text;

namespace Shuka.Core;

/// <summary>
/// Formats and parses the whitespace-separated <c>--batch</c> text queue lines. URLs normally
/// contain no spaces, but a cover (or, rarely, a URL) may; such a token is wrapped in double
/// quotes on export and unwrapped on import so the queue round-trips without corruption.
/// </summary>
public static class BatchQueueText
{
    /// <summary>Wraps <paramref name="value"/> in double quotes when it contains whitespace.</summary>
    public static string QuoteIfNeeded(string? value)
    {
        value ??= "";
        return value.Any(char.IsWhiteSpace) ? $"\"{value}\"" : value;
    }

    /// <summary>
    /// Splits a queue line into tokens on whitespace, honouring double-quoted spans so a quoted
    /// value containing spaces stays a single token. Quotes are removed from the result.
    /// </summary>
    public static List<string> Tokenize(string line)
    {
        var tokens = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;
        bool hasToken = false;

        foreach (char c in line)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
                continue;
            }
            if (!inQuotes && char.IsWhiteSpace(c))
            {
                if (hasToken) { tokens.Add(sb.ToString()); sb.Clear(); hasToken = false; }
                continue;
            }
            sb.Append(c);
            hasToken = true;
        }

        if (hasToken) tokens.Add(sb.ToString());
        return tokens;
    }
}
