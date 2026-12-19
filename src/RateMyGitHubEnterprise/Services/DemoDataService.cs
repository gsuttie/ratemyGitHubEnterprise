using RateMyGitHubEnterprise.Models;

namespace RateMyGitHubEnterprise.Services;

/// <summary>
/// A realistic, entirely fictional enterprise used by "Try with sample data". It is built to show
/// every grade band and every cap, and is rated by the same engine as a real scan.
/// </summary>
public static class DemoDataService
{
    public const string EnterpriseSlug = "contoso";

    public const string OrgPlatform = "contoso-platform";
    public const string OrgApps = "contoso-apps";
    public const string OrgData = "contoso-data";
    public const string OrgLabs = "contoso-labs";
    public const string OrgAcquired = "fabrikam-acquired";
    public const string OrgLegacy = "contoso-legacy";

    public static List<EnterpriseSummary> Enterprises() => [new() { Slug = EnterpriseSlug, Name = "Contoso (sample)" }];

    public static List<OrgSummary> Organizations() =>
        Estate().Select(o => new OrgSummary
        {
            Login = o.Login, Name = o.Name, EnterpriseSlug = EnterpriseSlug, Role = "admin", Plan = "enterprise", RepoCount = o.Repos.Count,
        }).ToList();

    public static GheScanResult Scan(IReadOnlyCollection<string> logins)
    {
        var result = new GheScanResult
        {
            OrgLogins = logins.ToList(),
            Enterprise = new EnterpriseInfo
            {
                Slug = EnterpriseSlug, Name = "Contoso (sample)", PoliciesReadable = true,
                SamlConfigured = false, OidcConfigured = false, TwoFactorRequiredSetting = "NO_POLICY",
                IpAllowListSetting = "DISABLED", DefaultRepositoryPermissionSetting = "NO_POLICY", AdminCount = 3,
            },
            Orgs = Estate().Where(o => logins.Contains(o.Login, StringComparer.OrdinalIgnoreCase)).ToList(),
        };
        GheRatingService.RateAll(result);
        result.Findings = GheFindingsBuilder.Build(result);
        result.CompletedAt = DateTime.Now;
        return result;
    }

    // ── The estate ───────────────────────────────────────────────────────────

