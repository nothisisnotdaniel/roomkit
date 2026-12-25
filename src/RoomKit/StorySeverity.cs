namespace RoomKit;

/// <summary>A security story's <c>Severity: &lt;level&gt;</c> line, read with the rule of <c>job.py</c>
/// (<c>ghbacklog.head_value</c> and <c>core.py severity_problem</c>): only the lines before the first <c>## </c> line
/// count, and the first of them that starts with <c>Severity:</c> (case-sensitive, at column 0) gives the value, the
/// rest of the line with surrounding whitespace trimmed. Its value is the severity only when the story's category is
/// <c>security</c> and the value is exactly one of <see cref="Levels"/>. RoomKit only reads the level.</summary>
internal static class StorySeverity
{
    private const string Prefix = "Severity:";

    /// <summary>The four levels, lowest first, in <c>job.py</c>'s <c>SEVERITIES</c> order.</summary>
    public static readonly IReadOnlyList<string> Levels = ["low", "medium", "high", "critical"];

    /// <summary>True for exactly one of the four levels (case-sensitive).</summary>
    public static bool IsLevel(string? level)
    {
        return level is not null && Levels.Contains(level, StringComparer.Ordinal);
    }

    /// <summary>The story's severity, or <c>null</c> when it is no security story, has no counting severity line or
    /// its value is not one of the four levels.</summary>
    public static string? Parse(string? text)
    {
        if (text is null || !string.Equals(StoryCategory.Parse(text), "security", StringComparison.Ordinal))
        {
            return null;
        }

        foreach (string line in text.Split('\n'))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                return null;
            }

            if (line.StartsWith(Prefix, StringComparison.Ordinal))
            {
                string value = line[Prefix.Length..].Trim();
                return IsLevel(value) ? value : null;
            }
        }

        return null;
    }
}
