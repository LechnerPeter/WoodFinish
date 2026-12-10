using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace WoodFinish.Website;

/// <summary>
/// Reads and writes the "+++" TOML front matter of Hugo pages. Only the forms the site uses are
/// understood: quoted strings, bare numbers, booleans and date-times. Other lines are kept verbatim
/// when a page is rewritten, so keys the user added by hand survive.
/// </summary>
internal static class HugoFrontMatter
{
    private const string Delimiter = "+++";

    /// <summary>Front matter keys the app writes itself. Any other key of an existing page is kept.</summary>
    public static readonly HashSet<string> OwnKeys = new(StringComparer.Ordinal) { "title", "date", "weight", "draft", "image" };

    /// <summary>One top-level key with its lines, or a comment/table header block (Key is null).</summary>
    public sealed class Entry
    {
        public string? Key;
        public readonly List<string> Lines = new();
    }

    /// <summary>
    /// Splits a page into its front matter lines and body. Returns false, with the whole text as body,
    /// when the text does not start with a complete +++ block.
    /// </summary>
    public static bool Split(string text, out List<string> frontLines, out string body)
    {
        frontLines = new List<string>();
        body = text;
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        if (lines.Length == 0 || lines[0].Replace("﻿", "").Trim() != Delimiter)
        {
            return false;
        }

        for (int i = 1; i < lines.Length; i++)
        {
            if (lines[i].Trim() != Delimiter)
            {
                continue;
            }

            for (int j = 1; j < i; j++)
            {
                frontLines.Add(lines[j]);
            }

            body = string.Join("\n", lines, i + 1, lines.Length - i - 1);
            return true;
        }

        frontLines.Clear();
        return false;
    }

    /// <summary>Groups front matter lines by top-level key. Continuation lines belong to the key above them.</summary>
    public static List<Entry> Entries(List<string> frontLines)
    {
        var entries = new List<Entry>();
        Entry? current = null;
        foreach (string line in frontLines)
        {
            string trimmed = line.Trim();
            string? key = KeyOf(trimmed);
            if (key != null || trimmed.StartsWith('[') || current == null)
            {
                current = new Entry { Key = key };
                entries.Add(current);
            }

            current.Lines.Add(line);
        }

        return entries;
    }

    /// <summary>
    /// Reads the simple top-level values of a page's front matter as text (string contents for quoted values,
    /// the bare token otherwise). The first occurrence of a key wins. Also returns the body.
    /// </summary>
    public static Dictionary<string, string> ReadValues(string text, out string body)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        Split(text, out List<string> lines, out body);
        foreach (string line in lines)
        {
            string? key = KeyOf(line.Trim());
            if (key == null || values.ContainsKey(key))
            {
                continue;
            }

            string? value = ReadValue(line);
            if (value != null)
            {
                values[key] = value;
            }
        }

        return values;
    }

    /// <summary>Formats text as a TOML string: a literal string in single quotes, or a basic string when the text has a single quote or control characters.</summary>
    public static string TomlString(string value)
    {
        bool literal = value.IndexOf('\'') < 0 && !value.Any(c => char.IsControl(c));
        if (literal)
        {
            return "'" + value + "'";
        }

        var sb = new StringBuilder("\"");
        foreach (char c in value)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                default:
                    if (char.IsControl(c))
                    {
                        sb.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }

                    break;
            }
        }

        return sb.Append('"').ToString();
    }

    private static string? KeyOf(string trimmed)
    {
        if (trimmed.Length == 0 || trimmed[0] == '#')
        {
            return null;
        }

        int eq = trimmed.IndexOf('=');
        if (eq <= 0)
        {
            return null;
        }

        string key = trimmed[..eq].Trim();
        if (key.Length == 0 || !key.All(IsBareKeyChar))
        {
            return null;
        }

        return key;
    }

    private static bool IsBareKeyChar(char c) =>
        (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_';

    private static string? ReadValue(string line)
    {
        int eq = line.IndexOf('=');
        if (eq < 0)
        {
            return null;
        }

        string rest = line[(eq + 1)..].Trim();
        if (rest.Length == 0)
        {
            return null;
        }

        try
        {
            if (rest[0] == '\'')
            {
                int end = rest.IndexOf('\'', 1);
                return end < 0 ? null : rest[1..end];
            }

            if (rest[0] == '"')
            {
                return ReadBasicString(rest);
            }

            int hash = rest.IndexOf('#');
            if (hash >= 0)
            {
                rest = rest[..hash];
            }

            return rest.Trim();
        }
        catch (ArgumentException)
        {
            // An escape sequence that is not a valid code point: treat the value as unreadable.
            return null;
        }
    }

    /// <summary>Contents of a basic string starting at rest[0] == '"'. Null when unterminated or malformed.</summary>
    private static string? ReadBasicString(string rest)
    {
        var sb = new StringBuilder();
        for (int i = 1; i < rest.Length; i++)
        {
            char c = rest[i];
            if (c == '"')
            {
                return sb.ToString();
            }

            if (c != '\\')
            {
                sb.Append(c);
                continue;
            }

            if (++i >= rest.Length)
            {
                return null;
            }

            switch (rest[i])
            {
                case 'b': sb.Append('\b'); break;
                case 't': sb.Append('\t'); break;
                case 'n': sb.Append('\n'); break;
                case 'f': sb.Append('\f'); break;
                case 'r': sb.Append('\r'); break;
                case '"': sb.Append('"'); break;
                case '\\': sb.Append('\\'); break;
                case 'u':
                case 'U':
                {
                    int length = rest[i] == 'u' ? 4 : 8;
                    if (i + length >= rest.Length)
                    {
                        return null;
                    }

                    if (!int.TryParse(rest.Substring(i + 1, length), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int codePoint))
                    {
                        return null;
                    }

                    sb.Append(char.ConvertFromUtf32(codePoint));
                    i += length;
                    break;
                }
                default:
                    return null;
            }
        }

        return null;
    }
}
