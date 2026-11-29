using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Harness.Tools.Atlassian;

namespace Harness.Tools.Tests.Atlassian;

public class AtlassianClientTests
{
    private const string Site = "https://acme-sandbox.atlassian.net";
    private const string Email = "qa@example.com";
    private const string Token = "jira-token-123";
    private const string XrayToken = "xray-bearer-456";

    private static readonly Dictionary<string, string> FullEnv = new()
    {
        ["ATLASSIAN_SITE"] = Site + "/",
        ["ATLASSIAN_EMAIL"] = Email,
        ["ATLASSIAN_API_TOKEN"] = Token,
        ["XRAY_CLIENT_ID"] = "xray-id",
        ["XRAY_CLIENT_SECRET"] = "xray-secret",
    };

    private readonly List<TimeSpan> delays = [];

    private AtlassianClient Client(FakeHandler handler, Dictionary<string, string>? env = null) =>
        new(AtlassianCredentials.From(n => (env ?? FullEnv).GetValueOrDefault(n)), handler, d =>
        {
            delays.Add(d);
            return Task.CompletedTask;
        });

    // ── credentials ──────────────────────────────────────────────────────

    [Theory]
    [InlineData("ATLASSIAN_SITE")]
    [InlineData("ATLASSIAN_EMAIL")]
    [InlineData("ATLASSIAN_API_TOKEN")]
    public void Credentials_MissingVariable_IsNamedWithoutAnyValue(string name)
    {
        var env = new Dictionary<string, string>(FullEnv) { [name] = string.Empty };

        var ex = Assert.Throws<AtlassianException>(() => AtlassianCredentials.From(n => env.GetValueOrDefault(n)));

        Assert.Contains(name, ex.Message, StringComparison.Ordinal);
        Assert.All(env.Values.Where(v => v.Length > 0), v => Assert.DoesNotContain(v, ex.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void Credentials_PlainHttpSite_IsRefused()
    {
        var env = new Dictionary<string, string>(FullEnv) { ["ATLASSIAN_SITE"] = "http://acme-sandbox.atlassian.net" };

        var ex = Assert.Throws<AtlassianException>(() => AtlassianCredentials.From(n => env.GetValueOrDefault(n)));

        Assert.Contains("ATLASSIAN_SITE", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Credentials_ToString_HoldsNoValue()
    {
        var text = AtlassianCredentials.From(n => FullEnv.GetValueOrDefault(n)).ToString()!;

        Assert.All(FullEnv.Values, v => Assert.DoesNotContain(v.TrimEnd('/'), text, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("XRAY_CLIENT_ID")]
    [InlineData("XRAY_CLIENT_SECRET")]
    public async Task Xray_MissingVariable_FailsOnlyWhenXrayIsCalled(string name)
    {
        var env = new Dictionary<string, string>(FullEnv);
        env.Remove(name);
        using var handler = new FakeHandler().Reply(HttpStatusCode.OK, "{}");
        using var client = Client(handler, env);

        await client.SiteAsync(HttpMethod.Get, "/rest/api/3/myself");
        var ex = await Assert.ThrowsAsync<AtlassianException>(() => client.XrayGraphQlAsync("{ x }"));

        Assert.Contains(name, ex.Message, StringComparison.Ordinal);
    }

    // ── site calls ───────────────────────────────────────────────────────

    [Fact]
    public async Task Site_SendsBasicAuth_ToTheSitePath()
    {
        using var handler = new FakeHandler().Reply(HttpStatusCode.Created, """{"key":"SCRUM-1"}""");
        using var client = Client(handler);

        var (status, body) = await client.SiteAsync(HttpMethod.Post, "/rest/api/3/issue", new JsonObject { ["fields"] = new JsonObject() });

        Assert.Equal(201, status);
        Assert.Equal("SCRUM-1", body!["key"]!.GetValue<string>());
        var request = Assert.Single(handler.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal(new Uri(Site + "/rest/api/3/issue"), request.Uri);
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(Email + ":" + Token)), request.Authorization);
        Assert.Equal("""{"fields":{}}""", request.Body);
    }

    [Fact]
    public async Task Site_EmptyBody_ReturnsNull()
    {
        using var handler = new FakeHandler().Reply(HttpStatusCode.NoContent);
        using var client = Client(handler);

        var (status, body) = await client.SiteAsync(HttpMethod.Delete, "/rest/api/3/issue/SCRUM-1");

        Assert.Equal(204, status);
        Assert.Null(body);
    }

    [Theory]
    [InlineData("""{"errorMessages":["Issue does not exist"],"errors":{}}""", "Issue does not exist")]
    [InlineData("""{"errorMessages":[],"errors":{"labels":"Field 'labels' cannot be set."}}""", "labels: Field 'labels' cannot be set.")]
    [InlineData("""{"errors":[{"status":400,"title":"A page with this title already exists"}]}""", "A page with this title already exists")]
    [InlineData("""{"error":"Missing Test Execution project"}""", "Missing Test Execution project")]
    public async Task Site_ErrorStatus_ThrowsWithPathStatusAndMessage(string body, string message)
    {
        using var handler = new FakeHandler().Reply(HttpStatusCode.BadRequest, body);
        using var client = Client(handler);

        var ex = await Assert.ThrowsAsync<AtlassianException>(() => client.SiteAsync(HttpMethod.Put, "/rest/api/3/issue/SCRUM-1"));

        Assert.Equal("PUT /rest/api/3/issue/SCRUM-1 returned 400: " + message, ex.Message);
        Assert.Equal(400, ex.Status);
    }

    public static TheoryData<Exception> TransportFailures => new()
    {
        new HttpRequestException("No such host is known. (acme-sandbox.atlassian.net:443)"),
        new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 100 seconds elapsing."),
    };

    [Theory]
    [MemberData(nameof(TransportFailures))]
    public async Task Site_TransportFailure_ThrowsAtlassianException_WithoutTheHost(Exception failure)
    {
        using var handler = new FakeHandler().Fail(failure);
        using var client = Client(handler);

        var ex = await Assert.ThrowsAsync<AtlassianException>(() => client.SiteAsync(HttpMethod.Put, "/rest/api/3/issue/SCRUM-1"));

        Assert.StartsWith("PUT /rest/api/3/issue/SCRUM-1 could not reach the site", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("acme-sandbox", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Site_ErrorText_HoldsNeitherHostNorCredentials()
    {
        using var handler = new FakeHandler().Reply(HttpStatusCode.Unauthorized, $$"""{"errorMessages":["Login failed at {{Site}}/rest"]}""");
        using var client = Client(handler);

        var ex = await Assert.ThrowsAsync<AtlassianException>(() => client.SiteAsync(HttpMethod.Get, "/rest/api/3/myself"));

        Assert.Contains("GET /rest/api/3/myself returned 401", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("acme-sandbox", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Email, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Site_429ThenOk_WaitsRetryAfterAndRetries()
    {
        using var handler = new FakeHandler().Reply(HttpStatusCode.TooManyRequests, retryAfter: 7).Reply(HttpStatusCode.OK, "{}");
        using var client = Client(handler);

        var (status, _) = await client.SiteAsync(HttpMethod.Post, "/rest/api/3/search/jql", new JsonObject { ["jql"] = "x" });

        Assert.Equal(200, status);
        Assert.Equal([TimeSpan.FromSeconds(7)], delays);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(handler.Requests[0].Body, handler.Requests[1].Body);
    }

    [Fact]
    public async Task Site_429WithoutRetryAfter_WaitsOneSecond()
    {
        using var handler = new FakeHandler().Reply(HttpStatusCode.TooManyRequests).Reply(HttpStatusCode.OK, "{}");
        using var client = Client(handler);

        await client.SiteAsync(HttpMethod.Get, "/rest/api/3/myself");

        Assert.Equal([TimeSpan.FromSeconds(1)], delays);
    }

    [Fact]
    public async Task Site_Three429s_GivesUp()
    {
        using var handler = new FakeHandler()
            .Reply(HttpStatusCode.TooManyRequests, retryAfter: 1)
            .Reply(HttpStatusCode.TooManyRequests, retryAfter: 1)
            .Reply(HttpStatusCode.TooManyRequests, retryAfter: 1);
        using var client = Client(handler);

        var ex = await Assert.ThrowsAsync<AtlassianException>(() => client.SiteAsync(HttpMethod.Get, "/rest/api/3/myself"));

        Assert.StartsWith("GET /rest/api/3/myself returned 429", ex.Message, StringComparison.Ordinal);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(2, delays.Count);
    }

    [Fact]
    public async Task Site_500_IsNotRetried()
    {
        using var handler = new FakeHandler().Reply(HttpStatusCode.InternalServerError, "{}");
        using var client = Client(handler);

        await Assert.ThrowsAsync<AtlassianException>(() => client.SiteAsync(HttpMethod.Get, "/rest/api/3/myself"));

        Assert.Single(handler.Requests);
        Assert.Empty(delays);
    }

    // ── Xray ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Xray_AuthenticatesOnce_ThenSendsTheQuotedTokenAsBearer()
    {
        using var handler = new FakeHandler()
            .Reply(HttpStatusCode.OK, "\"" + XrayToken + "\"")
            .Reply(HttpStatusCode.OK, """{"data":{"getTests":{"total":0}}}""")
            .Reply(HttpStatusCode.OK, """{"data":{"getTests":{"total":1}}}""");
        using var client = Client(handler);

        await client.XrayGraphQlAsync("{ getTests { total } }");
        var data = await client.XrayGraphQlAsync("query($j: String) { getTests(jql: $j) { total } }", new JsonObject { ["j"] = "project = SCRUM" });

        Assert.Equal(1, data["getTests"]!["total"]!.GetValue<int>());
        Assert.Equal(3, handler.Requests.Count);
        var auth = handler.Requests[0];
        Assert.Equal(new Uri("https://xray.cloud.getxray.app/api/v2/authenticate"), auth.Uri);
        Assert.Equal("""{"client_id":"xray-id","client_secret":"xray-secret"}""", auth.Body);
        Assert.Null(auth.Authorization);
        Assert.All(handler.Requests.Skip(1), r =>
        {
            Assert.Equal(new Uri("https://xray.cloud.getxray.app/api/v2/graphql"), r.Uri);
            Assert.Equal("Bearer " + XrayToken, r.Authorization);
        });
        var sent = JsonNode.Parse(handler.Requests[2].Body!)!;
        Assert.Equal("project = SCRUM", sent["variables"]!["j"]!.GetValue<string>());
    }

    [Fact]
    public async Task Xray_GraphQlErrorsWithStatus200_Throw()
    {
        using var handler = new FakeHandler()
            .Reply(HttpStatusCode.OK, "\"" + XrayToken + "\"")
            .Reply(HttpStatusCode.OK, """{"errors":[{"message":"test issue type is not configured for project"}],"data":{"createTest":null}}""");
        using var client = Client(handler);

        var ex = await Assert.ThrowsAsync<AtlassianException>(() => client.XrayGraphQlAsync("mutation { createTest { warnings } }"));

        Assert.Equal("POST /api/v2/graphql returned errors: test issue type is not configured for project", ex.Message);
        Assert.DoesNotContain(XrayToken, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Xray_Import_PostsTheExecution()
    {
        using var handler = new FakeHandler()
            .Reply(HttpStatusCode.OK, "\"" + XrayToken + "\"")
            .Reply(HttpStatusCode.OK, """{"id":"1","key":"SCRUM-9"}""");
        using var client = Client(handler);

        var result = await client.XrayImportAsync(new JsonObject { ["info"] = new JsonObject { ["project"] = "SCRUM" } });

        Assert.Equal("SCRUM-9", result!["key"]!.GetValue<string>());
        Assert.Equal(new Uri("https://xray.cloud.getxray.app/api/v2/import/execution"), handler.Requests[1].Uri);
        Assert.Equal("""{"info":{"project":"SCRUM"}}""", handler.Requests[1].Body);
    }

    [Fact]
    public async Task Xray_ImportError_ThrowsWithTheXrayMessage()
    {
        using var handler = new FakeHandler()
            .Reply(HttpStatusCode.OK, "\"" + XrayToken + "\"")
            .Reply(HttpStatusCode.BadRequest, """{"error":"Test with key SCRUM-404 not found."}""");
        using var client = Client(handler);

        var ex = await Assert.ThrowsAsync<AtlassianException>(() => client.XrayImportAsync(new JsonObject()));

        Assert.Equal("POST /api/v2/import/execution returned 400: Test with key SCRUM-404 not found.", ex.Message);
    }

    [Fact]
    public async Task Xray_FailedAuthentication_HoldsNoSecret()
    {
        using var handler = new FakeHandler().Reply(HttpStatusCode.Unauthorized, """{"error":"Authentication failed. Invalid client credentials!"}""");
        using var client = Client(handler);

        var ex = await Assert.ThrowsAsync<AtlassianException>(() => client.XrayGraphQlAsync("{ x }"));

        Assert.Equal("POST /api/v2/authenticate returned 401: Authentication failed. Invalid client credentials!", ex.Message);
    }
}
