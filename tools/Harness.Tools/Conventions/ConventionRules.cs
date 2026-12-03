using System.Text.Json;
using System.Text.RegularExpressions;
using Harness.Tools.Hooks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Harness.Tools.Conventions.SourceFile;

namespace Harness.Tools.Conventions;

/// <summary>
/// The convention rules for a generated project. Every rule works on syntax only, so it is fast and
/// needs no build, but it also cannot see types: a rule matches names as they are written.
/// </summary>
internal static partial class ConventionRules
{
    public static readonly IReadOnlyList<string> DefaultCategories = ["smoke", "regression", "chaos"];

    private static readonly Layer[] AnyLayer =
        [Layer.Tests, Layer.Setup, Layer.Pages, Layer.Apis, Layer.Dbs, Layer.Helpers, Layer.Utils, Layer.Config, Layer.Framework];

    private static readonly Layer[] FrameworkLayers =
        [Layer.Pages, Layer.Apis, Layer.Dbs, Layer.Helpers, Layer.Utils, Layer.Config, Layer.Framework];

    private static readonly Layer[] TestLayers = [Layer.Tests, Layer.Setup];
    private static readonly Layer[] TestsOnly = [Layer.Tests];
    private static readonly Layer[] PagesOnly = [Layer.Pages];
    private static readonly Layer[] UtilsOnly = [Layer.Utils];
    private static readonly Layer[] Business = [Layer.Pages, Layer.Apis, Layer.Dbs, Layer.Helpers];

    private static readonly string[] SkipCalls = ["Ignore", "Inconclusive", "Skip", "SkipWhen", "SkipUnless"];
    private static readonly string[] AssertTypes = ["Assert", "ClassicAssert", "StringAssert", "CollectionAssert"];
    private static readonly string[] HttpTypes = ["HttpClient", "HttpRequestMessage", "APIRequest", "IAPIRequestContext"];
    private static readonly string[] OutputTypes = ["Console", "Debug", "Trace"];
    private static readonly string[] UrlCalls =
        ["GotoAsync", "WaitForURLAsync", "ToHaveURLAsync", "GetAsync", "PostAsync", "PutAsync", "PatchAsync", "DeleteAsync", "HeadAsync", "FetchAsync"];

    private static readonly string[] SelectorCalls =
        ["Locator", "FrameLocator", "QuerySelectorAsync", "QuerySelectorAllAsync", "WaitForSelectorAsync"];

    private static readonly string[] InternalNamespaces = ["Microsoft.Playwright.Core", "Microsoft.Playwright.Transport", "Microsoft.Playwright.Helpers"];

    private static readonly string[] TestNamespaces =
    [
        "NUnit", "Xunit", "Microsoft.VisualStudio.TestTools", "Microsoft.Playwright.NUnit", "Microsoft.Playwright.Xunit", "Microsoft.Playwright.MSTest",
    ];

    private static readonly string[] TestPackages =
    [
        "NUnit", "xunit", "MSTest", "Microsoft.NET.Test.Sdk", "Microsoft.Playwright.NUnit", "Microsoft.Playwright.Xunit", "Microsoft.Playwright.MSTest",
    ];

    // Adapter and harness bases that start a browser, and those that give no page.
    private static readonly string[] BrowserBases = ["UiTest", "PageTest", "ContextTest", "BrowserTest"];
    private static readonly string[] BrowserlessBases = ["ApiTest", "PlaywrightTest"];

    private static readonly string[] BusinessNamespaceSegments = ["Pages", "Apis", "Dbs", "Helpers"];

    internal static readonly string[] DefaultLocatorSuffixes =
    [
        "Button", "Input", "Link", "Header", "Heading", "Text", "Image", "Icon", "Checkbox", "Radio", "Dropdown", "List",
        "Table", "Row", "Cell", "Form", "Message", "Tab", "Card", "Modal", "Section",
    ];

    private static readonly string[] ActionCalls =
    [
        "ClickAsync", "DblClickAsync", "FillAsync", "TypeAsync", "PressAsync", "PressSequentiallyAsync", "CheckAsync", "UncheckAsync",
        "SetCheckedAsync", "SelectOptionAsync", "SetInputFilesAsync", "HoverAsync", "TapAsync", "DragToAsync", "ClearAsync", "GotoAsync",
    ];

    private static readonly Dictionary<string, string> FrameworkAttributes = new(StringComparer.Ordinal)
    {
        ["Test"] = "nunit", ["TestCase"] = "nunit", ["TestCaseSource"] = "nunit", ["TestFixture"] = "nunit", ["Category"] = "nunit",
        ["Explicit"] = "nunit", ["SetUp"] = "nunit", ["TearDown"] = "nunit", ["OneTimeSetUp"] = "nunit", ["OneTimeTearDown"] = "nunit",
        ["Parallelizable"] = "nunit",
        ["Fact"] = "xunit", ["Trait"] = "xunit", ["InlineData"] = "xunit", ["MemberData"] = "xunit", ["ClassData"] = "xunit",
        ["TestMethod"] = "mstest", ["DataTestMethod"] = "mstest", ["DataRow"] = "mstest", ["TestClass"] = "mstest",
        ["TestCategory"] = "mstest", ["TestInitialize"] = "mstest", ["TestCleanup"] = "mstest", ["ClassInitialize"] = "mstest",
        ["Parallelize"] = "mstest",
    };

