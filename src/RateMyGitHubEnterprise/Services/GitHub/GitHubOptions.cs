namespace RateMyGitHubEnterprise.Services.GitHub;

/// <summary>The "GitHub" section of appsettings.json.</summary>
public sealed class GitHubOptions
{
    /// <summary>
    /// REST API root. https://api.github.com for GitHub Enterprise Cloud, https://api.SUBDOMAIN.ghe.com for
    /// data residency, https://HOSTNAME/api/v3 for GitHub Enterprise Server.
    /// </summary>
    public string ApiUrl { get; set; } = "https://api.github.com";

    /// <summary>A token to use instead of the GitHub CLI's. Prefer the GH_TOKEN environment variable over putting one in a file.</summary>
    public string Token { get; set; } = string.Empty;

    /// <summary>Most repositories rated per organization (most recently pushed first). Each costs two API requests.</summary>
    public int MaxReposPerOrg { get; set; } = 300;

    public string RestRoot => ApiUrl.TrimEnd('/');

    public string GraphQlUrl => RestRoot.EndsWith("/api/v3", StringComparison.OrdinalIgnoreCase)
        ? RestRoot[..^"/v3".Length] + "/graphql"
        : RestRoot + "/graphql";

    /// <summary>Hostname as the GitHub CLI knows it (github.com, SUBDOMAIN.ghe.com or the server's hostname).</summary>
    public string CliHost
    {
        get
        {
            if (!Uri.TryCreate(RestRoot, UriKind.Absolute, out var uri)) return "github.com";
            return uri.Host.StartsWith("api.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
        }
    }
}