    public static List<OrgInfo> Estate() =>
    [
        // A: everything on, nothing outstanding.
        Org(OrgPlatform, "Contoso Platform", o =>
        {
            Sso(o); o.TwoFactorRequired = true; Owners(o, "aisha-k", "marek-n", "li-wei");
            o.MemberCount = 64; o.OutsideCollaboratorCount = 0;
            Locked(o); Defaults(o, true);
            Actions(o, "selected", "read", false);
            Alerts(o, 0, 0, 0);
            o.Repos = Repos(["landing-zones", "terraform-modules", "platform-api", "identity-broker", "golden-pipeline", "observability-stack",
                "cluster-config", "policy-as-code", "dev-portal", "secrets-broker", "runner-images", "network-hub"],
                prot: 12, review: 12, checks: 12, secret: 12, push: 12, depAlerts: 12, depUpdates: 12, codeScan: 12);
        }),

        // B: solid, with a read-write workflow token and a small backlog.
        Org(OrgApps, "Contoso Apps", o =>
        {
            Sso(o); o.TwoFactorRequired = true; Owners(o, "aisha-k", "tomas-r", "priya-s", "jonas-b");
            o.MemberCount = 212; o.OutsideCollaboratorCount = 6;
            Locked(o); o.MembersCanForkPrivateRepos = true; Defaults(o, true);
            Actions(o, "selected", "write", false);
            Alerts(o, 2, 4, 0);
            o.Repos = Repos(["storefront-web", "checkout-api", "orders-service", "payments-gateway", "catalog-service", "mobile-ios", "mobile-android",
                "notifications", "customer-portal", "search-indexer", "pricing-engine", "loyalty-api", "admin-console", "design-system",
                "feature-flags", "email-templates", "cart-service", "returns-service", "partner-api", "qa-automation"],
                prot: 18, review: 16, checks: 12, secret: 20, push: 16, depAlerts: 20, depUpdates: 14, codeScan: 12, archived: 2);
        }),

        // C: scores a B on points, but fewer than half of the default branches are protected, so the grade is capped.
        Org(OrgData, "Contoso Data", o =>
        {
            Sso(o); o.TwoFactorRequired = true; Owners(o, "nadia-f", "owen-d", "sam-t");
            o.MemberCount = 88; o.OutsideCollaboratorCount = 11;
            Locked(o); Defaults(o, true);
            Actions(o, "selected", "read", false);
            Alerts(o, 4, 9, 1);
            o.Repos = Repos(["lakehouse-etl", "dbt-models", "feature-store", "ml-training", "reporting-api", "airflow-dags", "data-contracts",
                "notebooks", "streaming-jobs", "quality-checks"],
                prot: 4, review: 4, checks: 3, secret: 10, push: 8, depAlerts: 10, depUpdates: 8, codeScan: 8);
        }),

        // D: two-factor but no single sign-on, any action allowed, a third of the branches open.
        Org(OrgLabs, "Contoso Labs", o =>
        {
            NoSso(o); o.TwoFactorRequired = true; Owners(o, "dev-lead-labs", "research-lead");
            o.MemberCount = 31; o.OutsideCollaboratorCount = 14;
            Open(o); o.DefaultRepositoryPermission = "read"; Defaults(o, false); o.DependencyGraphNewRepos = true; o.DependabotAlertsNewRepos = true;
            Actions(o, "all", "read", false);
            Alerts(o, 3, 6, 3);
            o.Repos = Repos(["prototype-chat", "vision-poc", "edge-agent", "hackathon-2026", "llm-eval", "iot-simulator", "ar-demo", "pricing-experiment"],
                prot: 6, review: 4, checks: 1, secret: 5, push: 2, depAlerts: 7, depUpdates: 2, codeScan: 2);
        }),

        // E: an acquisition that was never brought into line.
        Org(OrgAcquired, "Fabrikam (acquired)", o =>
        {
            NoSso(o); o.TwoFactorRequired = true; Owners(o, "fab-admin1", "fab-admin2", "fab-admin3", "fab-admin4", "fab-admin5", "fab-admin6", "fab-admin7", "fab-admin8");
            o.MemberCount = 47; o.OutsideCollaboratorCount = 22;
            Open(o); o.DefaultRepositoryPermission = "write"; Defaults(o, false); o.DependencyGraphNewRepos = true; o.DependabotAlertsNewRepos = true;
            Actions(o, "all", "write", false);
            Alerts(o, 23, 41, 6);
            o.Repos = Repos(["fabrikam-erp", "fabrikam-web", "billing-core", "warehouse-sync", "edi-bridge", "reports-legacy", "intranet",
                "customer-db-scripts", "installer", "support-tools"],
                prot: 4, review: 3, checks: 1, secret: 4, push: 1, depAlerts: 5, depUpdates: 1, codeScan: 1, archived: 3);
        }),

        // F: a password is all it takes, and every member is an admin.
        Org(OrgLegacy, "Contoso Legacy", o =>
        {
            NoSso(o); o.TwoFactorRequired = false; Owners(o, "old-admin");
            o.MemberCount = 19; o.OutsideCollaboratorCount = 9;
            Open(o); o.DefaultRepositoryPermission = "admin"; Defaults(o, false);
            Actions(o, "all", "write", true);
            Alerts(o, null, 58, null);
            o.Repos = Repos(["mainframe-bridge", "vb6-billing", "ftp-jobs", "classic-asp-site", "cron-scripts", "payroll-export"],
                prot: 0, review: 0, checks: 0, secret: 0, push: 0, depAlerts: 1, depUpdates: 0, codeScan: 0);
        }),
    ];

    // ── Builders ─────────────────────────────────────────────────────────────

