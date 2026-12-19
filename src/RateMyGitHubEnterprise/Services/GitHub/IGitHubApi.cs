using System.Text.Json;

namespace RateMyGitHubEnterprise.Services.GitHub;

/// <summary>Outcome of one GET: the HTTP status, the parsed JSON body (when there was one) and GitHub's error message.</summary>
public readonly record struct ApiResult(int Status, JsonElement? Body, string Message)
{
    public bool Ok => Status is >= 200 and < 300;
}

public sealed class GitHubApiException : Exception
{
    public int Status { get; }
    public GitHubApiException(int status, string message) : base(message) => Status = status;
}

/// <summary>
/// Thin, read-only access to the GitHub REST and GraphQL APIs. Everything the app knows about an
/// enterprise comes through here, so tests can substitute canned JSON. Only GET requests and GraphQL
/// queries are ever sent.
/// </summary>
public interface IGitHubApi
{
    /// <summary>GETs one REST path (for example "/orgs/contoso"). Never throws for an HTTP error status.</summary>
    Task<ApiResult> TryGetAsync(string path, CancellationToken ct = default);

    /// <summary>GETs a REST collection, following Link rel="next" pages until <paramref name="maxItems"/> items are read.</summary>
    Task<List<JsonElement>> GetListAsync(string path, int maxItems = int.MaxValue, CancellationToken ct = default);

    /// <summary>Counts the items of a page-numbered REST collection with a single request.</summary>
    Task<int> CountAsync(string path, CancellationToken ct = default);

    /// <summary>
    /// Runs a GraphQL query and returns the whole response ("data" plus any "errors"). GitHub answers a query
    /// the token may only partly see with nulls and an errors list, so partial data is returned; only a
    /// response with no data at all throws.
    /// </summary>
    Task<JsonElement> GraphQlAsync(string query, object? variables = null, CancellationToken ct = default);
}
