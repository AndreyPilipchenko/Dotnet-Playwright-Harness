using System.Text;
using System.Text.RegularExpressions;

namespace Harness.Tools.Hooks;

/// <summary>Small, conservative helpers for reading shell command lines (bash, PowerShell, cmd).</summary>
internal static partial class ShellText
{
    private static readonly char[] QuoteChars = ['"', '\'', ')', ';', '`'];

    /// <summary>Splits a command line into the commands chained by <c>&amp;&amp;</c>, <c>||</c>, <c>;</c>, <c>|</c> or newlines.</summary>
    public static string[] Segments(string command) => SegmentSeparators().Split(command);

    /// <summary>
    /// Like <see cref="Segments"/>, but also splits at sub-shells and parentheses, so a command
    /// hidden in <c>$(...)</c> or backticks is looked at on its own.
    /// </summary>
    public static string[] DeepSegments(string command) => DeepSeparators().Split(command);

    /// <summary>Whitespace tokens with surrounding quotes and closing brackets removed; empty tokens dropped.</summary>
    public static List<string> Tokens(string segment) =>
        segment.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim(QuoteChars))
            .Where(t => t.Length > 0)
            .ToList();

    /// <summary>The command name without a directory or <c>.exe</c>, for example <c>/bin/rm</c> becomes <c>rm</c>.</summary>
    public static string CommandName(string token)
    {
        var name = token[(token.LastIndexOfAny(['/', '\\']) + 1)..];
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    /// <summary>
    /// True when a segment recursively deletes a filesystem root, a drive, the home folder,
    /// the current or parent folder, or everything matched by <c>*</c>.
    /// </summary>
    public static bool DeletesARoot(string command)
    {
        foreach (var segment in DeepSegments(command))
        {
            var tokens = Tokens(segment);
            if (tokens.Count > 0 && tokens[0].Equals("sudo", StringComparison.OrdinalIgnoreCase))
            {
                tokens.RemoveAt(0);
            }

            if (tokens.Count < 2)
            {
                continue;
            }

            var name = CommandName(tokens[0]);
            var args = tokens.Skip(1).ToList();
            bool recursive;
            IEnumerable<string> targets;

            if (name.Equals("rm", StringComparison.OrdinalIgnoreCase))
            {
                // bash: -r, -R, -rf, --recursive. PowerShell's rm alias: -r, -Recurse.
                recursive = args.Any(a =>
                    (a.StartsWith('-') && !a.StartsWith("--", StringComparison.Ordinal) && a.Contains('r', StringComparison.OrdinalIgnoreCase))
                    || a.Equals("--recursive", StringComparison.OrdinalIgnoreCase));
                targets = args.Where(a => !a.StartsWith('-'));
            }
            else if (IsWindowsDelete(name))
            {
                recursive = args.Any(a =>
                    a.StartsWith("-r", StringComparison.OrdinalIgnoreCase) || a.Equals("/s", StringComparison.OrdinalIgnoreCase));
                targets = args.Where(a => !a.StartsWith('-') && !CmdSwitch().IsMatch(a));
            }
            else
            {
                continue;
            }

            if (recursive && targets.Any(IsRootTarget))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsWindowsDelete(string name) =>
        name.Equals("remove-item", StringComparison.OrdinalIgnoreCase)
        || name.Equals("ri", StringComparison.OrdinalIgnoreCase)
        || name.Equals("rmdir", StringComparison.OrdinalIgnoreCase)
        || name.Equals("rd", StringComparison.OrdinalIgnoreCase)
        || name.Equals("del", StringComparison.OrdinalIgnoreCase)
        || name.Equals("erase", StringComparison.OrdinalIgnoreCase);

    private static bool IsRootTarget(string target)
    {
        var t = target.TrimEnd('*').TrimEnd('/', '\\');
        return t.Length == 0
            || t is "~" or "." or ".."
            || t.Equals("$HOME", StringComparison.OrdinalIgnoreCase)
            || t.Equals("${HOME}", StringComparison.OrdinalIgnoreCase)
            || t.Equals("$env:USERPROFILE", StringComparison.OrdinalIgnoreCase)
            || t.Equals("$env:HOME", StringComparison.OrdinalIgnoreCase)
            || t.Equals("$env:HOMEDRIVE", StringComparison.OrdinalIgnoreCase)
            || t.Equals("$env:SystemDrive", StringComparison.OrdinalIgnoreCase)
            || DriveRoot().IsMatch(t);
    }

    private static readonly string[] SubcommandTools = ["git", "dotnet", "gh", "npm", "docker", "kubectl", "chaos", "Harness.Tools.dll"];

    /// <summary>
    /// The command line reduced to what a log may keep: per command its name, up to two subcommand
    /// words for tools that have them (git, dotnet, gh…), flag names without values, and drives such
    /// as <c>env:</c>. Quoted text, paths, other arguments and anything after <c>=</c> are dropped.
    /// </summary>
    public static string Shape(string command)
    {
        var shape = new StringBuilder();
        var separator = string.Empty;
        foreach (var part in ShapeSeparators().Split(command))
        {
            if (ShapeSeparators().IsMatch(part))
            {
                separator = part.Trim().Length == 0 ? ";" : part;
                continue;
            }

            var segment = SegmentShape(part);
            if (segment.Length > 0)
            {
                shape.Append(shape.Length > 0 ? $" {separator} " : string.Empty).Append(segment);
            }
        }

        return shape.Length > 200 ? shape.ToString(0, 200) : shape.ToString();
    }

    private static string SegmentShape(string segment)
    {
        var tokens = segment.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0 || !ShapeName().IsMatch(CommandName(tokens[0])))
        {
            return string.Empty;
        }

        var kept = new List<string> { CommandName(tokens[0]) };
        var next = 1;
        if (kept[0].Equals("dotnet", StringComparison.OrdinalIgnoreCase) && tokens.Length > 1
            && tokens[1].EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && ShapeName().IsMatch(CommandName(tokens[1])))
        {
            kept.Add(CommandName(tokens[1]));
            next = 2;
        }

        // Subcommands must follow the tool name directly, so a later bare word (a value) is never taken for one.
        var subcommands = SubcommandTools.Contains(kept[^1], StringComparer.OrdinalIgnoreCase) ? 2 : 0;
        foreach (var token in tokens.Skip(next))
        {
            var name = token.Split('=')[0];
            if (subcommands > 0 && ShapeSubcommand().IsMatch(token))
            {
                kept.Add(token);
                subcommands--;
                continue;
            }

            subcommands = 0;
            if (ShapeFlag().IsMatch(name) || ShapeDrive().IsMatch(token))
            {
                kept.Add(name);
            }
        }

        return string.Join(' ', kept);
    }

    [GeneratedRegex(@"(&&|\|\||;|\||\r?\n)")]
    private static partial Regex ShapeSeparators();

    [GeneratedRegex(@"^[A-Za-z][\w.-]*$")]
    private static partial Regex ShapeName();

    [GeneratedRegex(@"^[a-z][a-z0-9-]*$")]
    private static partial Regex ShapeSubcommand();

    // Long flags, short clusters (-rf), PowerShell parameters (-Recurse) and cmd switches (/F); not -pVALUE.
    [GeneratedRegex(@"^(?:--[A-Za-z][\w-]*|-[A-Za-z]{1,3}|-[A-Z][a-z]+(?:[A-Z][a-z]*)*|/[A-Za-z]{1,3})$")]
    private static partial Regex ShapeFlag();

    [GeneratedRegex(@"^[A-Za-z]+:$")]
    private static partial Regex ShapeDrive();

    [GeneratedRegex(@"&&|\|\||;|\||\r?\n")]
    private static partial Regex SegmentSeparators();

    [GeneratedRegex(@"&&|\|\||;|\||\r?\n|\$\(|`|\(")]
    private static partial Regex DeepSeparators();

    [GeneratedRegex(@"^/[a-zA-Z]$")]
    private static partial Regex CmdSwitch();

    [GeneratedRegex(@"^[a-zA-Z]:$")]
    private static partial Regex DriveRoot();
}
