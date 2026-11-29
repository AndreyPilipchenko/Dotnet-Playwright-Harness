using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Harness.Tools.Atlassian;

/// <summary>A failed Atlassian call or bad Atlassian settings. The message never holds the site host or a credential.</summary>
internal sealed class AtlassianException(string message, int? status = null) : Exception(message)
{
    /// <summary>The HTTP status of a failed call; null for a settings or credentials error.</summary>
    public int? Status { get; } = status;
}

/// <summary>
/// Jira and Confluence (Basic auth on the site) and Xray Cloud (Bearer token) over one HttpClient.
/// The calls and their quirks are recorded in docs/framework-matrix.md, "Atlassian Cloud".
/// </summary>
internal sealed class AtlassianClient : IDisposable
{
    private const int MaxAttempts = 3;
    private static readonly Uri Xray = new("https://xray.cloud.getxray.app");

    private readonly AtlassianCredentials credentials;
    private readonly HttpClient http;
    private readonly Func<TimeSpan, Task> delay;
    private readonly string basic;
    private string? xrayToken;

    /// <param name="delay">Waits before a retry; tests pass one that returns at once.</param>
    public AtlassianClient(AtlassianCredentials credentials, HttpMessageHandler handler, Func<TimeSpan, Task>? delay = null)
    {
        this.credentials = credentials;
        http = new HttpClient(handler, disposeHandler: false);
        this.delay = delay ?? (d => Task.Delay(d));
        basic = Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials.Email + ":" + credentials.ApiToken));
    }

    /// <summary>A Jira (<c>/rest/api/3/…</c>) or Confluence (<c>/wiki/…</c>) call. A non-2xx status throws.</summary>
    public async Task<(int Status, JsonNode? Body)> SiteAsync(HttpMethod method, string path, JsonNode? body = null) =>
        await SendAsync(method, new Uri(credentials.Site, path), path, new AuthenticationHeaderValue("Basic", basic), body).ConfigureAwait(false);

    /// <summary>Runs an Xray GraphQL query and returns its <c>data</c>. Errors throw, also when the status is 200.</summary>
    public async Task<JsonNode> XrayGraphQlAsync(string query, JsonObject? variables = null)
    {
        const string path = "/api/v2/graphql";
        var request = new JsonObject { ["query"] = query };
        if (variables is not null)
        {
            request["variables"] = variables;
        }

        var (_, body) = await XrayAsync(path, request).ConfigureAwait(false);
        if (body?["errors"] is JsonArray { Count: > 0 } errors)
        {
            throw new AtlassianException($"POST {path} returned errors: {Scrub(string.Join("; ", Messages(errors)))}");
        }

        return body?["data"] ?? throw new AtlassianException($"POST {path} returned no data.");
    }

    /// <summary>Posts an execution in Xray JSON; returns <c>{id, key, self}</c> of the Test Execution.</summary>
    public async Task<JsonNode?> XrayImportAsync(JsonNode execution) =>
        (await XrayAsync("/api/v2/import/execution", execution).ConfigureAwait(false)).Body;

    public void Dispose() => http.Dispose();

    private async Task<(int Status, JsonNode? Body)> XrayAsync(string path, JsonNode body)
    {
        if (xrayToken is null)
        {
            var login = new JsonObject
            {
                ["client_id"] = credentials.XrayClientId ?? throw new AtlassianException("XRAY_CLIENT_ID is not set; it is needed for Xray calls."),
                ["client_secret"] = credentials.XrayClientSecret ?? throw new AtlassianException("XRAY_CLIENT_SECRET is not set; it is needed for Xray calls."),
            };
            const string auth = "/api/v2/authenticate";
            var (_, token) = await SendAsync(HttpMethod.Post, new Uri(Xray, auth), auth, null, login).ConfigureAwait(false);

            // The token comes back as a JSON string in quotes.
            xrayToken = token is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0
                ? text
                : throw new AtlassianException($"POST {auth} returned no token.");
        }

        return await SendAsync(HttpMethod.Post, new Uri(Xray, path), path, new AuthenticationHeaderValue("Bearer", xrayToken), body).ConfigureAwait(false);
    }

    /// <summary>A lost connection or a timeout becomes an <see cref="AtlassianException"/>, which every command reports.</summary>
    private async Task<(int Status, JsonNode? Body)> SendAsync(HttpMethod method, Uri uri, string path, AuthenticationHeaderValue? auth, JsonNode? body)
    {
        try
        {
            return await SendWithRetriesAsync(method, uri, path, auth, body).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new AtlassianException($"{method.Method} {path} could not reach the site: {Scrub(ex.Message)}");
        }
    }

    private async Task<(int Status, JsonNode? Body)> SendWithRetriesAsync(HttpMethod method, Uri uri, string path, AuthenticationHeaderValue? auth, JsonNode? body)
    {
        var json = body?.ToJsonString();
        for (var attempt = 1; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, uri);
            request.Headers.Authorization = auth;
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (json is not null)
            {
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            }

            using var response = await http.SendAsync(request).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < MaxAttempts)
            {
                await delay(response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                continue;
            }

            var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            var parsed = Parse(text);
            if (!response.IsSuccessStatusCode)
            {
                var messages = parsed is null ? [] : Messages(parsed);
                throw new AtlassianException($"{method.Method} {path} returned {status}" +
                    (messages.Count > 0 ? ": " + Scrub(string.Join("; ", messages)) : "."), status);
            }

            return (status, parsed);
        }
    }

    private static JsonNode? Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The messages of a Jira (<c>errorMessages</c>, <c>errors{}</c>), Confluence (<c>errors[].title</c>), Xray (<c>error</c>) or GraphQL (<c>errors[].message</c>) error body.</summary>
    private static List<string> Messages(JsonNode body)
    {
        var messages = new List<string>();
        void Add(JsonNode? node)
        {
            if (node is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0)
            {
                messages.Add(text);
            }
        }

        if (body is JsonArray array)
        {
            foreach (var item in array)
            {
                Add(item?["title"] ?? item?["message"]);
            }

            return messages;
        }

        if (body is not JsonObject obj)
        {
            return messages;
        }

        foreach (var item in obj["errorMessages"] as JsonArray ?? [])
        {
            Add(item);
        }

        switch (obj["errors"])
        {
            case JsonObject fields:
                messages.AddRange(fields.Where(f => f.Value is JsonValue).Select(f => f.Key + ": " + f.Value));
                break;
            case JsonArray items:
                messages.AddRange(Messages(items));
                break;
        }

        Add(obj["error"]);
        return messages;
    }

    private string Scrub(string text) => text
        .Replace(credentials.Site.Host, "<site>", StringComparison.OrdinalIgnoreCase)
        .Replace(credentials.Email, "<email>", StringComparison.OrdinalIgnoreCase)
        .Replace(credentials.ApiToken, "<token>", StringComparison.Ordinal);
}
