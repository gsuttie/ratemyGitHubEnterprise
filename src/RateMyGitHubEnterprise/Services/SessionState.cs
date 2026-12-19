using RateMyGitHubEnterprise.Models;

namespace RateMyGitHubEnterprise.Services;

/// <summary>Per-circuit (scoped) state: what the user selected and the last scan, kept while they move between steps.</summary>
public sealed class SessionState
{
    public List<OrgSummary> Organizations { get; set; } = new();
    public List<EnterpriseSummary> Enterprises { get; set; } = new();
    public string Viewer { get; set; } = string.Empty;
    public string? LoadError { get; set; }
    public bool IsLoaded { get; set; }

    /// <summary>True when the app runs on built-in sample data instead of GitHub.</summary>
    public bool DemoMode { get; set; }

    /// <summary>Raised when sample mode is switched, so the layout (which shows the pill) can redraw.</summary>
    public event Action? ModeChanged;
    public void NotifyModeChanged() => ModeChanged?.Invoke();

    /// <summary>Slug of the enterprise whose organizations are listed; empty for organizations outside any visible enterprise.</summary>
    public string? SelectedEnterprise { get; set; }
    public HashSet<string> SelectedOrgLogins { get; } = new(StringComparer.OrdinalIgnoreCase);

    public GheScanResult? Scan { get; set; }
    public string? ScanError { get; set; }
    public bool HasScan => Scan is not null;

    public void ClearSelectionAndScan()
    {
        Scan = null;
        ScanError = null;
        SelectedOrgLogins.Clear();
        SelectedEnterprise = null;
    }
}
