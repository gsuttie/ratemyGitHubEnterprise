using System.Diagnostics;

namespace RateMyGitHubEnterprise.Services.GitHub;

public interface IGitHubTokenProvider
{
    Task<string> GetTokenAsync(CancellationToken ct = default);
    /// <summary>Forget the cached token (after the user signs in again).</summary>
    void Reset();
}

/// <summary>
/// Finds a token the way the GitHub CLI user expects: explicit configuration, then the GH_TOKEN /
/// GITHUB_TOKEN environment variables, then `gh auth token`.
/// </summary>
public sealed class GitHubTokenProvider : IGitHubTokenProvider
{
    private readonly GitHubOptions _options;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private string? _token;

    public GitHubTokenProvider(GitHubOptions options) => _options = options;

    public void Reset() => _token = null;

    public async Task<string> GetTokenAsync(CancellationToken ct = default)
    {
        if (_token is { } cached) return cached;
        await _lock.WaitAsync(ct);
        try
        {
            if (_token is { } again) return again;
            var token = FirstNonEmpty(
                _options.Token,
                Environment.GetEnvironmentVariable("GH_TOKEN"),
                Environment.GetEnvironmentVariable("GITHUB_TOKEN"),
                Environment.GetEnvironmentVariable("GH_ENTERPRISE_TOKEN"));
            token ??= await FromCliAsync(ct);
            return _token = token;
        }
        finally
        {
            _lock.Release();
        }
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.Select(v => v?.Trim()).FirstOrDefault(v => !string.IsNullOrEmpty(v));

    private async Task<string> FromCliAsync(CancellationToken ct)
    {
        var host = _options.CliHost;
        var psi = new ProcessStartInfo("gh")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("auth");
        psi.ArgumentList.Add("token");
        psi.ArgumentList.Add("--hostname");
        psi.ArgumentList.Add(host);

        Process process;
        try
        {
            process = Process.Start(psi) ?? throw new InvalidOperationException("gh did not start");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException(
                "No GitHub token found. Install the GitHub CLI and run 'gh auth login', or set the GH_TOKEN environment variable.", ex);
        }

        using (process)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                throw new InvalidOperationException("'gh auth token' did not answer within 15 seconds.");
            }

            var token = (await stdout).Trim();
            if (process.ExitCode != 0 || token.Length == 0)
                throw new InvalidOperationException(
                    $"The GitHub CLI is not signed in to {host}. Run 'gh auth login --hostname {host}'. {(await stderr).Trim()}".Trim());
            return token;
        }
    }
}