    public static IReadOnlyList<ConventionRule> All { get; } =
    [
        new("no-skipped-test", Severity.Fail, ConventionGroup.Hard,
            "A skipped test hides a gap. Fix it, delete it, or track the defect with a bug: category instead of skipping.",
            TestLayers, NoSkippedTest),
        new("no-hard-wait", Severity.Fail, ConventionGroup.Hard,
            "Fixed sleeps make tests slow and flaky. Wait for a condition with Expect or a locator wait; a retry helper in Utils may sleep.",
            [Layer.Tests, Layer.Setup, .. Business], NoHardWait),
        new("no-try-outside-utils", Severity.Fail, ConventionGroup.AntiPattern,
            "try/catch in tests, test setup and business classes swallows failures. Put deliberate error handling in a Utils helper.",
            [Layer.Tests, Layer.Setup, .. Business], NoTry),
        new("playwright-internal-api", Severity.Fail, ConventionGroup.Hard,
            "Playwright's internal namespaces are not a public API and break on upgrade.",
            AnyLayer, PlaywrightInternal, Exemptable: false, Baselinable: false),
        new("no-assertion-in-test", Severity.Fail, ConventionGroup.Architecture,
            "Tests read as steps; checks live in page, API or DB classes as Verify* methods.",
            TestsOnly, NoAssertionInTest),
        new("no-locator-in-test", Severity.Fail, ConventionGroup.Architecture,
            "Locators belong to page classes, so a UI change is fixed in one place.",
            TestsOnly, NoLocatorInTest),
        new("no-navigation-in-test", Severity.Warn, ConventionGroup.Architecture,
            "Navigation belongs to the page class: call its NavigateAsync.",
            TestsOnly, (f, _) => Calls(f, c => Name(c) == "GotoAsync")),
        new("hard-coded-app-url", Severity.Warn, ConventionGroup.AntiPattern,
            "The application's address comes from BASE_URL (API_URL for its API). Navigate with a relative path and check a URL with a Regex on its path, so the same tests run against every environment.",
            AnyLayer, HardCodedAppUrl),
        new("page-goto-owner", Severity.Warn, ConventionGroup.Architecture,
            "A page navigates to itself only in NavigateAsync; going elsewhere belongs to the page that is opened.",
            PagesOnly, PageGotoOwner),
        new("no-http-in-test", Severity.Fail, ConventionGroup.Architecture,
            "HTTP calls belong to API classes in the framework project.",
            TestsOnly, NoHttpInTest),
        new("no-id-engine-prefix", Severity.Fail, ConventionGroup.AntiPattern,
            "Use GetByRole, GetByLabel or GetByTestId, or a #id CSS selector, instead of the id= engine prefix.",
            PagesOnly, NoIdEnginePrefix),
        new("brittle-selector", Severity.Warn, ConventionGroup.AntiPattern,
            "XPath, chains of styling classes and selectors of more than four steps break on any markup change. Use GetByRole, GetByLabel or GetByTestId, or a short CSS selector on a stable id or attribute.",
            AnyLayer, BrittleSelector),
        new("no-console-output", Severity.Fail, ConventionGroup.AntiPattern,
            "Console output is lost in parallel runs. Use the test framework's output or a logger in Utils.",
            [Layer.Tests, Layer.Setup, Layer.Pages, Layer.Apis, Layer.Dbs], NoConsoleOutput),
        new("no-persistent-dialog-handler", Severity.Fail, ConventionGroup.Hard,
            "A lambda added to Page.Dialog is never removed and handles every later dialog. Add a named handler, run the action, then remove it with -=.",
            PagesOnly, NoPersistentDialogHandler),
        new("locator-in-method-body", Severity.Warn, ConventionGroup.Style,
            "Declare each locator once as a private ILocator property (or a method returning ILocator) and use it from actions.",
            PagesOnly, LocatorInMethodBody),
        new("timeout-literal", Severity.Warn, ConventionGroup.AntiPattern,
            "A timeout number hides why it is needed. Name it in a Timeouts constant in Config.",
            Business, TimeoutLiteral),
        new("secret-literal", Severity.Fail, ConventionGroup.Hard,
            "Secrets come from environment variables or user-secrets, never from source.",
            AnyLayer, SecretLiteral, Exemptable: false, Baselinable: false),
        new("secrets-remembered", Severity.Fail, ConventionGroup.AntiPattern,
            "Utils/Secrets hands out credentials, so it calls Redaction.Remember(value) on each one; otherwise traces and browser diagnostics can't mask them. A project made before Redaction existed adds it with scaffold --only Utils/Redaction.cs.",
            UtilsOnly, SecretsRemembered),
        new("credential-literal", Severity.Warn, ConventionGroup.AntiPattern,
            "A credential is written into code. Read it with Secrets.Get, which masks it in traces and diagnostics; give a made-up value a name that says so, such as wrongPassword.",
            AnyLayer, CredentialLiteral),
        new("secret-in-test-data", Severity.Fail, ConventionGroup.Hard,
            "A test data field named like a secret (password, token, api_key…) holds a value. Read real credentials with Secrets.Get, which masks them; name a made-up value for what it is, such as wrongPassword.",
            [], File: null, Repository: SecretInTestData, Exemptable: false, Baselinable: false),
        new("test-data-pairing", Severity.Fail, ConventionGroup.Architecture,
            "Each test class has its data in resources/testData/<Feature>TestData.json.",
            TestsOnly, TestDataPairing),
        new("test-data-source", Severity.Fail, ConventionGroup.Architecture,
            "A test class loads only its own data file, through TestData.Load(\"<Feature>\").",
            TestsOnly, TestDataSource),
        new("no-test-data-in-business-layer", Severity.Fail, ConventionGroup.Architecture,
            "Page, API and DB classes take data as parameters; only tests load test data.",
            Business, NoTestDataInBusinessLayer),
        new("test-class-naming", Severity.Warn, ConventionGroup.Style,
            "A test class is named <Feature>Tests and lives in <Feature>Tests.cs, so its data file can be found.",
            TestsOnly, TestClassNaming),
        new("category-vocabulary", Severity.Warn, ConventionGroup.Style,
            "Categories drive the CI filters; use the project vocabulary (.harness/project.json), bug:<id> or tc:<id>.",
            TestLayers, CategoryVocabulary),
        new("locator-naming", Severity.Fail, ConventionGroup.Style,
            "Locator members are PascalCase and end in their element kind (EmailInput, SaveButton), so actions read clearly.",
            PagesOnly, LocatorNaming),
        new("locator-visibility", Severity.Fail, ConventionGroup.Architecture,
            "Locators are private; tests use the page's actions and Verify* methods.",
            PagesOnly, LocatorVisibility),
        new("anatomy-spacing", Severity.Fail, ConventionGroup.Style,
            "Members are separated by one blank line.",
            Business, AnatomySpacing),
        new("layer-boundary", Severity.Fail, ConventionGroup.Architecture,
            "The framework project must not depend on a test framework or on the tests, and Utils/Config must not depend on business classes.",
            FrameworkLayers, LayerBoundary, TestPackagesInFrameworkProjects),
        new("no-base-page", Severity.Fail, ConventionGroup.Architecture,
            "Pages compose shared parts instead of inheriting from a base page; implementing an interface is fine.",
            PagesOnly, NoBasePage),
        new("test-logic", Severity.Fail, ConventionGroup.AntiPattern,
            "A test is a straight line of steps. Branches and loops belong in data (one row per case) or in helpers.",
            TestsOnly, TestLogic),
        new("test-without-verify", Severity.Warn, ConventionGroup.AntiPattern,
            "A test that only acts proves nothing: it passes when the product ignores the action. Call at least one Verify* method.",
            TestsOnly, TestWithoutVerify),
        new("async-discipline", Severity.Fail, ConventionGroup.Hard,
            "Blocking on async code (.Result, .Wait(), GetResult()) or async void deadlocks and loses exceptions.",
            AnyLayer, AsyncDiscipline),
        new("async-naming", Severity.Fail, ConventionGroup.Style,
            "A method returning Task or ValueTask ends in Async.",
            AnyLayer, AsyncNaming),
        new("action-verify-separation", Severity.Warn, ConventionGroup.Architecture,
            "Verify* methods only check, and actions never assert, so a test shows what it does and what it checks.",
            [Layer.Pages, Layer.Apis, Layer.Dbs], ActionVerifySeparation),
        new("mixed-test-frameworks", Severity.Fail, ConventionGroup.Hard,
            "A project uses one test framework, the one recorded in .harness/project.json.",
            TestLayers, MixedTestFrameworks),
        new("test-base-class", Severity.Warn, ConventionGroup.Architecture,
            "A test in Api/ derives from ApiTest, which starts no browser; a test in Ui/ derives from UiTest, which gives it a page.",
            TestsOnly, TestBaseClass),
        new("extension-placement", Severity.Fail, ConventionGroup.Architecture,
            "Extension members are technical plumbing and live only in src/<Name>.Framework/Utils/Extensions/. Business steps belong in a page or Api class.",
            AnyLayer, ExtensionPlacement),
        new("extension-naming", Severity.Warn, ConventionGroup.Style,
            "A class that declares extensions is named <ExtendedType>Extensions, in a file of the same name.",
            UtilsOnly, ExtensionNaming),
        new("no-assertion-in-extension", Severity.Fail, ConventionGroup.AntiPattern,
            "Extensions never assert; checks live in Verify* methods on business classes. Throw from an extension if arrangement fails.",
            UtilsOnly, NoAssertionInExtension),
        new("no-element-locator-extension", Severity.Fail, ConventionGroup.Architecture,
            "An extension that names a specific element (a label, a name, a selector) is a page member in disguise. Declare that locator in its page; extensions take selectors as parameters.",
            UtilsOnly, NoElementLocatorExtension),
        new("test-data-folder", Severity.Fail, ConventionGroup.Architecture,
            "Test data lives in resources/testData (camelCase); a resources/test-data folder is not copied to the output.",
            [], File: null, Repository: TestDataFolder),
    ];

