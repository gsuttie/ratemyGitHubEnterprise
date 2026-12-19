using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RateMyGitHubEnterprise.Services.GitHub;

/// <summary>HttpClient-backed <see cref="IGitHubApi"/>. Sends GET requests and GraphQL queries only.</summary>
public sealed partial class GitHubApi : IGitHubApi
{
    private const int MaxConcurrency = 8;

    private readonly IHttpClientFactory _http;
    private readonly IGitHubTokenProvider _tokens;
    private readonly GitHubOptions _options;
    private readonly SemaphoreSlim _gate = new(MaxConcurrency, MaxConcurrency);

    public GitHubApi(IHttpClientFactory http, IGitHubTokenProvider tokens, GitHubOptions options)
    {
        _http = http;
        _tokens = tokens;
        _options = options;
    }

    public async Task<ApiResult> TryGetAsync(string path, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Get, Url(path), null, ct);
        return await ReadAsync(response, ct);
    }

    public async Task<List<JsonElement>> GetListAsync(string path, int maxItems = int.MaxValue, CancellationToken ct = default)
    {
        var items = new List<JsonElement>();
        var url = Url(path);
        while (url is not null && items.Count < maxItems)
        {
            using var response = await SendAsync(HttpMethod.Get, url, null, ct);
            var result = await ReadAsync(response, ct);
            if (!result.Ok) throw new GitHubApiException(result.Status, result.Message);
            if (result.Body is { ValueKind: JsonValueKind.Array } array)
                items.AddRange(array.EnumerateArray());
            url = NextLink(response);
        }
        return items.Count > maxItems ? items.GetRange(0, maxItems) : items;
    }

    public async Task<int> CountAsync(string path, CancellationToken ct = default)
    {
        var url = Url(path) + (path.Contains('?') ? "&" : "?") + "per_page=1";
        using var response = await SendAsync(HttpMethod.Get, url, null, ct);
        var result = await ReadAsync(response, ct);
        if (!result.Ok) throw new GitHubApiException(result.Status, result.Message);

        // With one item per page, the number of the last page is the number of items.
        if (response.Headers.TryGetValues("Link", out var links))
        {
            var match = LastPageRegex().Match(string.Join(",", links));
            if (match.Success && int.TryParse(match.Groups[1].Value, out var last)) return last;
        }
        return result.Body is { ValueKind: JsonValueKind.Array } array ? array.GetArrayLength() : 0;
    }

    public async Task<JsonElement> GraphQlAsync(string query, object? variables = null, CancellationToken ct = default)
    {
        var payload = JsonSerializer.Serialize(new { query, variables });
        using var response = await SendAsync(HttpMethod.Post, _options.GraphQlUrl, payload, ct);
        var result = await ReadAsync(response, ct);
        if (!result.Ok) throw new GitHubApiException(result.Status, result.Message);

        if (result.Body is { } body && body.Prop("data") is { ValueKind: JsonValueKind.Object }) return body;

        var error = result.Body?.Errors().FirstOrDefault();
        throw new GitHubApiException(result.Status, error ?? "The GraphQL query returned no data.");
    }

    // ── Plumbing ─────────────────────────────────────────────────────────────

    private string Url(string path) =>
        path.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? path : _options.RestRoot + path;

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string? jsonBody, CancellationToken ct)
    {
        var token = await _tokens.GetTokenAsync(ct);
        await _gate.WaitAsync(ct);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                using var request = new HttpRequestMessage(method, url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
                request.Headers.UserAgent.ParseAdd("RateMyGitHubEnterprise/1.0");
                if (jsonBody is not null)
                    request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

                var response = await _http.CreateClient("github").SendAsync(request, ct);

                // Secondary rate limits ask for a short pause; honour it twice, then give up.
                var retryAfter = response.Headers.RetryAfter?.Delta;
                if ((int)response.StatusCode is 403 or 429 && attempt < 2 &&
                    retryAfter is { } wait && wait <= TimeSpan.FromSeconds(60))
                {
                    response.Dispose();
                    await Task.Delay(wait + TimeSpan.FromSeconds(1), ct);
                    continue;
                }
                return response;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task<ApiResult> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var status = (int)response.StatusCode;
        var text = response.Content is null ? "" : await response.Content.ReadAsStringAsync(ct);

        JsonElement? body = null;
        if (text.Length > 0)
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                body = doc.RootElement.Clone();
            }
            catch (JsonException) { /* an HTML error page from a proxy: keep the status */ }
        }

        if (response.IsSuccessStatusCode) return new ApiResult(status, body, "");

        var message = body?.Str("message") ?? response.ReasonPhrase ?? $"HTTP {status}";
        if (status is 403 or 429 &&
            response.Headers.TryGetValues("x-ratelimit-remaining", out var remaining) && remaining.FirstOrDefault() == "0")
        {
            var reset = response.Headers.TryGetValues("x-ratelimit-reset", out var r) && long.TryParse(r.FirstOrDefault(), out var epoch)
                ? $" It resets at {DateTimeOffset.FromUnixTimeSeconds(epoch).ToLocalTime():HH:mm}."
                : "";
            message = $"The GitHub API rate limit for this token is used up.{reset}";
        }
        else if (status == 401)
        {
            message = "GitHub rejected the token (401). Run 'gh auth login' again, or check GH_TOKEN.";
        }
        return new ApiResult(status, body, message);
    }

    private static string? NextLink(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Link", out var links)) return null;
        var match = NextLinkRegex().Match(string.Join(",", links));
        return match.Success ? match.Groups[1].Value : null;
    }

    [GeneratedRegex("<([^>]+)>;\\s*rel=\"next\"")]
    private static partial Regex NextLinkRegex();

    [GeneratedRegex("[?&]page=(\\d+)[^>]*>;\\s*rel=\"last\"")]
    private static partial Regex LastPageRegex();
}
