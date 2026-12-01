using System.Text.RegularExpressions;

namespace Harness.Tools.Conventions;

/// <summary>Reads a Playwright selector string the way the element-locators skill judges it.</summary>
internal static partial class Selectors
{
    private const int MaxSteps = 4;

    /// <summary>
    /// XPath, a step with two or more classes (<c>.btn.btn-primary</c>), or more than four steps.
    /// Text inside quotes, brackets and parentheses is not read: it is a value or a nested selector.
    /// A part of a <c>&gt;&gt;</c> chain in another engine (<c>text=Log in</c>) is one step.
    /// </summary>
    public static bool IsBrittle(string selector)
    {
        // shortcut: a ">>" inside a quoted value also splits; rare in real selectors.
        var steps = 0;
        foreach (var raw in selector.Split(">>"))
        {
            var part = raw.Trim();
            if (IsXPath(part))
            {
                return true;
            }

            var engine = Engine().Match(part);
            if (engine.Success && !engine.Groups[1].Value.Equals("css", StringComparison.OrdinalIgnoreCase))
            {
                steps++;
            }
            else if (CssChainsClasses(engine.Success ? part[engine.Length..] : part, ref steps))
            {
                return true;
            }
        }

        return steps > MaxSteps;
    }

    // "..", "../.." and "xpath=.." are Playwright's parent locator, not XPath copied from devtools.
    private static bool IsXPath(string part) =>
        !Parent().IsMatch(part)
        && (part.StartsWith('/') || part.StartsWith("(/", StringComparison.Ordinal) || part.StartsWith("..", StringComparison.Ordinal)
            || part.StartsWith("xpath=", StringComparison.OrdinalIgnoreCase));

    // Counts the CSS steps into steps; true when one step has two or more classes. In a selector list
    // (a, b) each alternative is counted on its own and the longest one counts.
    private static bool CssChainsClasses(string text, ref int steps)
    {
        var start = steps;
        var longest = steps;
        var classes = 0;
        var inStep = false;
        var depth = 0;
        char? quote = null;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quote is not null)
            {
                quote = c == '\\' ? quote : c == quote ? null : quote;
                i += c == '\\' ? 1 : 0;
                continue;
            }

            if (c == '\\')
            {
                // An escaped character is part of the current name, never a separator or a class dot.
                i++;
            }
            else if (depth == 0 && c == ',')
            {
                longest = Math.Max(longest, steps);
                steps = start;
                inStep = false;
                classes = 0;
                continue;
            }
            else if (c is '\'' or '"')
            {
                quote = c;
            }
            else if (c is '[' or '(')
            {
                depth++;
            }
            else if (c is ']' or ')')
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 0 && (char.IsWhiteSpace(c) || c is '>' or '+' or '~'))
            {
                inStep = false;
                classes = 0;
                continue;
            }
            else if (depth == 0 && c == '.' && i + 1 < text.Length && (char.IsLetter(text[i + 1]) || text[i + 1] is '_' or '-' or '\u0001') && ++classes >= 2)
            {
                return true;
            }

            if (!inStep)
            {
                inStep = true;
                steps++;
            }
        }

        steps = Math.Max(longest, steps);
        return false;
    }

    [GeneratedRegex(@"^(xpath=)?\.\.(/\.\.)*$", RegexOptions.IgnoreCase)]
    private static partial Regex Parent();

    // An engine prefix such as text=, css=, internal:role= or data-testid=.
    [GeneratedRegex(@"^([A-Za-z_:-]+)=")]
    private static partial Regex Engine();
}