    public static ConventionRule ById(string id) => All.First(r => r.Id == id);

    // ── file checks ──────────────────────────────────────────────────────

    private static IEnumerable<RuleHit> NoSkippedTest(SourceFile f, RuleContext _)
    {
        foreach (var attribute in f.Nodes<AttributeSyntax>())
        {
            var skipArgument = attribute.ArgumentList?.Arguments.Any(a => a.NameEquals?.Name.Identifier.Text is "Skip" or "SkipWhen" or "SkipUnless") == true;
            if (AttributeName(attribute) is "Ignore" or "Explicit" || skipArgument)
            {
                yield return Hit(attribute);
            }
        }

        foreach (var hit in Calls(f, c => ReceiverIs(c, "Assert") && SkipCalls.Contains(Name(c))))
        {
            yield return hit;
        }
    }

    private static IEnumerable<RuleHit> NoHardWait(SourceFile f, RuleContext _) => Calls(f, c =>
        Name(c) == "WaitForTimeoutAsync"
        || (Name(c) == "Sleep" && ReceiverIs(c, "Thread"))
        || (Name(c) == "Delay" && ReceiverIs(c, "Task")));

    // Setup may clean up with try/finally (UiTest always writes its diagnostics); only a catch swallows.
    private static IEnumerable<RuleHit> NoTry(SourceFile f, RuleContext _) =>
        f.Nodes<TryStatementSyntax>()
            .Where(t => f.Layer != Layer.Setup || t.Catches.Count > 0)
            .Select(t => new RuleHit(LineOf(t.TryKeyword)));

    private static IEnumerable<RuleHit> PlaywrightInternal(SourceFile f, RuleContext _) =>
        f.Nodes<QualifiedNameSyntax>()
            .Where(n => n.Parent is not QualifiedNameSyntax)
            .Where(n => InternalNamespaces.Any(ns => IsNamespaceOrChild(Unglobal(n.ToString()), ns)))
            .Select(Hit);

    private static IEnumerable<RuleHit> NoAssertionInTest(SourceFile f, RuleContext _) => Calls(f, IsAssertion);

    private static bool IsAssertion(InvocationExpressionSyntax c) =>
        IsExpect(c)
        || Name(c) == "Should"
        || (AssertTypes.Any(t => ReceiverIs(c, t)) && !(ReceiverIs(c, "Assert") && SkipCalls.Contains(Name(c))));

    private static IEnumerable<RuleHit> NoLocatorInTest(SourceFile f, RuleContext _) => Calls(f, IsLocatorCall);

    private static IEnumerable<RuleHit> PageGotoOwner(SourceFile f, RuleContext _) => Calls(f, c =>
        Name(c) == "GotoAsync" && EnclosingMember(c) is not MethodDeclarationSyntax { Identifier.Text: "NavigateAsync" });

