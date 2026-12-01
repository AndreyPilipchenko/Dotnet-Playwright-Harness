using System.Text;

namespace Harness.Tools.Installing;

internal enum ClaudeMdChange
{
    Created,
    Appended,
    Unchanged,

    /// <summary>The file is not UTF-8 (for example UTF-16 from Windows PowerShell 5.1), so it was left alone.</summary>
    NotUtf8,

    /// <summary>The file could not be read or written (read-only, locked, a folder), so it was left alone.</summary>
    WriteFailed,
}

/// <summary>
/// Makes sure the project's <c>CLAUDE.md</c> imports the harness instructions. The team's own text is
/// never rewritten: the import line is appended, in the file's own line endings and BOM state. A file
/// that is not UTF-8, or cannot be written, is left alone and reported, so install still finishes.
/// </summary>
internal static class ClaudeMd
{
    public const string ImportLine = "@.harness/templates/CLAUDE.harness.md";

    public const string ProfileImportLine = "@" + ProjectProfile.RelativePath;

    private const string Heading = "# Project instructions";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Appends each missing import line: the harness line, and the profile line when <paramref name="profile"/> is set.</summary>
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

            File.WriteAllText(path, text + Addition(text, missing), new UTF8Encoding(encoderShouldEmitUTF8Identifier: bom));
            return ClaudeMdChange.Appended;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ClaudeMdChange.WriteFailed;
        }
    }

    public static bool HasImport(string text) => HasLine(text, ImportLine);

    private static bool HasLine(string text, string wanted) => text.Split('\n').Any(line => line.Trim() == wanted);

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
