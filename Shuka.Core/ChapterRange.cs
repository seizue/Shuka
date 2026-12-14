namespace Shuka.Core;

/// <summary>
/// Parses and formats user-supplied chapter ranges
/// ("0"/empty = all, "50" = first 50, "243-244" = range, "243-end" = from 243 to end).
/// </summary>
public static class ChapterRange
{
    /// <summary>
    /// Parses a chapter specification. Returns false (leaving both outputs at 0) when the
    /// input is not a valid range.
    /// </summary>
    public static bool TryParseChapterRange(string? input, out int chapterFrom, out int chapterLimit)
    {
        chapterFrom = 0;
        chapterLimit = 0;

        if (string.IsNullOrWhiteSpace(input))
            return true;

        string chapArg = input.Trim();
        if (chapArg.Contains('-'))
        {
            var parts = chapArg.Split('-');
            if (parts.Length == 2 &&
                int.TryParse(parts[0].Trim(), out int from) &&
                from >= 1)
            {
                if (parts[1].Trim().Equals("end", StringComparison.OrdinalIgnoreCase))
                {
                    chapterFrom = from;
                    chapterLimit = 0;
                    return true;
                }

                if (int.TryParse(parts[1].Trim(), out int to) && to >= from)
                {
                    chapterFrom = from;
                    chapterLimit = to - from + 1;
                    return true;
                }
            }
            return false;
        }

        if (int.TryParse(chapArg, out int limit) && limit >= 0)
        {
            chapterLimit = limit;
            return true;
        }

        return false;
    }

    /// <summary>Formats a chapter range for display (e.g. "all", "1-50", "243-244").</summary>
    public static string FormatChapterRange(int chapterFrom, int chapterLimit)
    {
        if (chapterFrom > 0 && chapterLimit > 0)
            return $"{chapterFrom}-{chapterFrom + chapterLimit - 1}";
        if (chapterFrom > 0)
            return $"{chapterFrom}-end";
        if (chapterLimit > 0)
            return $"1-{chapterLimit}";
        return "all";
    }
}
