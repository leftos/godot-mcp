using System.Text;

namespace GodotMcp.Server.Session;

/// <summary>
/// A quoted Godot string's content, its escapes undone as Godot's parser undoes them (4.7.2
/// <c>core/variant/variant_parser.cpp</c> L277-395): <c>\b \t \n \f \r</c>, <c>\uXXXX</c> (4 hex digits) and
/// <c>\UXXXXXX</c> (6), a UTF-16 surrogate pair of escapes joined into one code point, and any other escaped character
/// standing for itself. Read by code point, as Godot reads it.
/// </summary>
/// <param name="text">The value text, starting with its opening quote.</param>
internal sealed class QuotedString(string text)
{
    private const string HexDigits = "0123456789abcdef";
    private static readonly int[] EscapeLetters = ['b', 't', 'n', 'f', 'r'];
    private static readonly int[] EscapeCodes = [8, 9, 10, 12, 13];
    private readonly int[] _codes = [.. text.EnumerateRunes().Select(rune => rune.Value)];
    private readonly StringBuilder _value = new();
    private int _at = 1;
    private int _lead;

    /// <summary>
    /// The content up to the closing quote; null where Godot fails to parse it: an unterminated string, a malformed hex
    /// escape, an unpaired surrogate, or a code point past U+10FFFF.
    /// </summary>
    public string? Read()
    {
        while (_at < _codes.Length)
        {
            int code = _codes[_at++];
            if (code == '"')
            {
                return _lead == 0 ? _value.ToString() : null;
            }

            int? character = code == '\\' ? Escaped() : code;
            if (character is null || !Add(character.Value))
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>The code point the escape after a backslash stands for; null when the string ends or a hex digit is bad.</summary>
    private int? Escaped()
    {
        if (_at >= _codes.Length)
        {
            return null;
        }

        int next = _codes[_at++];
        int letter = Array.IndexOf(EscapeLetters, next);
        if (letter >= 0)
        {
            return EscapeCodes[letter];
        }

        return next is 'u' or 'U' ? Hex(next == 'u' ? 4 : 6) : next;
    }

    /// <summary>The next <paramref name="digits"/> hex digits' value; null when the string ends first or one is not hex.</summary>
    private int? Hex(int digits)
    {
        int value = 0;
        for (int read = 0; read < digits; read++)
        {
            int digit = _at < _codes.Length ? HexValue(_codes[_at++]) : -1;
            if (digit < 0)
            {
                return null;
            }

            value = (value << 4) | digit;
        }

        return value;
    }

    /// <summary>A hex digit's value, either case; -1 for any other code point.</summary>
    private static int HexValue(int code) => code <= 0x7F ? HexDigits.IndexOf(char.ToLowerInvariant((char)code), StringComparison.Ordinal) : -1;

    /// <summary>
    /// Appends one code point, holding a lead surrogate for the trail that must follow it; false where Godot fails: a lead
    /// after a lead, a trail without one, anything else after one, or a code point past U+10FFFF.
    /// </summary>
    private bool Add(int code)
    {
        if (code is >= 0xD800 and <= 0xDBFF)
        {
            return Lead(code);
        }

        int joined =
            code is >= 0xDC00 and <= 0xDFFF ? Trail(code)
            : _lead == 0 ? code
            : -1;
        if (joined is < 0 or > 0x10FFFF)
        {
            return false;
        }

        _value.Append(char.ConvertFromUtf32(joined));
        return true;
    }

    /// <summary>Holds a lead surrogate; false when one is already held.</summary>
    private bool Lead(int code)
    {
        if (_lead != 0)
        {
            return false;
        }

        _lead = code;
        return true;
    }

    /// <summary>The code point the held lead and this trail make; -1 when no lead is held.</summary>
    private int Trail(int code)
    {
        if (_lead == 0)
        {
            return -1;
        }

        int joined = char.ConvertToUtf32((char)_lead, (char)code);
        _lead = 0;
        return joined;
    }
}
