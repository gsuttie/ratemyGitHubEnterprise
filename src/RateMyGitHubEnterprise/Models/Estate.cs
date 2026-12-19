namespace RateMyGitHubEnterprise.Models;

/// <summary>An organization the signed-in account belongs to, as listed on the Scope step.</summary>
public sealed class OrgSummary
{
    public string Login { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;

    /// <summary>Slug of the enterprise that owns the organization; empty when none is visible to the token.</summary>
    public string EnterpriseSlug { get; set; } = string.Empty;

    /// <summary>"admin" (organization owner) or "member".</summary>
    public string Role { get; set; } = string.Empty;
    public string Plan { get; set; } = string.Empty;
    public int? RepoCount { get; set; }

    public bool IsOwner => Role.Equals("admin", StringComparison.OrdinalIgnoreCase);
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Login : Name;
}

/// <summary>An enterprise account and the organizations in it the token can see.</summary>
public sealed class EnterpriseSummary
{
    public string Slug { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Slug : Name;
}

/// <summary>Enterprise-level policies. Every value is null when the token cannot read it (needs an enterprise owner).</summary>
public sealed class EnterpriseInfo
{
    public string Slug { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;

    public bool? SamlConfigured { get; set; }
    /// <summary>True when an OIDC provider is configured, which only Enterprise Managed Users supports.</summary>
    public bool? OidcConfigured { get; set; }
    /// <summary>ENABLED, DISABLED or NO_POLICY.</summary>
    public string? TwoFactorRequiredSetting { get; set; }
    /// <summary>ENABLED or DISABLED.</summary>
    public string? IpAllowListSetting { get; set; }
    /// <summary>ADMIN, WRITE, READ, NONE or NO_POLICY.</summary>
    public string? DefaultRepositoryPermissionSetting { get; set; }
    public int? AdminCount { get; set; }

    /// <summary>False when the owner-only settings could not be read at all.</summary>
    public bool PoliciesReadable { get; set; }

    public bool TwoFactorRequired => string.Equals(TwoFactorRequiredSetting, "ENABLED", StringComparison.OrdinalIgnoreCase);
    public bool SsoConfigured => SamlConfigured == true || OidcConfigured == true;
}

/// <summary>Everything the scan reads about one organization. Null always means "could not be read", never "off".</summary>
public sealed class OrgInfo
{
    public string Login { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string EnterpriseSlug { get; set; } = string.Empty;
    public string Plan { get; set; } = string.Empty;
    public bool ViewerIsOwner { get; set; }

    // ── Identity & access ────────────────────────────────────────────────────
    /// <summary>Sign-in goes through the company identity provider (SAML at organization or enterprise level, or managed users).</summary>
    public bool? SsoEnforced { get; set; }
    public string SsoSource { get; set; } = string.Empty;
    /// <summary>Enterprise Managed Users: accounts are created and authenticated by the identity provider.</summary>
    public bool IsManagedUsers { get; set; }
    public bool? TwoFactorRequired { get; set; }
    public int? OwnerCount { get; set; }
    public List<string> Owners { get; set; } = new();
    public int? MemberCount { get; set; }
    public int? OutsideCollaboratorCount { get; set; }

    // ── Member privileges ────────────────────────────────────────────────────
    /// <summary>"none", "read", "write" or "admin".</summary>
    public string? DefaultRepositoryPermission { get; set; }
    public bool? MembersCanCreatePublicRepos { get; set; }
    public bool? MembersCanForkPrivateRepos { get; set; }
    public bool? MembersCanChangeRepoVisibility { get; set; }
    public bool? MembersCanDeleteRepos { get; set; }
    public bool? MembersCanInviteOutsideCollaborators { get; set; }

    // ── Defaults for new repositories ────────────────────────────────────────
    public bool? SecretScanningNewRepos { get; set; }
    public bool? PushProtectionNewRepos { get; set; }
    public bool? DependabotAlertsNewRepos { get; set; }
    public bool? DependencyGraphNewRepos { get; set; }

    // ── GitHub Actions ───────────────────────────────────────────────────────
    /// <summary>"all", "none" or "selected": which repositories may run Actions.</summary>
    public string? ActionsEnabledRepositories { get; set; }
    /// <summary>"all", "local_only" or "selected": which actions and reusable workflows may run.</summary>
    public string? AllowedActions { get; set; }
    /// <summary>"read" or "write": default GITHUB_TOKEN permission.</summary>
    public string? DefaultWorkflowPermissions { get; set; }
    public bool? ActionsCanApprovePullRequests { get; set; }

    // ── Open alert backlog ───────────────────────────────────────────────────
    public int? OpenSecretAlerts { get; set; }
    public int? OpenCriticalDependabotAlerts { get; set; }
    public int? OpenCriticalCodeScanningAlerts { get; set; }
    /// <summary>Alert counts stop at this number; a count equal to it means "at least".</summary>
    public const int AlertCountCap = 300;

    // ── Repositories ─────────────────────────────────────────────────────────
    public List<RepoInfo> Repos { get; set; } = new();
    public int? TotalRepoCount { get; set; }
    /// <summary>True when the organization has more repositories than the scan limit; the most recently pushed ones were rated.</summary>
    public bool ReposTruncated { get; set; }

    public IEnumerable<RepoInfo> ActiveRepos => Repos.Where(r => !r.IsArchived);
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Login : Name;

    public static string AlertCountText(int? count) =>
        count is null ? "unknown" : count >= AlertCountCap ? $"{AlertCountCap}+" : count.Value.ToString();
}

/// <summary>One repository and the protections on its default branch.</summary>
public sealed class RepoInfo
{
    public string Name { get; set; } = string.Empty;
    /// <summary>"public", "private" or "internal".</summary>
    public string Visibility { get; set; } = string.Empty;
    public bool IsArchived { get; set; }
    public bool IsFork { get; set; }
    public string DefaultBranch { get; set; } = string.Empty;
    public DateTimeOffset? PushedAt { get; set; }

