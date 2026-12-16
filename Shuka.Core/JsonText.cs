namespace Shuka.Core;

/// <summary>
/// Helpers for inspecting JSON that may contain JavaScript-style comments. The batch queue file
/// ships with <c>//</c> and <c>/* */</c> comments; System.Text.Json can skip them while parsing,
/// but a quick "array or object?" probe must skip them too, otherwise a file that begins with a
/// comment is misclassified (the bug in the batch importer).
/// </summary>
public static class JsonText
{
    /// <summary>
    /// Returns the first character that is neither whitespace nor part of a leading
    /// <c>//</c>/<c>/* */</c> comment, or <c>'\0'</c> when the text holds only whitespace/comments.
    /// </summary>
    public static char FirstSignificantChar(string? text)
    {
        if (string.IsNullOrEmpty(text)) return '\0';

        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];

            if (char.IsWhiteSpace(c)) { i++; continue; }

            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                i += 2;
                while (i < text.Length && text[i] != '\n') i++;
                continue;
            }

            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < text.Length && !(text[i] == '*' && text[i + 1] == '/')) i++;
                i = Math.Min(text.Length, i + 2);
                continue;
            }

            return c;
        }
        return '\0';
    }
}