    // shortcut: only URLs written at the call; a URL kept in a constant isn't seen.
    private static IEnumerable<RuleHit> HardCodedAppUrl(SourceFile f, RuleContext _) =>
        Calls(f, c => UrlCalls.Contains(Name(c)) && IsAbsoluteUrl(UrlText(c.ArgumentList.Arguments.FirstOrDefault()?.Expression)))
            .Concat(f.Nodes<AssignmentExpressionSyntax>()
                .Where(a => AssignedName(a.Left) is "BaseURL" or "BaseAddress" && IsAbsoluteUrl(UrlText(a.Right)))
                .Select(Hit));

    // A literal, or the literal a new Uri(...) is made from.
    private static string? UrlText(ExpressionSyntax? expression) => expression switch
    {
        BaseObjectCreationExpressionSyntax creation => LiteralText(creation.ArgumentList?.Arguments.FirstOrDefault()?.Expression),
        _ => LiteralText(expression),
    };

    // An http(s) address whose host is written out; a host that comes from a hole is configured.
    private static bool IsAbsoluteUrl(string? text)
    {
        var scheme = text is null ? -1
            : text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? 7
            : text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? 8
            : -1;
        if (scheme < 0)
        {
            return false;
        }

        var end = text!.IndexOfAny(['/', '?', '#'], scheme);
        return !text[scheme..(end < 0 ? text.Length : end)].Contains(Hole, StringComparison.Ordinal);
    }

    private static string? AssignedName(ExpressionSyntax left) => left switch
    {
        IdentifierNameSyntax identifier => identifier.Identifier.Text,
        MemberAccessExpressionSyntax member => member.Name.Identifier.Text,
        _ => null,
    };

    private static IEnumerable<RuleHit> NoHttpInTest(SourceFile f, RuleContext _) =>
        f.Nodes<IdentifierNameSyntax>().Where(i => HttpTypes.Contains(i.Identifier.Text)).Select(Hit)
            .Concat(Calls(f, c => Name(c) == "FetchAsync"));

    private static IEnumerable<RuleHit> NoIdEnginePrefix(SourceFile f, RuleContext _) => Calls(f, c =>
        Name(c) == "Locator"
        && c.ArgumentList.Arguments.FirstOrDefault()?.Expression is LiteralExpressionSyntax literal
        && literal.IsKind(SyntaxKind.StringLiteralExpression)
        && literal.Token.ValueText.TrimStart().StartsWith("id=", StringComparison.OrdinalIgnoreCase));

    // .First and .Nth() are left alone: where position is the identity (a sorted list), they are right.
    private static IEnumerable<RuleHit> BrittleSelector(SourceFile f, RuleContext _) => Calls(f, c =>
        SelectorCalls.Contains(Name(c))
        && LiteralText(c.ArgumentList.Arguments.FirstOrDefault()?.Expression) is { } selector
        && Selectors.IsBrittle(selector));

    private static IEnumerable<RuleHit> NoConsoleOutput(SourceFile f, RuleContext _) => Calls(f, c =>
        Name(c).StartsWith("Write", StringComparison.Ordinal) && OutputTypes.Any(t => ReceiverIs(c, t)));

    private static IEnumerable<RuleHit> NoPersistentDialogHandler(SourceFile f, RuleContext _) =>
        f.Nodes<AssignmentExpressionSyntax>()
            .Where(a => a.IsKind(SyntaxKind.AddAssignmentExpression)
                && a.Right is AnonymousFunctionExpressionSyntax
                && a.Left switch
                {
                    MemberAccessExpressionSyntax member => member.Name.Identifier.Text == "Dialog",
                    IdentifierNameSyntax name => name.Identifier.Text == "Dialog",
                    _ => false,
                })
            .Select(Hit);

    private static IEnumerable<RuleHit> ExtensionPlacement(SourceFile f, RuleContext _) =>
        f.Layer == Layer.Utils && f.RelativePath.Replace('\\', '/').Contains("/Utils/Extensions/", StringComparison.Ordinal)
            ? []
            : f.ExtensionDeclarations.Select(Hit);

    private static IEnumerable<RuleHit> ExtensionNaming(SourceFile f, RuleContext _) =>
        f.ExtensionClasses
            .Where(c => !c.Identifier.Text.EndsWith("Extensions", StringComparison.Ordinal)
                || c.Identifier.Text != Path.GetFileNameWithoutExtension(f.RelativePath))
            .Select(Hit);

    private static IEnumerable<RuleHit> NoAssertionInExtension(SourceFile f, RuleContext _) => Calls(f, c =>
        IsInExtension(c)
        && (IsExpect(c) || Name(c) == "Should" || AssertTypes.Any(t => ReceiverIs(c, t))));

    // Generic helpers take the selector as a parameter; a string literal in the locator call names one element.
    private static IEnumerable<RuleHit> NoElementLocatorExtension(SourceFile f, RuleContext _) => Calls(f, c =>
        IsInExtension(c)
        && IsLocatorCall(c)
        && c.ArgumentList.DescendantNodes().OfType<LiteralExpressionSyntax>().Any(l => l.IsKind(SyntaxKind.StringLiteralExpression)));

    private static IEnumerable<RuleHit> LocatorInMethodBody(SourceFile f, RuleContext _) => Calls(f, c =>
        IsLocatorCall(c) && EnclosingMember(c) switch
        {
            ConstructorDeclarationSyntax => true,
            MethodDeclarationSyntax method => !IsLocatorType(method.ReturnType),
            _ => false,
        });

    private static IEnumerable<RuleHit> TimeoutLiteral(SourceFile f, RuleContext _) =>
        f.Nodes<AssignmentExpressionSyntax>()
            .Where(a => a.IsKind(SyntaxKind.SimpleAssignmentExpression)
                && a.Left is IdentifierNameSyntax { Identifier.Text: "Timeout" }
                && a.Right is LiteralExpressionSyntax literal
                && literal.IsKind(SyntaxKind.NumericLiteralExpression))
            .Select(Hit);

    private static IEnumerable<RuleHit> SecretLiteral(SourceFile f, RuleContext _) =>
        SecretScanner.Scan(f.Text).Select(s => new RuleHit(s.Line, "[redacted]", s.HighConfidence ? Severity.Fail : Severity.Warn));