    /// <summary>Force-pushes and deletion are blocked, or pull requests are required, on the default branch.</summary>
    public bool? DefaultBranchProtected { get; set; }
    /// <summary>"ruleset", "branch protection", "both" or empty.</summary>
    public string ProtectionSource { get; set; } = string.Empty;
    /// <summary>A pull request with at least one approval is required before merging.</summary>
    public bool? RequiresReview { get; set; }
    public int? RequiredApprovals { get; set; }
    public bool? RequiresStatusChecks { get; set; }

    public bool? SecretScanning { get; set; }
    public bool? PushProtection { get; set; }
    public bool? DependabotAlerts { get; set; }
    public bool? DependabotUpdates { get; set; }
    public bool? CodeScanning { get; set; }

    /// <summary>Number of checks that are known to be off.</summary>
    public int GapCount => new[] { DefaultBranchProtected, RequiresReview, RequiresStatusChecks, SecretScanning, PushProtection, DependabotAlerts, DependabotUpdates, CodeScanning }
        .Count(v => v == false);
}

/// <summary>A report-only observation with remediation guidance.</summary>
public sealed class GheFinding
{
    /// <summary>"High", "Medium" or "Info".</summary>
    public string Severity { get; set; } = "Info";
    public string Category { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    /// <summary>Organization login, or the enterprise slug for enterprise-level findings.</summary>
    public string Scope { get; set; } = string.Empty;
    public string Fix { get; set; } = string.Empty;
}

public sealed class GheScanResult
{
    public List<string> OrgLogins { get; set; } = new();
    public EnterpriseInfo? Enterprise { get; set; }
    public List<OrgInfo> Orgs { get; set; } = new();
    public List<OrgRating> Ratings { get; set; } = new();
    public List<GheFinding> Findings { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public DateTime CompletedAt { get; set; } = DateTime.Now;

    public int RepoCount => Orgs.Sum(o => o.Repos.Count);
    public int ActiveRepoCount => Orgs.Sum(o => o.ActiveRepos.Count());
}