    private static OrgInfo Org(string login, string name, Action<OrgInfo> configure)
    {
        var o = new OrgInfo { Login = login, Name = name, EnterpriseSlug = EnterpriseSlug, Plan = "enterprise", ViewerIsOwner = true };
        configure(o);
        o.TotalRepoCount = o.Repos.Count;
        return o;
    }

    private static void Sso(OrgInfo o) { o.SsoEnforced = true; o.SsoSource = "organization SAML"; }
    private static void NoSso(OrgInfo o) => o.SsoEnforced = false;
    private static void Owners(OrgInfo o, params string[] logins) { o.Owners = logins.ToList(); o.OwnerCount = logins.Length; }

    /// <summary>Tight member privileges.</summary>
    private static void Locked(OrgInfo o)
    {
        o.DefaultRepositoryPermission = "read";
        o.MembersCanCreatePublicRepos = false;
        o.MembersCanForkPrivateRepos = false;
        o.MembersCanChangeRepoVisibility = false;
        o.MembersCanDeleteRepos = false;
        o.MembersCanInviteOutsideCollaborators = false;
    }

    /// <summary>GitHub's out-of-the-box, permissive member privileges.</summary>
    private static void Open(OrgInfo o)
    {
        o.MembersCanCreatePublicRepos = true;
        o.MembersCanForkPrivateRepos = true;
        o.MembersCanChangeRepoVisibility = true;
        o.MembersCanDeleteRepos = true;
        o.MembersCanInviteOutsideCollaborators = true;
    }

    private static void Defaults(OrgInfo o, bool on)
    {
        o.SecretScanningNewRepos = on;
        o.PushProtectionNewRepos = on;
        o.DependabotAlertsNewRepos = on;
        o.DependencyGraphNewRepos = on;
    }

    private static void Actions(OrgInfo o, string allowed, string token, bool canApprove)
    {
        o.ActionsEnabledRepositories = "all";
        o.AllowedActions = allowed;
        o.DefaultWorkflowPermissions = token;
        o.ActionsCanApprovePullRequests = canApprove;
    }

    private static void Alerts(OrgInfo o, int? secrets, int? dependabot, int? codeScanning)
    {
        o.OpenSecretAlerts = secrets;
        o.OpenCriticalDependabotAlerts = dependabot;
        o.OpenCriticalCodeScanningAlerts = codeScanning;
    }

    /// <summary>
    /// Builds the repositories for an organization. Each count says how many of the active repositories
    /// (in list order) have that control; the last <paramref name="archived"/> names become archived repositories.
    /// </summary>
    private static List<RepoInfo> Repos(string[] names, int prot, int review, int checks, int secret, int push,
        int depAlerts, int depUpdates, int codeScan, int archived = 0)
    {
        var repos = new List<RepoInfo>();
        var activeCount = names.Length - archived;
        for (var i = 0; i < names.Length; i++)
        {
            var isArchived = i >= activeCount;
            var isProtected = !isArchived && i < prot;
            repos.Add(new RepoInfo
            {
                Name = names[i],
                Visibility = i % 7 == 3 ? "public" : i % 3 == 0 ? "internal" : "private",
                IsArchived = isArchived,
                DefaultBranch = i % 5 == 4 ? "master" : "main",
                PushedAt = DateTimeOffset.UtcNow.AddDays(isArchived ? -700 - i * 30 : -(i * 3 + 1)),
                DefaultBranchProtected = isArchived ? null : isProtected,
                ProtectionSource = isProtected ? (i % 4 == 1 ? "branch protection" : "ruleset") : "",
                RequiresReview = isArchived ? null : i < review,
                RequiredApprovals = !isArchived && i < review ? (i % 3 == 0 ? 2 : 1) : null,
                RequiresStatusChecks = isArchived ? null : i < checks,
                SecretScanning = isArchived ? null : i < secret,
                PushProtection = isArchived ? null : i < push,
                DependabotAlerts = isArchived ? null : i < depAlerts,
                DependabotUpdates = isArchived ? null : i < depUpdates,
                CodeScanning = isArchived ? null : i < codeScan,
            });
        }
        return repos;
    }
}
