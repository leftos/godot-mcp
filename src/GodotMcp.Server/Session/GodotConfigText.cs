namespace GodotMcp.Server.Session;

/// <summary>One setting of a Godot settings text: its section header, its key and its value text as written.</summary>
internal readonly record struct ConfigEntry(string Section, string Key, string Value);

/// <summary>
/// A Godot settings text read as settings: a <c>key=value</c> under a <c>[section]</c>, with a value's own line breaks
/// and bracket nesting kept, so a line inside a string is never read as a header or a setting of its own.
/// </summary>
internal static class GodotConfigText
{
    /// <summary>
    /// Every setting of <paramref name="lines"/> in order. Section is the trimmed header line with its brackets, empty
    /// before the first one; Key is trimmed and keeps its quotes as written, and a value's lines are joined with <c>\n</c>.
    /// Outside a value, a trimmed line that starts with <c>[</c> is a header, one that starts with <c>;</c> is a comment
    /// and skipped, and one with an <c>=</c> opens a value: for a key starting with a quote, the <c>=</c> after the quote
    /// that closes the key (a backslash escapes the next character), and a quoted key that never closes or has no <c>=</c>
    /// after it is skipped. A value that ends on its first line, or a value never closed, is trimmed at both ends; a value
    /// over several lines keeps its first line's trailing spaces, loses only a <c>\r</c> there, and has its end trimmed. A
    /// value runs to the end of the first line on which every string is closed and no bracket opened in it is still open;
    /// inside a string a backslash escapes the next character, and outside a string a <c>;</c> comments out the rest of
    /// its line. A value still open at the end of the text yields its first line alone and reading goes on from the line
    /// after it.
    /// </summary>
    internal static IReadOnlyList<ConfigEntry> Read(IEnumerable<string> lines)
    {
        List<string> source = [.. lines];
        List<ConfigEntry> entries = [];
        string section = string.Empty;
        int index = 0;
        while (index < source.Count)
        {
            string raw = source[index].TrimEnd('\r');
            string line = raw.Trim();
            int openedAt = index++;
            if (line.Length == 0 || line.StartsWith(';'))
            {
                continue;
            }

            if (line.StartsWith('['))
            {
                section = line;
                continue;
            }

            int equals = FindEquals(line);
            if (equals <= 0)
            {
                continue;
            }

            string first = raw.TrimStart()[(equals + 1)..].TrimStart();
            (string value, int next) = ReadValue(source, openedAt, first);
            entries.Add(new ConfigEntry(section, line[..equals].Trim(), value));
            index = next;
        }

        return entries;
    }

    private static (string Value, int Next) ReadValue(List<string> lines, int openedAt, string first)
    {
        ScanState state = new();
        Scan(first, state);
        if (IsClosed(state))
        {
            return (first.Trim(), openedAt + 1);
        }

        List<string> parts = [first];
        int index = openedAt + 1;
        while (index < lines.Count)
        {
            string line = lines[index].TrimEnd('\r');
            index++;
            parts.Add(line);
            Scan(line, state);
            if (IsClosed(state))
            {
                return (string.Join('\n', parts).Trim(), index);
            }
        }

        return (first.Trim(), openedAt + 1);
    }

    private static int FindEquals(string line)
    {
        if (!line.StartsWith('"'))
        {
            return line.IndexOf('=', StringComparison.Ordinal);
        }

        int closing = ClosingQuote(line);
        return closing < 0 ? -1 : line.IndexOf('=', closing + 1);
    }

    private static int ClosingQuote(string line)
    {
        for (int index = 1; index < line.Length; index++)
        {
            if (line[index] == '\\')
            {
                index++;
            }
            else if (line[index] == '"')
            {
                return index;
            }
        }

        return -1;
    }

    private static bool IsClosed(ScanState state) => !state.InString && state.Depth == 0;

    private static void Scan(string text, ScanState state)
    {
        int index = 0;
        while (index >= 0 && index < text.Length)
        {
            index = ScanCharacter(text, index, state);
        }
    }

    private static int ScanCharacter(string text, int index, ScanState state)
    {
        char character = text[index];
        if (state.InString)
        {
            if (character == '\\')
            {
                return index + 2;
            }

            if (character == '"')
            {
                state.InString = false;
            }

            return index + 1;
        }

        if (character == '"')
        {
            state.InString = true;
            return index + 1;
        }

        if (character == ';')
        {
            return -1;
        }

        state.Depth = NextDepth(state.Depth, character);
        return index + 1;
    }

    private static int NextDepth(int depth, char character)
    {
        if (character is '(' or '[' or '{')
        {
            return depth + 1;
        }

        if (character is ')' or ']' or '}' && depth > 0)
        {
            return depth - 1;
        }

        return depth;
    }

    private sealed class ScanState
    {
        public bool InString { get; set; }

        public int Depth { get; set; }
    }
}
