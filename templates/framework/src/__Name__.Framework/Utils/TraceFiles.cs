using System.Security.Cryptography;
using System.Text;

namespace {{Name}}.Framework.Utils;

/// <summary>
/// Where a failed test's Playwright trace goes. Traces are off unless the TRACE_DIR environment
/// variable names a folder, because recording one costs time on every test. A saved trace is
/// masked at once (<see cref="Redaction"/>); one that can't be masked is deleted.
/// </summary>
public static class TraceFiles
{
    // Keeps a trace path well under Windows' 260-character limit; the fingerprint keeps it unique.
    private const int MaxReadableLength = 100;

    private static string? Folder => Environment.GetEnvironmentVariable("TRACE_DIR");

    public static bool Enabled => !string.IsNullOrEmpty(Folder);

    /// <summary>
    /// The readable test name, shortened, then a fingerprint of the exact full name. Tests run in
    /// parallel, so two tests or data rows that would read alike (<c>"a b"</c> and <c>"a_b"</c>) must
    /// never share a file. The same test gets the same file on every run.
    /// </summary>
    public static string PathFor(string testName)
    {
        var safeName = string.Concat(testName.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_'));
        // Lower-cased by hand: the lower-case hex API is net9+, and net8.0 is a supported target.
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(testName)), 0, 4).ToLowerInvariant();
        return Path.Combine(Folder!, $"{safeName[..Math.Min(safeName.Length, MaxReadableLength)]}-{fingerprint}.zip");
    }

    /// <summary>Masks the saved trace. Returns null when it was masked, or the line to write to the test output when it had to be deleted.</summary>
    public static string? MaskOrRemove(string path)
    {
        try
        {
            Redaction.MaskZip(path);
            return null;
        }
        catch (Exception ex)
        {
            // Any failure means the trace may hold secrets, so it goes, whatever the cause.
            try
            {
                File.Delete(path);
            }
            catch (Exception deleteError) when (deleteError is IOException or UnauthorizedAccessException)
            {
                return $"Trace {path} was NOT masked and could NOT be deleted ({ex.GetType().Name}, then {deleteError.GetType().Name}). Delete it before sharing anything from this run.";
            }

            return $"Trace removed: it could not be masked ({ex.GetType().Name}).";
        }
    }
}
