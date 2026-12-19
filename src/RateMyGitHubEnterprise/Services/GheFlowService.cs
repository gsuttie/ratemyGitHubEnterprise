using RateMyGitHubEnterprise.Models;
using RateMyGitHubEnterprise.Services.GitHub;

namespace RateMyGitHubEnterprise.Services;

/// <summary>
/// Orchestrates the steps against either GitHub or the built-in sample enterprise, so the UI never
/// has to know which one it is talking to.
/// </summary>
public sealed class GheFlowService
{
    private readonly SessionState _state;
    private readonly GitHubDiscoveryService _discovery;
    private readonly IGitHubTokenProvider _tokens;
    private readonly SemaphoreSlim _loadLock = new(1, 1);

    public GheFlowService(SessionState state, GitHubDiscoveryService discovery, IGitHubTokenProvider tokens)
    {
        _state = state;
        _discovery = discovery;
        _tokens = tokens;
    }

    public SessionState State => _state;

    public IReadOnlyList<OrgSummary> Organizations =>
        _state.DemoMode ? DemoDataService.Organizations() : _state.Organizations;

    public IReadOnlyList<EnterpriseSummary> Enterprises =>
        _state.DemoMode ? DemoDataService.Enterprises() : _state.Enterprises;

    public string EnterpriseName(string? slug) =>
        string.IsNullOrEmpty(slug)
            ? "Organizations outside an enterprise"
            : Enterprises.FirstOrDefault(e => e.Slug.Equals(slug, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? slug;

    public string OrgName(string login) =>
        Organizations.FirstOrDefault(o => o.Login.Equals(login, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? login;

    public async Task LoadOrganizationsAsync(bool force = false, CancellationToken ct = default)
    {
        if (_state.DemoMode || (_state.IsLoaded && !force)) return;
        await _loadLock.WaitAsync(ct);
        try
        {
            if (_state.IsLoaded && !force) return;
            _state.LoadError = null;
            if (force) _tokens.Reset();
            try
            {
                var listing = await _discovery.ListOrganizationsAsync(ct);
                _state.Viewer = listing.Viewer;
                _state.Organizations = listing.Organizations;
                _state.Enterprises = listing.Enterprises;
                if (listing.Organizations.Count == 0)
                    _state.LoadError = $"The account '{listing.Viewer}' is not a member of any organization this token can see. " +
                                       "If your organizations use SAML single sign-on, authorize the token for them (gh auth refresh).";
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _state.Organizations = new();
                _state.Enterprises = new();
                _state.LoadError = ex.Message;
            }
            _state.IsLoaded = true;
        }
        finally
        {
            _loadLock.Release();
        }
    }

    public void EnterDemoMode()
    {
        _state.DemoMode = true;
        _state.ClearSelectionAndScan();
        _state.SelectedEnterprise = DemoDataService.EnterpriseSlug;
        _state.NotifyModeChanged();
    }

    public void ExitDemoMode()
    {
        _state.DemoMode = false;
        _state.ClearSelectionAndScan();
        _state.NotifyModeChanged();
    }

    public async Task<GheScanResult> ScanAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var selected = Organizations.Where(o => _state.SelectedOrgLogins.Contains(o.Login)).ToList();
        GheScanResult result;
        if (_state.DemoMode)
        {
            progress?.Report("Loading the sample enterprise…");
            await Task.Delay(600, ct);
            result = DemoDataService.Scan(selected.Select(o => o.Login).ToList());
        }
        else
        {
            result = await _discovery.ScanAsync(selected, _state.SelectedEnterprise, progress, ct);
        }

        _state.Scan = result;
        _state.ScanError = null;
        return result;
    }

    public GheReportContext ReportContext()
    {
        var scan = _state.Scan;
        var enterprise = scan?.Enterprise?.Name ?? (string.IsNullOrEmpty(_state.SelectedEnterprise) ? "" : EnterpriseName(_state.SelectedEnterprise));
        return new GheReportContext
        {
            CustomerName = string.IsNullOrEmpty(enterprise) ? scan?.Orgs.FirstOrDefault()?.DisplayName ?? "" : enterprise,
            EnterpriseName = enterprise,
            ReportAuthor = Environment.UserName,
            ScanDate = scan?.CompletedAt ?? DateTime.Now,
            OrganizationLines = (scan?.Orgs ?? []).OrderBy(o => o.Login, StringComparer.OrdinalIgnoreCase)
                .Select(o => o.DisplayName == o.Login ? o.Login : $"{o.DisplayName} ({o.Login})").ToList(),
            Scan = scan,
        };
    }
}