    private static IEnumerable<RuleHit> SecretsRemembered(SourceFile f, RuleContext context)
    {
        if (!Path.GetFileName(f.RelativePath).Equals("Secrets.cs", StringComparison.Ordinal))
        {
            return [];
        }

        var classes = f.Nodes<ClassDeclarationSyntax>().Where(c => c.Identifier.Text == "Secrets").ToList();
        if (classes.Count == 0 || HasRememberCall(classes[0].SyntaxTree.GetCompilationUnitRoot()))
        {
            return [];
        }

        // A partial Secrets may call Remember from another part in the same folder.
        if (classes.Any(c => c.Modifiers.Any(SyntaxKind.PartialKeyword)))
        {
            var self = Path.GetFullPath(Path.Combine(context.Root, f.RelativePath));
            var folder = Path.GetDirectoryName(self)!;
            var parts = Directory.EnumerateFiles(folder, "*.cs")
                .Where(p => !Path.GetFullPath(p).Equals(self, StringComparison.OrdinalIgnoreCase))
                .Select(ReadOrNull)
                .Where(t => t is not null && t.Contains("partial", StringComparison.Ordinal) && t.Contains("Secrets", StringComparison.Ordinal))
                .Select(t => CSharpSyntaxTree.ParseText(t!).GetCompilationUnitRoot())
                .Where(u => u.DescendantNodes().OfType<ClassDeclarationSyntax>()
                    .Any(c => c.Identifier.Text == "Secrets" && c.Modifiers.Any(SyntaxKind.PartialKeyword)));
            if (parts.Any(HasRememberCall))
            {
                return [];
            }
        }

        return classes.Select(c => new RuleHit(LineOf(c.Identifier)));
    }

    // Names match exactly, as in secret-in-test-data: password is a credential, wrongPassword names a made-up value.
    private static IEnumerable<RuleHit> CredentialLiteral(SourceFile f, RuleContext _)
    {
        var named = f.Root.DescendantNodes().Select<SyntaxNode, (string? Name, ExpressionSyntax? Value)>(n => n switch
        {
            ParameterSyntax p => (p.Identifier.Text, p.Default?.Value),
            VariableDeclaratorSyntax v => (v.Identifier.Text, v.Initializer?.Value),
            PropertyDeclarationSyntax p => (p.Identifier.Text, p.Initializer?.Value ?? p.ExpressionBody?.Expression),
            ArgumentSyntax { NameColon: { } colon } a => (colon.Name.Identifier.Text, a.Expression),
            AssignmentExpressionSyntax a when a.IsKind(SyntaxKind.SimpleAssignmentExpression) => (AssignedName(a.Left), a.Right),
            _ => (null, null),
        }).Where(x => x.Name is not null && x.Value is not null
            && SecretFieldNames.Contains(NormalizeFieldName(x.Name)) && IsWrittenCredential(x.Value))
            .Select(x => x.Value!);

        var typed = f.Invocations
            .Where(c => Name(c) is "FillAsync" or "PressSequentiallyAsync" or "TypeAsync"
                && c.Expression is MemberAccessExpressionSyntax member
                && Field(member.Expression).Contains("password", StringComparison.OrdinalIgnoreCase))
            .Select(c => c.ArgumentList.Arguments.FirstOrDefault()?.Expression)
            .Where(IsWrittenCredential)
            .Select(v => v!);

        // A sign-in call given the password positionally: LoginAsync("user", "secret"). The name is the only clue
        // without a semantic model, so only the second argument of a Login/LogIn/SignIn/Authenticate call counts.
        var signIn = f.Invocations
            .Where(c => SignInCall().IsMatch(Name(c)) && c.ArgumentList.Arguments.Count >= 2)
            .Select(c => c.ArgumentList.Arguments[1])
            .Where(a => a.NameColon is null && IsWrittenCredential(a.Expression))
            .Select(a => a.Expression);

        // The line with every credential on it masked, so each finding keeps its own baseline fingerprint.
        // A value cut off by the excerpt's length can't be masked in place, so then the whole excerpt is.
        return named.Concat(typed).Concat(signIn).GroupBy(LineOf).SelectMany(line =>
        {
            var excerpt = f.ExcerptAt(line.Key);
            var literals = line.Select(v => v.ToString()).ToList();
            var masked = literals.All(l => excerpt.Contains(l, StringComparison.Ordinal))
                ? literals.Aggregate(excerpt, (text, l) => text.Replace(l, "\"[redacted]\"", StringComparison.Ordinal))
                : "[redacted]";
            return line.Select(_ => new RuleHit(line.Key, masked));
        });
    }

    // A value written out in full: not empty, not built at run time, and not the name of the
    // environment variable that holds it (APP_PASSWORD).
    private static bool IsWrittenCredential(ExpressionSyntax? value) =>
        LiteralText(value) is { Length: > 0 } text && !text.Contains(Hole, StringComparison.Ordinal) && !EnvironmentName().IsMatch(text);

    // What a fill targets: the last member name, or the selector or label of a Locator or GetBy* call,
    // so passwordResetPage.EmailInput is an email field.
    private static string Field(ExpressionSyntax receiver) => receiver switch
    {
        MemberAccessExpressionSyntax member => member.Name.Identifier.Text,
        IdentifierNameSyntax identifier => identifier.Identifier.Text,
        InvocationExpressionSyntax call when IsLocatorCall(call) => LiteralText(call.ArgumentList.Arguments.FirstOrDefault()?.Expression) ?? string.Empty,
        _ => string.Empty,
    };

