using System.Text.Json.Nodes;
using Harness.Tools.Atlassian;

namespace Harness.Tools.Tests.Atlassian;

public class ConverterTests
{
    /// <summary>The Markdown of the spike's story description, in the form the converter writes (\n line endings, whatever the checkout's).</summary>
    private static readonly string StoryMarkdown = """
        ## Acceptance criteria

        Plain, **bold**, *italic*, `code` and [a link](https://example.com/a)

        - one
        - two

        1. first

        ```csharp
        var x = 1;
        var y = 2;
        ```

        | Input | Expected |
        | --- | --- |
        | a | b |
        """.ReplaceLineEndings("\n");

    /// <summary>The spike's Confluence page body, as sent (Confluence then added ac:schema-version and ac:macro-id).</summary>
    private const string PageStorage =
        "<h2>Test plan</h2><p>Plain <strong>bold</strong> <em>italic</em> <code>code</code> <a href=\"https://example.com/a\">a link</a></p>"
        + "<ul><li>one</li><li>two</li></ul><ol><li>first</li></ol>"
        + "<table><tbody><tr><th>Input</th><th>Expected</th></tr><tr><td>a</td><td>b</td></tr></tbody></table>"
        + "<ac:structured-macro ac:name=\"code\"><ac:parameter ac:name=\"language\">csharp</ac:parameter><ac:plain-text-body><![CDATA[var x = 1;\nvar y = 2;]]></ac:plain-text-body></ac:structured-macro>";

    private static JsonNode Payload(string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(RepoPaths.Root, "tools", "Harness.Tools.Tests", "Atlassian", "Payloads", name)))!;

    private static void AssertSameJson(JsonNode expected, JsonNode actual) =>
        Assert.True(JsonNode.DeepEquals(expected, actual), "Expected\n" + expected.ToJsonString() + "\nActual\n" + actual.ToJsonString());

    [Fact]
    public void Markdown_ToAdf_IsWhatTheSpikeSent()
    {
        AssertSameJson(Payload("story-description.sent.adf.json"), Adf.FromMarkdown(StoryMarkdown));
    }

    [Fact]
    public void SubsetMarkdown_RoundTripsThroughAdf_Unchanged()
    {
        Assert.Equal(StoryMarkdown, Adf.ToMarkdown(Adf.FromMarkdown(StoryMarkdown)));
    }

    [Fact]
    public void SpikeAdf_RoundTripsThroughMarkdown_IgnoringEmptyAttrs()
    {
        // The read-back gained "attrs": {} on every table cell.
        var readBack = Payload("story-description.adf.json");

        Assert.Equal(StoryMarkdown, Adf.ToMarkdown(readBack));
        AssertSameJson(Payload("story-description.sent.adf.json"), Adf.FromMarkdown(Adf.ToMarkdown(readBack)));
    }

    [Fact]
    public void Markdown_ToStorage_IsWhatTheSpikeSent()
    {
        var markdown = """
            ## Test plan

            Plain **bold** *italic* `code` [a link](https://example.com/a)

            - one
            - two

            1. first

            | Input | Expected |
            | --- | --- |
            | a | b |

            ```csharp
            var x = 1;
            var y = 2;
            ```
            """;

        Assert.Equal(PageStorage, Storage.FromMarkdown(markdown));
    }

    [Fact]
    public void Storage_EscapesTextAndCdata()
    {
        Assert.Equal(
            "<p>a &lt;b&gt; &amp; \"c\"</p><ac:structured-macro ac:name=\"code\"><ac:plain-text-body><![CDATA[x]]]]><![CDATA[>y]]></ac:plain-text-body></ac:structured-macro>",
            Storage.FromMarkdown("a <b> & \"c\"\n\n```\nx]]>y\n```"));
    }

    [Fact]
    public void ParagraphLines_JoinWithASpace()
    {
        var adf = Adf.FromMarkdown("one\ntwo");

        Assert.Equal("one two", adf["content"]![0]!["content"]![0]!["text"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(">> a nested quote")]
    [InlineData("> - a list in a quote")]
    [InlineData("- one\n  - nested")]
    [InlineData("![logo](logo.png)")]
    [InlineData("<div>html</div>")]
    [InlineData("| a | b |\n| c | d |")]
    public void OutOfSubsetMarkdown_BecomesACodeBlockHoldingTheOriginal(string markdown)
    {
        var text = string.Concat(Adf.FromMarkdown(markdown)["content"]!.AsArray()
            .Select(b => b!["type"]!.GetValue<string>() == "codeBlock" ? b["content"]![0]!["text"]!.GetValue<string>() : "")
            .Where(t => t.Length > 0)
            .Select((t, i) => i == 0 ? t : "\n" + t));

        Assert.Contains(markdown.Split('\n')[^1], text, StringComparison.Ordinal);
        Assert.Contains("codeBlock", Adf.FromMarkdown(markdown).ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void OutOfSubsetMarkdown_KeepsEveryLine()
    {
        var markdown = "intro\n\n<div>a</div>\n<p>b</p>\n\nafter";

        var back = Adf.ToMarkdown(Adf.FromMarkdown(markdown));

        Assert.Equal("intro\n\n```\n<div>a</div>\n<p>b</p>\n```\n\nafter", back);
    }

    [Fact]
    public void Blockquote_RoundTrips_AsTheSpikeSentIt()
    {
        const string markdown = "> Users **sign in**.\n>\n> Second paragraph.";
        var expected = JsonNode.Parse("""
            {"version":1,"type":"doc","content":[{"type":"blockquote","content":[
              {"type":"paragraph","content":[{"type":"text","text":"Users "},{"type":"text","text":"sign in","marks":[{"type":"strong"}]},{"type":"text","text":"."}]},
              {"type":"paragraph","content":[{"type":"text","text":"Second paragraph."}]}]}]}
            """)!;

        var adf = Adf.FromMarkdown(markdown);

        AssertSameJson(expected, adf);
        Assert.Equal(markdown, Adf.ToMarkdown(adf));
        Assert.Equal("<blockquote><p>Users <strong>sign in</strong>.</p><p>Second paragraph.</p></blockquote>", Storage.FromMarkdown(markdown));
    }

    [Fact]
    public void Blockquote_LinesWithoutASpaceAndContinuedLines_AreOneParagraph()
    {
        Assert.Equal("> one two", Adf.ToMarkdown(Adf.FromMarkdown(">one\n> two")));
    }

    [Fact]
    public void UnknownAdfNode_BecomesACodeBlockWithItsJson()
    {
        var panel = """{"type":"panel","attrs":{"panelType":"info"},"content":[{"type":"paragraph","content":[{"type":"text","text":"note"}]}]}""";
        var doc = JsonNode.Parse("""{"version":1,"type":"doc","content":[""" + panel + "]}")!;

        Assert.Equal("```json\n" + panel + "\n```", Adf.ToMarkdown(doc));
    }

    [Fact]
    public void UnknownInlineNodeOrMark_KeepsTheWholeBlockAsJson()
    {
        var paragraph = """{"type":"paragraph","content":[{"type":"text","text":"a","marks":[{"type":"underline"}]}]}""";
        var doc = JsonNode.Parse("""{"version":1,"type":"doc","content":[""" + paragraph + "]}")!;

        Assert.Equal("```json\n" + paragraph + "\n```", Adf.ToMarkdown(doc));
    }

    [Fact]
    public void EmptyDocument_IsEmptyMarkdown()
    {
        Assert.Equal(string.Empty, Adf.ToMarkdown(Adf.FromMarkdown(string.Empty)));
    }
}
