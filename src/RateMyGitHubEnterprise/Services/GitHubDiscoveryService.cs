using System.Text.Json;
using RateMyGitHubEnterprise.Models;
using RateMyGitHubEnterprise.Services.GitHub;

namespace RateMyGitHubEnterprise.Services;

/// <summary>What the Scope step lists: the account, its organizations and the enterprises that own them.</summary>
public sealed record OrganizationListing(string Viewer, List<OrgSummary> Organizations, List<EnterpriseSummary> Enterprises);

/// <summary>
/// Reads an enterprise's setup through the GitHub API: organization settings, sign-in policy, Actions policy,
/// repositories with their default-branch rules and security features, and the open alert backlog.
/// Read-only. Anything the token may not see is recorded as unknown (null) and reported as a warning.
/// </summary>
public sealed class GitHubDiscoveryService
{
    private readonly IGitHubApi _api;
    private readonly GitHubOptions _options;
    private readonly ILogger<GitHubDiscoveryService> _log;

    public GitHubDiscoveryService(IGitHubApi api, GitHubOptions options, ILogger<GitHubDiscoveryService> log)
    {
        _api = api;
        _options = options;
        _log = log;
    }

    // ── Scope step: which organizations can this token see? ──────────────────

    public async Task<OrganizationListing> ListOrganizationsAsync(CancellationToken ct = default)
    {
        var user = await _api.TryGetAsync("/user", ct);
        if (!user.Ok) throw new GitHubApiException(user.Status, user.Message);
        var viewer = user.Body?.Str("login") ?? "";

        var orgs = new Dictionary<string, OrgSummary>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var m in await _api.GetListAsync("/user/memberships/orgs?state=active&per_page=100", ct: ct))
                if (m.Str("organization", "login") is { } login)
                    orgs[login] = new OrgSummary { Login = login, Role = m.Str("role") ?? "" };
        }
        catch (GitHubApiException ex)
        {
            // Fine-grained tokens cannot list memberships; fall back to the plain organization list.
            _log.LogInformation("Memberships not readable ({Message}); falling back to /user/orgs", ex.Message);
            foreach (var o in await _api.GetListAsync("/user/orgs?per_page=100", ct: ct))
                if (o.Str("login") is { } login)
                    orgs[login] = new OrgSummary { Login = login };
        }

        var enterprises = new List<EnterpriseSummary>();
        try
        {
            var root = await _api.GraphQlAsync(
                "query { viewer { enterprises(first: 20) { nodes { slug name organizations(first: 100) { nodes { login } } } } } }", ct: ct);
            foreach (var e in root.Items("data", "viewer", "enterprises", "nodes"))
            {
                if (e.Str("slug") is not { } slug) continue;
                var mine = e.Items("organizations", "nodes")
                    .Select(n => n.Str("login")).Where(l => l is not null && orgs.ContainsKey(l)).ToList();
                if (mine.Count == 0) continue;
                enterprises.Add(new EnterpriseSummary { Slug = slug, Name = e.Str("name") ?? slug });
                foreach (var login in mine) orgs[login!].EnterpriseSlug = slug;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogInformation("Enterprises not readable: {Message}", ex.Message);
        }

        await Task.WhenAll(orgs.Values.Select(async o =>
        {
            var detail = await _api.TryGetAsync($"/orgs/{o.Login}", ct);
            if (detail is not { Ok: true, Body: { } body }) return;
            o.Name = body.Str("name") ?? "";
            o.Plan = body.Str("plan", "name") ?? "";
            o.RepoCount = TotalRepos(body);
        }));

        return new OrganizationListing(viewer,
            orgs.Values.OrderBy(o => o.DisplayName, StringComparer.OrdinalIgnoreCase).ToList(),
            enterprises.OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase).ToList());
    }

    // ── Scan ─────────────────────────────────────────────────────────────────

    public async Task<GheScanResult> ScanAsync(IReadOnlyList<OrgSummary> orgs, string? enterpriseSlug,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var result = new GheScanResult { OrgLogins = orgs.Select(o => o.Login).ToList() };

        if (!string.IsNullOrEmpty(enterpriseSlug))
        {
            progress?.Report($"Reading enterprise policies for '{enterpriseSlug}'…");
            result.Enterprise = await ReadEnterpriseAsync(enterpriseSlug, result.Warnings, ct);
        }

        for (var i = 0; i < orgs.Count; i++)
        {
            progress?.Report($"{orgs[i].Login} ({i + 1} of {orgs.Count}): reading organization settings…");
            result.Orgs.Add(await ScanOrgAsync(orgs[i], result.Enterprise, result.Warnings, progress, ct));
        }

        GheRatingService.RateAll(result);
        result.Findings = GheFindingsBuilder.Build(result);
        result.CompletedAt = DateTime.Now;
        return result;
    }

    internal async Task<EnterpriseInfo> ReadEnterpriseAsync(string slug, List<string> warnings, CancellationToken ct)
    {
        var info = new EnterpriseInfo { Slug = slug, Name = slug };
        try
        {
            var root = await _api.GraphQlAsync(
                """
                query($slug: String!) {
                  enterprise(slug: $slug) {
                    name
                    ownerInfo {
                      samlIdentityProvider { ssoUrl }
                      oidcProvider { id }
                      twoFactorRequiredSetting
                      ipAllowListEnabledSetting
                      defaultRepositoryPermissionSetting
                      admins(first: 1) { totalCount }
                    }
                  }
                }
                """, new { slug }, ct);

            info.Name = root.Str("data", "enterprise", "name") ?? slug;
            if (root.Prop("data", "enterprise", "ownerInfo") is { ValueKind: JsonValueKind.Object } owner)
            {
                info.PoliciesReadable = true;
                info.SamlConfigured = root.HasErrorAt("samlIdentityProvider") ? null : owner.Prop("samlIdentityProvider") is not null;
                info.OidcConfigured = root.HasErrorAt("oidcProvider") ? null : owner.Prop("oidcProvider") is not null;
                info.TwoFactorRequiredSetting = owner.Str("twoFactorRequiredSetting");
                info.IpAllowListSetting = owner.Str("ipAllowListEnabledSetting");
                info.DefaultRepositoryPermissionSetting = owner.Str("defaultRepositoryPermissionSetting");
                info.AdminCount = owner.Int("admins", "totalCount");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogInformation("Enterprise {Slug} not readable: {Message}", slug, ex.Message);
        }

        if (!info.PoliciesReadable)
            warnings.Add($"Enterprise policies for '{slug}' could not be read. That needs an enterprise owner and a token with the read:enterprise scope " +
                         "(gh auth refresh -s read:enterprise). Organizations were still rated on their own settings.");
        return info;
    }

    internal async Task<OrgInfo> ScanOrgAsync(OrgSummary summary, EnterpriseInfo? enterprise, List<string> warnings,
        IProgress<string>? progress, CancellationToken ct)
    {
        var login = summary.Login;
        var unreadable = new List<string>();
        var o = new OrgInfo
        {
            Login = login,
            Name = summary.Name,
            EnterpriseSlug = summary.EnterpriseSlug,
            Plan = summary.Plan,
            ViewerIsOwner = summary.IsOwner,
        };

        // ── Organization settings ────────────────────────────────────────────
        var org = await _api.TryGetAsync($"/orgs/{login}", ct);
        if (org is { Ok: true, Body: { } body })
        {
            if (string.IsNullOrEmpty(o.Name)) o.Name = body.Str("name") ?? "";
            if (string.IsNullOrEmpty(o.Plan)) o.Plan = body.Str("plan", "name") ?? "";
            o.TotalRepoCount = TotalRepos(body);
            o.TwoFactorRequired = body.Bool("two_factor_requirement_enabled");
            o.DefaultRepositoryPermission = body.Str("default_repository_permission");
            o.MembersCanCreatePublicRepos = body.Bool("members_can_create_public_repositories")
                                            ?? (body.Bool("members_can_create_repositories") == false ? false : null);
            o.MembersCanForkPrivateRepos = body.Bool("members_can_fork_private_repositories");
            o.MembersCanChangeRepoVisibility = body.Bool("members_can_change_repo_visibility");
            o.MembersCanDeleteRepos = body.Bool("members_can_delete_repositories");
            o.MembersCanInviteOutsideCollaborators = body.Bool("members_can_invite_outside_collaborators");
            o.SecretScanningNewRepos = body.Bool("secret_scanning_enabled_for_new_repositories");
            o.PushProtectionNewRepos = body.Bool("secret_scanning_push_protection_enabled_for_new_repositories");
            o.DependabotAlertsNewRepos = body.Bool("dependabot_alerts_enabled_for_new_repositories");
            o.DependencyGraphNewRepos = body.Bool("dependency_graph_enabled_for_new_repositories");
            if (o.DefaultRepositoryPermission is null) unreadable.Add("member privileges");
        }
        else
        {
            unreadable.Add("organization settings");
        }

        // ── People ───────────────────────────────────────────────────────────
        try
        {
            var owners = await _api.GetListAsync($"/orgs/{login}/members?role=admin&per_page=100", 200, ct);
            o.Owners = owners.Select(m => m.Str("login") ?? "").Where(l => l.Length > 0).ToList();
            o.OwnerCount = o.Owners.Count;
        }
        catch (GitHubApiException) { unreadable.Add("owners"); }

        o.MemberCount = await CountOrNullAsync($"/orgs/{login}/members", ct);
        o.OutsideCollaboratorCount = await CountOrNullAsync($"/orgs/{login}/outside_collaborators", ct);

        // ── Sign-in ──────────────────────────────────────────────────────────
        try
        {
            var root = await _api.GraphQlAsync(
                "query($login: String!) { organization(login: $login) { samlIdentityProvider { ssoUrl } requiresTwoFactorAuthentication } }",
                new { login }, ct);
            if (root.Prop("data", "organization") is { ValueKind: JsonValueKind.Object } gql)
            {
                if (gql.Prop("samlIdentityProvider") is not null)
                {
                    o.SsoEnforced = true;
                    o.SsoSource = "organization SAML";
                }
                else if (summary.IsOwner && !root.HasErrorAt("samlIdentityProvider"))
                {
                    // Only an owner is shown the identity provider, so only an owner's null means "none".
                    o.SsoEnforced = false;
                }
                o.TwoFactorRequired ??= gql.Bool("requiresTwoFactorAuthentication");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogInformation("SAML for {Org} not readable: {Message}", login, ex.Message);
        }

        if (enterprise is { SamlConfigured: true })
        {
            o.SsoEnforced = true;
            o.SsoSource = "enterprise SAML";
        }
        if (enterprise is { OidcConfigured: true } || LooksLikeManagedUsers(o.Owners))
        {
            o.SsoEnforced = true;
            o.IsManagedUsers = true;
            o.SsoSource = "Enterprise Managed Users";
        }
        if (enterprise is { TwoFactorRequired: true }) o.TwoFactorRequired = true;

        if (o.SsoEnforced is null) unreadable.Add("single sign-on");
        if (o.TwoFactorRequired is null && !o.IsManagedUsers) unreadable.Add("the two-factor requirement");

        // ── GitHub Actions policy ────────────────────────────────────────────
        var permissions = await _api.TryGetAsync($"/orgs/{login}/actions/permissions", ct);
        if (permissions is { Ok: true, Body: { } perms })
        {
            o.ActionsEnabledRepositories = perms.Str("enabled_repositories");
            o.AllowedActions = perms.Str("allowed_actions");
        }
        var workflow = await _api.TryGetAsync($"/orgs/{login}/actions/permissions/workflow", ct);
        if (workflow is { Ok: true, Body: { } wf })
        {
            o.DefaultWorkflowPermissions = wf.Str("default_workflow_permissions");
            o.ActionsCanApprovePullRequests = wf.Bool("can_approve_pull_request_reviews");
        }
        if (!permissions.Ok || !workflow.Ok) unreadable.Add("the Actions policy");

        // ── Repositories ─────────────────────────────────────────────────────
        await ReadRepositoriesAsync(o, unreadable, progress, ct);

        // ── Open alerts ──────────────────────────────────────────────────────
        progress?.Report($"{login}: counting open alerts…");
        o.OpenSecretAlerts = await AlertCountAsync($"/orgs/{login}/secret-scanning/alerts?state=open&per_page=100", ct);
        o.OpenCriticalDependabotAlerts = await AlertCountAsync($"/orgs/{login}/dependabot/alerts?state=open&severity=critical&per_page=100", ct);
        o.OpenCriticalCodeScanningAlerts = await AlertCountAsync($"/orgs/{login}/code-scanning/alerts?state=open&severity=critical&per_page=100", ct);
        if (o.OpenSecretAlerts is null && o.OpenCriticalDependabotAlerts is null && o.OpenCriticalCodeScanningAlerts is null)
            unreadable.Add("open alerts");

        if (unreadable.Count > 0)
            warnings.Add($"{login}: could not read {string.Join(", ", unreadable)}. Those checks earn half points instead of a verdict. " +
                         (summary.IsOwner
                             ? "The token is missing a scope: run 'gh auth refresh -s admin:org,security_events' and scan again."
                             : "Scan as an organization owner for the full picture."));
        if (o.ReposTruncated)
            warnings.Add($"{login}: rated the {o.Repos.Count} most recently pushed of {o.TotalRepoCount} repositories (GitHub:MaxReposPerOrg).");

        return o;
    }

    private async Task ReadRepositoriesAsync(OrgInfo o, List<string> unreadable, IProgress<string>? progress, CancellationToken ct)
    {
        var login = o.Login;
        var max = Math.Max(1, _options.MaxReposPerOrg);

        progress?.Report($"{login}: listing repositories…");
        List<JsonElement> listed;
        try
        {
            listed = await _api.GetListAsync($"/orgs/{login}/repos?type=all&sort=pushed&direction=desc&per_page=100", max, ct);
        }
        catch (GitHubApiException)
        {
            unreadable.Add("repositories");
            return;
        }

        foreach (var r in listed)
        {
            if (r.Str("name") is not { } name) continue;
            o.Repos.Add(new RepoInfo
            {
                Name = name,
                Visibility = r.Str("visibility") ?? (r.Bool("private") == true ? "private" : "public"),
                IsArchived = r.Bool("archived") == true,
                IsFork = r.Bool("fork") == true,
                DefaultBranch = r.Str("default_branch") ?? "",
                PushedAt = r.Str("pushed_at") is { } pushed && DateTimeOffset.TryParse(pushed, out var at) ? at : null,
                SecretScanning = r.Enabled("security_and_analysis", "secret_scanning"),
                PushProtection = r.Enabled("security_and_analysis", "secret_scanning_push_protection"),
                DependabotUpdates = r.Enabled("security_and_analysis", "dependabot_security_updates"),
            });
        }
        o.TotalRepoCount ??= o.Repos.Count;
        o.ReposTruncated = o.TotalRepoCount > o.Repos.Count && o.Repos.Count >= max;

        var active = o.ActiveRepos.ToList();
        if (active.Count == 0) return;
        if (active.All(r => r.SecretScanning is null)) unreadable.Add("repository security settings");

        // Classic branch protection and Dependabot alerts come from GraphQL, 50 repositories per request.
        var classic = await ReadClassicProtectionAsync(login, o.Repos.Count, ct);
        if (classic is null) unreadable.Add("classic branch protection");

        progress?.Report($"{login}: checking branch rules and code scanning on {active.Count} repositor{(active.Count == 1 ? "y" : "ies")}…");
        var done = 0;
        await Task.WhenAll(active.Select(async repo =>
        {
            ClassicRule? rule = null;
            var classicKnown = classic is not null && classic.TryGetValue(repo.Name, out rule);
            if (classicKnown && rule!.DependabotAlerts is { } alerts) repo.DependabotAlerts = alerts;

            await ReadBranchRulesAsync(login, repo, classicKnown ? rule : null, ct);
            repo.CodeScanning = await ReadCodeScanningAsync(login, repo.Name, ct);

            var n = Interlocked.Increment(ref done);
            if (n % 25 == 0) progress?.Report($"{login}: checked {n} of {active.Count} repositories…");
        }));

        if (active.All(r => r.DefaultBranchProtected is null)) unreadable.Add("branch rules");
    }

    /// <summary>What GraphQL knows about a repository's default branch; <see cref="RuleKnown"/> is false when the token may not see protection rules.</summary>
    internal sealed record ClassicRule(bool RuleKnown, bool Exists, bool BlocksForcePush, bool RequiresReview, int Approvals, bool RequiresStatusChecks, bool? DependabotAlerts);

    private async Task<Dictionary<string, ClassicRule>?> ReadClassicProtectionAsync(string login, int wanted, CancellationToken ct)
    {
        const string query =
            """
            query($login: String!, $cursor: String) {
              organization(login: $login) {
                repositories(first: 50, after: $cursor, orderBy: { field: PUSHED_AT, direction: DESC }) {
                  pageInfo { hasNextPage endCursor }
                  nodes {
                    name
                    hasVulnerabilityAlertsEnabled
                    defaultBranchRef {
                      branchProtectionRule {
                        requiresApprovingReviews requiredApprovingReviewCount requiresStatusChecks allowsForcePushes
                      }
                    }
                  }
                }
              }
            }
            """;

        var rules = new Dictionary<string, ClassicRule>(StringComparer.OrdinalIgnoreCase);
        string? cursor = null;
        try
        {
            // A few spare pages: the REST and GraphQL orderings can differ slightly at the cut-off.
            for (var page = 0; page < wanted / 50 + 3; page++)
            {
                var root = await _api.GraphQlAsync(query, new { login, cursor }, ct);
                if (root.Prop("data", "organization", "repositories") is not { } repos) return rules.Count > 0 ? rules : null;
                var ruleKnown = !root.HasErrorAt("branchProtectionRule");
                var alertsKnown = !root.HasErrorAt("hasVulnerabilityAlertsEnabled");

                foreach (var node in repos.Items("nodes"))
                {
                    if (node.Str("name") is not { } name) continue;
                    var rule = node.Prop("defaultBranchRef", "branchProtectionRule");
                    rules[name] = new ClassicRule(
                        RuleKnown: ruleKnown,
                        Exists: rule is not null,
                        BlocksForcePush: rule is { } r1 && r1.Bool("allowsForcePushes") != true,
                        RequiresReview: rule is { } r2 && r2.Bool("requiresApprovingReviews") == true,
                        Approvals: rule?.Int("requiredApprovingReviewCount") ?? 0,
                        RequiresStatusChecks: rule is { } r3 && r3.Bool("requiresStatusChecks") == true,
                        DependabotAlerts: alertsKnown ? node.Bool("hasVulnerabilityAlertsEnabled") : null);
                }

                if (repos.Bool("pageInfo", "hasNextPage") != true) break;
                cursor = repos.Str("pageInfo", "endCursor");
            }
            return rules;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogInformation("Branch protection for {Org} not readable: {Message}", login, ex.Message);
            return rules.Count > 0 ? rules : null;
        }
    }

    /// <summary>
    /// Combines the two ways a default branch can be protected: rulesets (repository, organization and
    /// enterprise rulesets all show up on the branch) and classic branch protection.
    /// </summary>
    private async Task ReadBranchRulesAsync(string login, RepoInfo repo, ClassicRule? classic, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(repo.DefaultBranch)) return;

        var rulesets = await _api.TryGetAsync($"/repos/{login}/{repo.Name}/rules/branches/{Uri.EscapeDataString(repo.DefaultBranch)}?per_page=100", ct);
        var rulesetKnown = rulesets is { Ok: true, Body.ValueKind: JsonValueKind.Array };
        var classicKnown = classic is { RuleKnown: true };

        bool rsProtected = false, rsReview = false, rsChecks = false;
        var rsApprovals = 0;
        if (rulesetKnown)
            foreach (var rule in rulesets.Body!.Value.EnumerateArray())
                switch (rule.Str("type"))
                {
                    case "non_fast_forward" or "deletion":
                        rsProtected = true;
                        break;
                    case "pull_request":
                        rsProtected = true;
                        rsApprovals = Math.Max(rsApprovals, rule.Int("parameters", "required_approving_review_count") ?? 0);
                        rsReview |= rsApprovals >= 1;
                        break;
                    case "required_status_checks":
                        rsChecks = true;
                        break;
                }

        var cProtected = classicKnown && classic!.Exists && classic.BlocksForcePush;
        var cReview = classicKnown && classic!.RequiresReview && classic.Approvals >= 1;
        var cChecks = classicKnown && classic!.RequiresStatusChecks;

        // "Not protected" is only a verdict when both sources were readable; a yes from either is enough.
        var bothKnown = rulesetKnown && classicKnown;
        repo.DefaultBranchProtected = rsProtected || cProtected ? true : bothKnown ? false : null;
        repo.RequiresReview = rsReview || cReview ? true : bothKnown ? false : null;
        repo.RequiresStatusChecks = rsChecks || cChecks ? true : bothKnown ? false : null;
        repo.RequiredApprovals = repo.RequiresReview == true ? Math.Max(rsApprovals, cReview ? classic!.Approvals : 0) : null;
        repo.ProtectionSource = (rsProtected, cProtected) switch
        {
            (true, true) => "both",
            (true, false) => "ruleset",
            (false, true) => "branch protection",
            _ => ""
        };
    }

    /// <summary>A repository counts as code-scanned when at least one analysis has been uploaded (default or advanced setup, or a third-party tool).</summary>
    private async Task<bool?> ReadCodeScanningAsync(string login, string repo, CancellationToken ct)
    {
        var result = await _api.TryGetAsync($"/repos/{login}/{repo}/code-scanning/analyses?per_page=1", ct);
        if (result.Ok) return result.Body is { ValueKind: JsonValueKind.Array } a && a.GetArrayLength() > 0;
        if (result.Status == 404) return false; // "no analysis found"
        if (result.Status == 403 &&
            (result.Message.Contains("Advanced Security", StringComparison.OrdinalIgnoreCase) ||
             result.Message.Contains("Code Security", StringComparison.OrdinalIgnoreCase) ||
             result.Message.Contains("not enabled", StringComparison.OrdinalIgnoreCase)))
            return false;
        return null;
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private async Task<int?> CountOrNullAsync(string path, CancellationToken ct)
    {
        try { return await _api.CountAsync(path, ct); }
        catch (GitHubApiException) { return null; }
    }

    private async Task<int?> AlertCountAsync(string path, CancellationToken ct)
    {
        try { return (await _api.GetListAsync(path, OrgInfo.AlertCountCap, ct)).Count; }
        catch (GitHubApiException) { return null; }
    }

    private static int? TotalRepos(JsonElement org)
    {
        var pub = org.Int("public_repos");
        var priv = org.Int("total_private_repos") ?? org.Int("owned_private_repos");
        return pub is null && priv is null ? null : (pub ?? 0) + (priv ?? 0);
    }

    /// <summary>
    /// Enterprise Managed Users accounts are named "handle_shortcode". When every owner (at least two) carries
    /// the same suffix, the organization is treated as managed: sign-in and multi-factor live in the identity provider.
    /// </summary>
    internal static bool LooksLikeManagedUsers(IReadOnlyCollection<string> ownerLogins)
    {
        if (ownerLogins.Count < 2) return false;
        var suffixes = ownerLogins
            .Select(l => l.LastIndexOf('_') is var i and > 0 && i < l.Length - 1 ? l[(i + 1)..] : null)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return suffixes.Count == 1 && suffixes[0] is not null;
    }
}
