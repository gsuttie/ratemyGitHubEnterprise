using System.Text.Json;
using RateMyGitHubEnterprise.Services.GitHub;

namespace RateMyGitHubEnterprise.Tests;

/// <summary>Canned GitHub responses keyed by path. Anything not registered answers 404, as GitHub does for what a token may not see.</summary>
internal sealed class FakeGitHubApi : IGitHubApi
{
    private readonly Dictionary<string, (int Status, string Json)> _gets = new();
    private readonly Dictionary<string, string> _lists = new();
    private readonly Dictionary<string, int> _counts = new();
    private readonly List<(string Contains, string Json)> _graphql = new();

    public List<string> Calls { get; } = new();

    public FakeGitHubApi Get(string path, string json, int status = 200) { _gets[path] = (status, json); return this; }
    public FakeGitHubApi List(string path, string json) { _lists[path] = json; return this; }
    public FakeGitHubApi Count(string path, int count) { _counts[path] = count; return this; }
    public FakeGitHubApi GraphQl(string queryContains, string json) { _graphql.Add((queryContains, json)); return this; }

    private static JsonElement Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    public Task<ApiResult> TryGetAsync(string path, CancellationToken ct = default)
    {
        Calls.Add("GET " + path);
        if (!_gets.TryGetValue(path, out var hit))
            return Task.FromResult(new ApiResult(404, Parse("""{"message":"Not Found"}"""), "Not Found"));
        var body = Parse(hit.Json);
        return Task.FromResult(new ApiResult(hit.Status, body, hit.Status < 300 ? "" : body.Str("message") ?? ""));
    }

    public Task<List<JsonElement>> GetListAsync(string path, int maxItems = int.MaxValue, CancellationToken ct = default)
    {
        Calls.Add("LIST " + path);
        if (!_lists.TryGetValue(path, out var json)) throw new GitHubApiException(404, "Not Found");
        return Task.FromResult(Parse(json).EnumerateArray().Take(maxItems).ToList());
    }

    public Task<int> CountAsync(string path, CancellationToken ct = default)
    {
        Calls.Add("COUNT " + path);
        return _counts.TryGetValue(path, out var n) ? Task.FromResult(n) : throw new GitHubApiException(403, "Forbidden");
    }

    public Task<JsonElement> GraphQlAsync(string query, object? variables = null, CancellationToken ct = default)
    {
        Calls.Add("GRAPHQL");
        foreach (var (contains, json) in _graphql)
            if (query.Contains(contains)) return Task.FromResult(Parse(json));
        throw new GitHubApiException(403, "Resource not accessible");
    }
}
