namespace Harness.Tools.Atlassian;

/// <summary>
/// Atlassian credentials read from the environment. Error messages name the variable, never its value,
/// and ToString is the type name only.
/// </summary>
internal sealed class AtlassianCredentials
{
    private AtlassianCredentials(Uri site, string email, string apiToken, string? xrayClientId, string? xrayClientSecret)
    {
        Site = site;
        Email = email;
        ApiToken = apiToken;
        XrayClientId = xrayClientId;
        XrayClientSecret = xrayClientSecret;
    }

    public Uri Site { get; }

    public string Email { get; }

    public string ApiToken { get; }

    /// <summary>Optional: needed only for an Xray call.</summary>
    public string? XrayClientId { get; }

    public string? XrayClientSecret { get; }

    public static AtlassianCredentials From(Func<string, string?> env)
    {
        var site = Required(env, "ATLASSIAN_SITE");
        if (!Uri.TryCreate(site.TrimEnd('/'), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            // Basic credentials go to this host, so plain http is refused.
            throw new AtlassianException("ATLASSIAN_SITE must be an https:// URL, such as https://<your-site>.atlassian.net.");
        }

        return new AtlassianCredentials(
            uri,
            Required(env, "ATLASSIAN_EMAIL"),
            Required(env, "ATLASSIAN_API_TOKEN"),
            Optional(env, "XRAY_CLIENT_ID"),
            Optional(env, "XRAY_CLIENT_SECRET"));
    }

    private static string Required(Func<string, string?> env, string name) =>
        Optional(env, name) ?? throw new AtlassianException(name + " is not set.");

    private static string? Optional(Func<string, string?> env, string name)
    {
        var value = env(name);
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