    // A sibling that can't be read is skipped: the rule then reports what it can see.
    private static string? ReadOrNull(string path)
    {
        try
        {
            return System.IO.File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // Redaction.Remember, qualified, through an alias, or as a method group; or a bare Remember that the
    // class doesn't declare itself, so it comes from a using static, local or global. Comments don't count.
    private static bool HasRememberCall(CompilationUnitSyntax unit)
    {
        var redaction = unit.DescendantNodes().OfType<UsingDirectiveSyntax>()
            .Where(u => u.Alias is not null && u.Name?.ToString().Split('.')[^1] == "Redaction")
            .Select(u => u.Alias!.Name.Identifier.Text)
            .Append("Redaction")
            .ToHashSet(StringComparer.Ordinal);
        var declaresRemember = unit.DescendantNodes().OfType<MethodDeclarationSyntax>().Any(m => m.Identifier.Text == "Remember");
        return unit.DescendantNodes().OfType<SimpleNameSyntax>().Any(n => n.Identifier.Text == "Remember" && n.Parent switch
        {
            MemberAccessExpressionSyntax m when m.Name == n => redaction.Contains(m.Expression.ToString().Split('.')[^1]),
            MemberAccessExpressionSyntax => false,
            _ => !declaresRemember,
        });
    }

    private static IEnumerable<RuleHit> TestDataPairing(SourceFile f, RuleContext context)
    {
        var testClass = f.TestClasses.FirstOrDefault();
        if (testClass is null || System.IO.File.Exists(Path.Combine(context.Root, context.Layers.TestDataFolder, f.Feature(context.Settings.TestClassSuffix) + "TestData.json")))
        {
            return [];
        }

        return [new RuleHit(LineOf(testClass.Identifier))];
    }

    private static IEnumerable<RuleHit> TestDataSource(SourceFile f, RuleContext context) => Calls(f, c =>
        (Name(c) == "Load" && ReceiverIs(c, "TestData") && !IsStringLiteral(c.ArgumentList.Arguments.FirstOrDefault()?.Expression, f.Feature(context.Settings.TestClassSuffix)))
        || ReceiverIs(c, "File"));

    private static IEnumerable<RuleHit> NoTestDataInBusinessLayer(SourceFile f, RuleContext _) =>
        Calls(f, c => Name(c) == "Load" && ReceiverIs(c, "TestData"))
            .Concat(f.Nodes<LiteralExpressionSyntax>()
                .Where(l => l.IsKind(SyntaxKind.StringLiteralExpression) && l.Token.ValueText.Contains("testData", StringComparison.OrdinalIgnoreCase))
                .Select(Hit));

    private static IEnumerable<RuleHit> TestClassNaming(SourceFile f, RuleContext context)
    {
        var fileName = Path.GetFileNameWithoutExtension(f.RelativePath);
        return f.TestClasses
            .Where(c => !c.Identifier.Text.EndsWith(context.Settings.TestClassSuffix, StringComparison.Ordinal) || c.Identifier.Text != fileName)
            .Select(c => new RuleHit(LineOf(c.Identifier)));
    }

    private static IEnumerable<RuleHit> CategoryVocabulary(SourceFile f, RuleContext context) =>
        f.Categories()
            .Where(c => !context.Categories.Contains(c.Category, StringComparer.Ordinal) && !LinkCategory().IsMatch(c.Category))
            .Select(c => Hit(c.Attribute));

    private static IEnumerable<RuleHit> LocatorNaming(SourceFile f, RuleContext context) =>
        LocatorMembers(f)
            .Where(m => !PascalCase().IsMatch(m.Name.Text) || (context.Settings.LocatorSuffixes.Count > 0 && !context.Settings.LocatorSuffixes.Any(s => m.Name.Text.EndsWith(s, StringComparison.Ordinal))))
            .Select(m => new RuleHit(LineOf(m.Name)));

    private static IEnumerable<RuleHit> LocatorVisibility(SourceFile f, RuleContext _) =>
        LocatorMembers(f)
            .Where(m => m.Modifiers.Any(t => t.Kind() is SyntaxKind.PublicKeyword or SyntaxKind.InternalKeyword or SyntaxKind.ProtectedKeyword))
            .Select(m => new RuleHit(LineOf(m.Name)));

    private static IEnumerable<RuleHit> AnatomySpacing(SourceFile f, RuleContext _)
    {
        foreach (var type in f.Nodes<BaseTypeDeclarationSyntax>())
        {
            if (type.OpenBraceToken.IsMissing || type.OpenBraceToken.IsKind(SyntaxKind.None))
            {
                continue;
            }

            var open = LineOf(type.OpenBraceToken);
            var close = LineOf(type.CloseBraceToken);
            for (var line = open + 2; line < close; line++)
            {
                if (string.IsNullOrWhiteSpace(f.Lines[line - 1]) && string.IsNullOrWhiteSpace(f.Lines[line - 2]))
                {
                    yield return new RuleHit(line);
                }
            }
        }
    }

    private static IEnumerable<RuleHit> LayerBoundary(SourceFile f, RuleContext _)
    {
        foreach (var directive in f.Nodes<UsingDirectiveSyntax>())
        {
            var name = Unglobal(directive.NamespaceOrType.ToString());
            var segments = name.Split('.');
            var testDependency = TestNamespaces.Any(ns => IsNamespaceOrChild(name, ns)) || segments.Contains("Tests");
            var businessDependency = f.Layer is Layer.Utils or Layer.Config && segments.Skip(1).Any(BusinessNamespaceSegments.Contains);
            if (testDependency || businessDependency)
            {
                yield return Hit(directive);
            }
        }
    }

    private static IEnumerable<RuleHit> NoBasePage(SourceFile f, RuleContext _)
    {
        foreach (var type in f.Nodes<ClassDeclarationSyntax>())
        {
            var name = type.Identifier.Text;
            var abstractOrNamed = type.Modifiers.Any(SyntaxKind.AbstractKeyword)
                || name.Contains("BasePage", StringComparison.Ordinal)
                || name.Contains("PageBase", StringComparison.Ordinal);
            var inherits = type.BaseList?.Types.Any(t => !InterfaceName().IsMatch(SimpleTypeName(t.Type))) == true;
            if (abstractOrNamed || inherits)
            {
                yield return new RuleHit(LineOf(type.Identifier));
            }
        }
    }

    private static IEnumerable<RuleHit> TestLogic(SourceFile f, RuleContext _) =>
        f.Root.DescendantNodes()
            .Where(n => n is IfStatementSyntax or SwitchStatementSyntax or ForStatementSyntax or CommonForEachStatementSyntax
                or WhileStatementSyntax or DoStatementSyntax or ConditionalExpressionSyntax or SwitchExpressionSyntax
                || n.IsKind(SyntaxKind.CoalesceExpression))
            .Select(Hit);

    // A project that turned no-assertion-in-test off keeps assertions in tests, so they count as checks too.
    private static IEnumerable<RuleHit> TestWithoutVerify(SourceFile f, RuleContext context) =>
        f.TestMethods
            .Where(m => !m.DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Any(c => Name(c).StartsWith(context.Settings.VerifyPrefix, StringComparison.Ordinal)
                    || (context.Settings.IsOff("no-assertion-in-test") && IsAssertion(c))))
            .Select(m => new RuleHit(LineOf(m.Identifier)));

    private static IEnumerable<RuleHit> AsyncDiscipline(SourceFile f, RuleContext _)
    {
        foreach (var access in f.Nodes<MemberAccessExpressionSyntax>())
        {
            if (access.Name.Identifier.Text == "Result" && access.Expression is InvocationExpressionSyntax call
                && Name(call).EndsWith("Async", StringComparison.Ordinal))
            {
                yield return Hit(access);
            }
        }

        foreach (var call in f.Invocations)
        {
            var blocksOnWait = Name(call) == "Wait" && call.Expression is MemberAccessExpressionSyntax && call.ArgumentList.Arguments.Count == 0;
            var blocksOnResult = Name(call) == "GetResult"
                && call.Expression is MemberAccessExpressionSyntax { Expression: InvocationExpressionSyntax awaiter }
                && Name(awaiter) == "GetAwaiter";
            if (blocksOnWait || blocksOnResult)
            {
                yield return Hit(call);
            }
        }

        foreach (var method in f.Nodes<MethodDeclarationSyntax>())
        {
            if (method.Modifiers.Any(SyntaxKind.AsyncKeyword) && method.ReturnType is PredefinedTypeSyntax predefined
                && predefined.Keyword.IsKind(SyntaxKind.VoidKeyword))
            {
                yield return new RuleHit(LineOf(method.Identifier));
            }
        }
    }

    private static IEnumerable<RuleHit> AsyncNaming(SourceFile f, RuleContext context)
    {
        HashSet<MethodDeclarationSyntax> spared = context.Settings.TestMethodAsync ? [] : [.. f.TestMethods];
        return f.Nodes<MethodDeclarationSyntax>()
            .Where(m => !m.Modifiers.Any(SyntaxKind.OverrideKeyword) && !spared.Contains(m)
                && SimpleTypeName(m.ReturnType) is "Task" or "ValueTask"
                && !m.Identifier.Text.EndsWith("Async", StringComparison.Ordinal))
            .Select(m => new RuleHit(LineOf(m.Identifier)));
    }

    private static IEnumerable<RuleHit> ActionVerifySeparation(SourceFile f, RuleContext context)
    {
        foreach (var method in f.Nodes<MethodDeclarationSyntax>())
        {
            var verifies = method.Identifier.Text.StartsWith(context.Settings.VerifyPrefix, StringComparison.Ordinal);
            foreach (var call in method.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (verifies ? ActionCalls.Contains(Name(call)) : IsExpect(call))
                {
                    yield return Hit(call);
                }
            }
        }
    }

    private static IEnumerable<RuleHit> MixedTestFrameworks(SourceFile f, RuleContext context)
    {
        string? first = null;
        var reportedMix = false;
        var reportedMismatch = false;
        foreach (var attribute in f.Nodes<AttributeSyntax>())
        {
            if (!FrameworkAttributes.TryGetValue(AttributeName(attribute), out var framework))
            {
                continue;
            }

            if (!reportedMismatch && context.Framework is { } expected && !string.Equals(framework, expected, StringComparison.OrdinalIgnoreCase))
            {
                reportedMismatch = true;
                yield return Hit(attribute);
            }

            first ??= framework;
            if (!reportedMix && framework != first)
            {
                reportedMix = true;
                yield return Hit(attribute);
            }
        }
    }

    private static IEnumerable<RuleHit> TestBaseClass(SourceFile f, RuleContext context)
    {
        string[]? wrong = context.Layers.TestFolder(f.RelativePath) switch
        {
            "Api" => BrowserBases,
            "Ui" => BrowserlessBases,
            _ => null,
        };
        if (wrong is null)
        {
            return [];
        }

        return f.Nodes<ClassDeclarationSyntax>()
            .Where(c => c.BaseList?.Types.Any(t => wrong.Contains(SimpleTypeName(t.Type))) == true)
            .Select(c => new RuleHit(LineOf(c.Identifier)));
    }

    // ── repository checks ────────────────────────────────────────────────

    // Compared without case, '_' or '-', so accessToken, ACCESS_TOKEN and access-token all match.
    private static readonly HashSet<string> SecretFieldNames =
        [.. Reports.ReportSecrets.SecretNames.Split('|').Select(NormalizeFieldName)];

    private static string NormalizeFieldName(string name) =>
        name.Replace("_", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

    // A non-empty string, or an array or object with one anywhere inside it. An array or object is read
    // to its end, so a secret-named field nested inside a flagged one isn't reported again.
    private static bool HoldsAString(ref Utf8JsonReader reader)
    {
        if (reader.TokenType is not (JsonTokenType.StartArray or JsonTokenType.StartObject))
        {
            return reader.TokenType == JsonTokenType.String && reader.ValueSpan.Length > 0;
        }

        var depth = reader.CurrentDepth;
        var found = false;
        while (reader.Read() && reader.CurrentDepth > depth)
        {
            found |= reader.TokenType == JsonTokenType.String && reader.ValueSpan.Length > 0;
        }

        return found;
    }

    private static List<Finding> SecretInTestData(ConventionRule rule, RuleContext context)
    {
        var findings = new List<Finding>();
        var folder = Path.Combine(context.Root, context.Layers.TestDataFolder);
        if (!Directory.Exists(folder))
        {
            return findings;
        }

        foreach (var file in Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(context.Root, file).Replace('\\', '/');
            // Utf8JsonReader rejects a byte order mark, which Windows PowerShell 5.1 and some editors write.
            var bytes = System.IO.File.ReadAllBytes(file);
            if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            {
                bytes = bytes[3..];
            }

            try
            {
                var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                while (reader.Read())
                {
                    if (reader.TokenType != JsonTokenType.PropertyName || !SecretFieldNames.Contains(NormalizeFieldName(reader.GetString()!)))
                    {
                        continue;
                    }

                    var name = reader.GetString()!;
                    var line = 1 + bytes.AsSpan(0, (int)reader.TokenStartIndex).Count((byte)'\n');
                    if (reader.Read() && HoldsAString(ref reader))
                    {
                        findings.Add(new Finding(rule.Id, rule.Severity, relative, line, rule.Why, $"\"{name}\": [redacted]"));
                    }
                }
            }
            catch (JsonException)
            {
                // A file that isn't JSON fails when the tests load it; this rule only looks for values.
            }
        }

        return findings;
    }

    private static IEnumerable<Finding> TestDataFolder(ConventionRule rule, RuleContext context)
    {
        // The kebab-case sibling of the test data folder: resources/test-data next to resources/testData.
        var parent = Path.GetDirectoryName(context.Layers.TestDataFolder)?.Replace('\\', '/');
        var kebab = string.IsNullOrEmpty(parent) ? "test-data" : parent + "/test-data";
        if (Directory.Exists(Path.Combine(context.Root, kebab)))
        {
            yield return new Finding(rule.Id, rule.Severity, kebab, 1, rule.Why, kebab + "/");
        }
    }

    private static IEnumerable<Finding> TestPackagesInFrameworkProjects(ConventionRule rule, RuleContext context)
    {
        foreach (var relative in context.Layers.Files(context.Root, "*.csproj"))
        {
            if (LayerMap.IsBuildOutput(relative) || !context.Layers.IsUnderFramework(relative)
                || context.Layers.HoldsTests(Path.GetDirectoryName(relative) ?? string.Empty))
            {
                continue;
            }

            var lines = System.IO.File.ReadAllLines(Path.Combine(context.Root, relative));
            for (var i = 0; i < lines.Length; i++)
            {
                var reference = PackageReference().Match(lines[i]);
                if (reference.Success && TestPackages.Any(p => IsNamespaceOrChild(reference.Groups[1].Value, p, StringComparison.OrdinalIgnoreCase)))
                {
                    yield return new Finding(rule.Id, rule.Severity, relative, i + 1, rule.Why, lines[i].Trim());
                }
            }
        }
    }

    // ── helpers ──────────────────────────────────────────────────────────

    private static RuleHit Hit(SyntaxNode node) => new(LineOf(node));

    private static IEnumerable<RuleHit> Calls(SourceFile f, Func<InvocationExpressionSyntax, bool> predicate) =>
        f.Invocations.Where(predicate).Select(Hit);

    private static bool IsExpect(InvocationExpressionSyntax call) =>
        Name(call) == "Expect" && (call.Expression is IdentifierNameSyntax || ReceiverIs(call, "Assertions"));

    private static bool IsLocatorCall(InvocationExpressionSyntax call)
    {
        var name = Name(call);
        return name is "Locator" or "FrameLocator" or "QuerySelectorAsync" or "QuerySelectorAllAsync"
            || name.StartsWith("GetBy", StringComparison.Ordinal);
    }

    // Stands for an interpolation hole: a value only known at run time.
    private const string Hole = "\u0001";

    // A string literal's value, or an interpolated string's text with each hole as Hole; null for anything else.
    private static string? LiteralText(ExpressionSyntax? expression) => expression switch
    {
        LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression) => literal.Token.ValueText,
        InterpolatedStringExpressionSyntax interpolated => string.Concat(interpolated.Contents.Select(c =>
            c is InterpolatedStringTextSyntax text ? text.TextToken.ValueText : Hole)),
        _ => null,
    };

    private static bool IsLocatorType(TypeSyntax type) => SimpleTypeName(type) == "ILocator";

    private static bool IsStringLiteral(ExpressionSyntax? expression, string value) =>
        expression is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression) && literal.Token.ValueText == value;

    private static bool IsNamespaceOrChild(string name, string root, StringComparison comparison = StringComparison.Ordinal) =>
        name.Equals(root, comparison) || name.StartsWith(root + ".", comparison);

    private static string Unglobal(string name) => name.StartsWith("global::", StringComparison.Ordinal) ? name["global::".Length..] : name;

    private static IEnumerable<(SyntaxToken Name, SyntaxTokenList Modifiers)> LocatorMembers(SourceFile f)
    {
        foreach (var member in f.Nodes<MemberDeclarationSyntax>())
        {
            switch (member)
            {
                case PropertyDeclarationSyntax property when IsLocatorType(property.Type):
                    yield return (property.Identifier, property.Modifiers);
                    break;
                case MethodDeclarationSyntax method when IsLocatorType(method.ReturnType):
                    yield return (method.Identifier, method.Modifiers);
                    break;
                case FieldDeclarationSyntax field when IsLocatorType(field.Declaration.Type):
                    foreach (var variable in field.Declaration.Variables)
                    {
                        yield return (variable.Identifier, field.Modifiers);
                    }

                    break;
            }
        }
    }

    // bug:<id> links a known product defect, tc:<id> links the test case a test automates.
    [GeneratedRegex(@"^(bug|tc):[A-Za-z0-9-]+$")]
    private static partial Regex LinkCategory();

    [GeneratedRegex(@"^[A-Z][A-Za-z0-9]*$")]
    private static partial Regex PascalCase();

    // An environment variable name with at least one underscore, such as APP_PASSWORD.
    [GeneratedRegex(@"^[A-Z][A-Z0-9]*(_[A-Z0-9]+)+$")]
    private static partial Regex EnvironmentName();

    // LoginAsync, LogInAsync, SignInAsync, SignInAsAsync, AuthenticateAsync; not LogoutAsync or LoginPageAsync.
    [GeneratedRegex(@"^(?:Log[Ii]n|SignIn|SignInAs|Authenticate)(?:Async)?$")]
    private static partial Regex SignInCall();

    [GeneratedRegex(@"^I[A-Z]")]
    private static partial Regex InterfaceName();

    [GeneratedRegex(@"<PackageReference\b[^>]*\bInclude\s*=\s*""([^""]+)""")]
    private static partial Regex PackageReference();
}
