using System.Text;

namespace Harness.Tools.Installing;

internal enum ClaudeMdChange
{
    Created,

    /// <summary>The harness import line was added.</summary>
    Appended,

    /// <summary>Only the project profile import line was added.</summary>
    ProfileAppended,

    /// <summary>Both import lines were added.</summary>
    BothAppended,
    Unchanged,

    /// <summary>The file is not UTF-8 (for example UTF-16 from Windows PowerShell 5.1), so it was left alone.</summary>
    NotUtf8,

    /// <summary>The file could not be read or written (read-only, locked, a folder), so it was left alone.</summary>
    WriteFailed,
}

/// <summary>
/// Makes sure the project's <c>CLAUDE.md</c> imports the harness instructions. The team's own text is
/// never rewritten: import lines are added (appended, or the harness line just before an existing
/// profile line), in the file's own line endings and BOM state. A file
/// that is not UTF-8, or cannot be written, is left alone and reported, so install still finishes.
/// </summary>
internal static class ClaudeMd
{
    public const string ImportLine = "@.harness/templates/CLAUDE.harness.md";

    public const string ProfileImportLine = "@" + ProjectProfile.RelativePath;

    private const string Heading = "# Project instructions";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Adds each missing import line: the harness line, and the profile line when <paramref name="profile"/> is set.</summary>
    public static ClaudeMdChange Ensure(string path, bool profile = false)
    {
        string[] wanted = profile ? [ImportLine, ProfileImportLine] : [ImportLine];
        try
        {
            if (!File.Exists(path))
            {
                File.WriteAllText(path, $"{Heading}\n\n{string.Join('\n', wanted)}\n", StrictUtf8);
                return ClaudeMdChange.Created;
            }

            var bytes = File.ReadAllBytes(path);
            var bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
            if (!TryDecode(bytes, bom ? 3 : 0, out var text))
            {
                return ClaudeMdChange.NotUtf8;
            }

            var missing = wanted.Where(line => !HasLine(text, line)).ToList();
            if (missing.Count == 0)
            {
                return ClaudeMdChange.Unchanged;
            }

            // The profile adjusts the harness instructions, so the harness line goes before a profile line already there.
            var profileAt = missing.Contains(ImportLine) ? IndexOfLine(text, ProfileImportLine) : -1;
            var updated = profileAt >= 0
                ? text.Insert(profileAt, ImportLine + NewlineOf(text))
                : text + Addition(text, missing);
            File.WriteAllText(path, updated, new UTF8Encoding(encoderShouldEmitUTF8Identifier: bom));
            return missing.Count == 2 ? ClaudeMdChange.BothAppended
                : missing[0] == ImportLine ? ClaudeMdChange.Appended
                : ClaudeMdChange.ProfileAppended;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ClaudeMdChange.WriteFailed;
        }
    }

    public static bool HasImport(string text) => HasLine(text, ImportLine);

    private static bool HasLine(string text, string wanted) => IndexOfLine(text, wanted) >= 0;

    // Where the first line that reads `wanted` (ignoring surrounding spaces) starts, or -1.
    private static int IndexOfLine(string text, string wanted)
    {
        var start = 0;
        foreach (var line in text.Split('\n'))
        {
            if (line.Trim() == wanted)
            {
                return start;
            }

            start += line.Length + 1;
        }

        return -1;
    }

    /// <summary>Whether the project's CLAUDE.md imports the harness instructions; false when it can't be read.</summary>
    public static bool Imports(string path)
    {
        try
        {
            return File.Exists(path) && HasImport(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryDecode(byte[] bytes, int start, out string text)
    {
        text = string.Empty;
        try
        {
            text = StrictUtf8.GetString(bytes, start, bytes.Length - start);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        // UTF-16 or UTF-32 decodes as valid UTF-8 full of NUL characters, with or without a BOM.
        return !text.Contains('\0', StringComparison.Ordinal);
    }

    private static string Addition(string text, List<string> lines)
    {
        var newline = NewlineOf(text);
        var addition = new StringBuilder();
        if (text.Length > 0)
        {
            if (!text.EndsWith('\n'))
            {
                addition.Append(newline);
            }

            if (!text.EndsWith(newline + newline, StringComparison.Ordinal))
            {
                addition.Append(newline);
            }
        }

        foreach (var line in lines)
        {
            addition.Append(line).Append(newline);
        }

        return addition.ToString();
    }

    private static string NewlineOf(string text)
    {
        var index = text.IndexOf('\n', StringComparison.Ordinal);
        return index > 0 && text[index - 1] == '\r' ? "\r\n" : "\n";
    }
}
