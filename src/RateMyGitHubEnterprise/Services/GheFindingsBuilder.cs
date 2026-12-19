using RateMyGitHubEnterprise.Models;

namespace RateMyGitHubEnterprise.Services;

/// <summary>Report-only findings for a scan result, each with concrete remediation guidance attached.</summary>
public static class GheFindingsBuilder
{
    public static readonly IReadOnlyDictionary<string, string> FixByCategory = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["No single sign-on"] = "Configure SAML single sign-on at enterprise level (Enterprise → Settings → Authentication security) so it applies to every organization, test it, then tick 'Require SAML authentication'. Members who have not linked an identity are removed when it is enforced, so announce it first.",
        ["Two-factor not required"] = "Organization → Settings → Authentication security → 'Require two-factor authentication for everyone'. Better still, set it once as an enterprise policy. Members without 2FA lose access to organization resources until they enable it, so check People → filter '2FA: disabled' first.",
        ["Single owner"] = "Organization → People → change a second trusted person's role to Owner. Two owners is the minimum so that one lost or locked account cannot strand the organization.",
        ["Too many owners"] = "Organization → People → filter by role Owner and move day-to-day administrators to narrower roles: the security manager role, a custom organization role, or team maintainer. Owners can delete the organization and every repository in it.",
        ["Unprotected default branches"] = "Create one organization ruleset instead of fixing repositories one by one: Organization → Settings → Repository → Rulesets → New branch ruleset, target 'All repositories' and 'Default branch', enable 'Restrict deletions' and 'Block force pushes', set enforcement to Active.",
        ["No required review"] = "In the same organization ruleset enable 'Require a pull request before merging' with at least 1 required approval, and tick 'Dismiss stale approvals' and 'Require approval of the most recent push'. Start in Evaluate mode to see what it would block.",
        ["No required status checks"] = "Add 'Require status checks to pass' to the ruleset and name the CI check each repository must pass. Repositories with different pipelines can use a required workflow or their own repository ruleset.",
        ["Secret scanning off"] = "Organization → Settings → Advanced Security → Configurations: apply the 'GitHub recommended' configuration (or your own with secret scanning enabled) to all repositories. Private and internal repositories need a Secret Protection licence.",
        ["Push protection off"] = "Enable push protection in the security configuration applied to the repositories (Organization → Settings → Advanced Security → Configurations). It blocks a commit that contains a recognised secret before it reaches GitHub.",
        ["Dependabot alerts off"] = "Enable the dependency graph and Dependabot alerts in the security configuration applied to the repositories. They are free for every repository.",
        ["Dependabot security updates off"] = "Enable Dependabot security updates in the security configuration so a vulnerable dependency arrives as a ready-to-merge pull request instead of only an alert.",
        ["Code scanning off"] = "Enable CodeQL default setup in the security configuration (Organization → Settings → Advanced Security → Configurations). It needs no workflow file. Private and internal repositories need a Code Security licence.",
        ["New repositories unprotected"] = "Organization → Settings → Advanced Security → Configurations → set a default configuration for new repositories, so every repository starts with secret scanning, push protection, the dependency graph and Dependabot alerts.",
        ["Open secret alerts"] = "Work through Organization → Security → Secret scanning. For each alert revoke the credential at its provider first, then rotate it and close the alert as 'Revoked'. A secret in Git history stays exposed after the file is edited.",
        ["Critical Dependabot alerts"] = "Organization → Security → Dependabot, filter severity:critical. Merge the Dependabot pull request where one exists; where none can be made, upgrade manually or dismiss with a recorded reason.",
        ["Critical code scanning alerts"] = "Organization → Security → Code scanning, filter severity:critical. Fix in code, or dismiss as false positive / won't fix with a comment so the decision is auditable.",
        ["Any action allowed"] = "Organization → Settings → Actions → General → Policies → 'Allow enterprise, and select non-enterprise, actions and reusable workflows'. Allow actions created by GitHub and by verified creators, and list any others explicitly, pinned to a commit SHA.",
        ["Read-write workflow token"] = "Organization → Settings → Actions → General → Workflow permissions → 'Read repository contents and packages permissions'. Workflows that need more declare it with a permissions: block.",
        ["Workflows can approve pull requests"] = "Organization → Settings → Actions → General → untick 'Allow GitHub Actions to create and approve pull requests', so a workflow cannot satisfy a required review on its own change.",
        ["Base permission too broad"] = "Organization → Settings → Member privileges → Base permissions → 'Read' (or 'No permission'). Grant write access through teams on the repositories each team owns.",
        ["Public repository creation"] = "Organization → Settings → Member privileges → Repository creation → untick 'Public'. Make publishing a deliberate step taken by an owner.",
        ["Private repository forking"] = "Organization → Settings → Member privileges → untick 'Allow forking of private and internal repositories'. A fork in a personal account sits outside your policies.",
        ["Visibility changes"] = "Organization → Settings → Member privileges → untick 'Allow members to change repository visibilities for this organization'.",
        ["Repository deletion"] = "Organization → Settings → Member privileges → untick 'Allow members to delete or transfer repositories for this organization'.",
        ["Outside collaborator invites"] = "Organization → Settings → Member privileges → Repository invitations → allow only organization owners to invite outside collaborators.",
        ["Enterprise two-factor policy"] = "Enterprise → Settings → Authentication security → 'Require two-factor authentication for all organizations in the enterprise', so no organization can opt out.",
        ["Enterprise policies not visible"] = "Scan as an enterprise owner with the read:enterprise scope (gh auth refresh -s read:enterprise) to include enterprise-level single sign-on, two-factor and IP allow list policy.",
        ["Limited visibility"] = "Scan as an organization owner with the admin:org and security_events scopes (gh auth refresh -s admin:org,security_events). The app only reads; the scopes are what GitHub requires to show these settings.",
    };

    public static string FixFor(string category) =>
        FixByCategory.TryGetValue(category, out var fix)
            ? fix
            : "Review this finding in the organization's settings on GitHub and adjust the configuration accordingly.";

    public static List<GheFinding> Build(GheScanResult result)
    {
        var findings = new List<GheFinding>();

        void Add(string severity, string category, string message, string scope) =>
            findings.Add(new GheFinding { Severity = severity, Category = category, Message = message, Scope = scope, Fix = FixFor(category) });

        if (result.Enterprise is { } ent)
        {
            if (!ent.PoliciesReadable)
                Add("Info", "Enterprise policies not visible",
                    $"Enterprise '{ent.Slug}' policies could not be read with this token, so enterprise-wide enforcement is not reflected.", ent.Slug);
            else if (!ent.TwoFactorRequired && !ent.SsoConfigured)
                Add("Medium", "Enterprise two-factor policy",
                    $"Enterprise '{ent.Name}' does not require two-factor authentication as a policy — each organization decides for itself.", ent.Slug);
        }

        foreach (var o in result.Orgs)
        {
            var active = o.ActiveRepos.ToList();

            // ── Identity & access ────────────────────────────────────────────
            if (o.SsoEnforced == false)
                Add("High", "No single sign-on",
                    $"Organization '{o.Login}' has no SAML single sign-on: accounts are not tied to the identity provider, so leavers keep access until removed by hand.", o.Login);

            if (o.TwoFactorRequired == false && !o.IsManagedUsers)
                Add("High", "Two-factor not required",
                    $"Organization '{o.Login}' does not require two-factor authentication.", o.Login);

            if (o.OwnerCount is <= 1)
                Add("Medium", "Single owner",
                    $"Organization '{o.Login}' has {o.OwnerCount} owner{(o.OwnerCount == 1 ? "" : "s")}.", o.Login);
            else if (o.OwnerCount > 5)
                Add(o.OwnerCount > 10 ? "High" : "Medium", "Too many owners",
                    $"Organization '{o.Login}' has {o.OwnerCount} owners; each can delete the organization and all of its repositories.", o.Login);

            // ── Branch protection ────────────────────────────────────────────
            Repos(o, active, r => r.DefaultBranchProtected, "High", "Unprotected default branches",
                "have an unprotected default branch (force-pushes and deletion are possible)", Add);
            Repos(o, active.Where(r => r.DefaultBranchProtected != false).ToList(), r => r.RequiresReview, "Medium", "No required review",
                "allow merging to the default branch without an approving review", Add);
            Repos(o, active.Where(r => r.DefaultBranchProtected != false).ToList(), r => r.RequiresStatusChecks, "Info", "No required status checks",
                "do not require status checks before merging", Add);

            // ── Security features ────────────────────────────────────────────
            Repos(o, active, r => r.SecretScanning, "High", "Secret scanning off", "have secret scanning turned off", Add);
            Repos(o, active.Where(r => r.SecretScanning != false).ToList(), r => r.PushProtection, "Medium", "Push protection off",
                "have secret scanning without push protection", Add);
            Repos(o, active, r => r.DependabotAlerts, "Medium", "Dependabot alerts off", "have Dependabot alerts turned off", Add);
            Repos(o, active.Where(r => r.DependabotAlerts != false).ToList(), r => r.DependabotUpdates, "Info", "Dependabot security updates off",
                "have Dependabot alerts but no automatic security updates", Add);
            Repos(o, active, r => r.CodeScanning, "Medium", "Code scanning off", "have no code scanning results", Add);

            if (o.SecretScanningNewRepos == false || o.PushProtectionNewRepos == false ||
                o.DependabotAlertsNewRepos == false || o.DependencyGraphNewRepos == false)
            {
                var off = new List<string>();
                if (o.SecretScanningNewRepos == false) off.Add("secret scanning");
                if (o.PushProtectionNewRepos == false) off.Add("push protection");
                if (o.DependencyGraphNewRepos == false) off.Add("the dependency graph");
                if (o.DependabotAlertsNewRepos == false) off.Add("Dependabot alerts");
                Add("Info", "New repositories unprotected",
                    $"New repositories in '{o.Login}' are created without {string.Join(", ", off)}.", o.Login);
            }

            // ── Alert backlog ────────────────────────────────────────────────
            if (o.OpenSecretAlerts > 0)
                Add("High", "Open secret alerts",
                    $"Organization '{o.Login}' has {OrgInfo.AlertCountText(o.OpenSecretAlerts)} open secret scanning alert{S(o.OpenSecretAlerts.Value)} — each is a credential that may still work.", o.Login);
            if (o.OpenCriticalDependabotAlerts > 0)
                Add("Medium", "Critical Dependabot alerts",
                    $"Organization '{o.Login}' has {OrgInfo.AlertCountText(o.OpenCriticalDependabotAlerts)} open critical Dependabot alert{S(o.OpenCriticalDependabotAlerts.Value)}.", o.Login);
            if (o.OpenCriticalCodeScanningAlerts > 0)
                Add("Medium", "Critical code scanning alerts",
                    $"Organization '{o.Login}' has {OrgInfo.AlertCountText(o.OpenCriticalCodeScanningAlerts)} open critical code scanning alert{S(o.OpenCriticalCodeScanningAlerts.Value)}.", o.Login);

            // ── GitHub Actions ───────────────────────────────────────────────
            var actionsOn = !string.Equals(o.ActionsEnabledRepositories, "none", StringComparison.OrdinalIgnoreCase);
            if (actionsOn && string.Equals(o.AllowedActions, "all", StringComparison.OrdinalIgnoreCase))
                Add("Medium", "Any action allowed",
                    $"Organization '{o.Login}' lets workflows run any action from any publisher.", o.Login);
            if (actionsOn && string.Equals(o.DefaultWorkflowPermissions, "write", StringComparison.OrdinalIgnoreCase))
                Add("Medium", "Read-write workflow token",
                    $"Organization '{o.Login}' gives every workflow a read-write GITHUB_TOKEN by default.", o.Login);
            if (actionsOn && o.ActionsCanApprovePullRequests == true)
                Add("Medium", "Workflows can approve pull requests",
                    $"Organization '{o.Login}' lets GitHub Actions create and approve pull requests.", o.Login);

            // ── Member privileges ────────────────────────────────────────────
            if (o.DefaultRepositoryPermission is "admin" or "write")
                Add(o.DefaultRepositoryPermission == "admin" ? "High" : "Medium", "Base permission too broad",
                    $"Organization '{o.Login}' gives every member '{o.DefaultRepositoryPermission}' on every repository.", o.Login);
            if (o.MembersCanCreatePublicRepos == true)
                Add("Info", "Public repository creation", $"Members of '{o.Login}' can create public repositories.", o.Login);
            if (o.MembersCanForkPrivateRepos == true)
                Add("Info", "Private repository forking", $"Members of '{o.Login}' can fork private and internal repositories to their own accounts.", o.Login);
            if (o.MembersCanChangeRepoVisibility == true)
                Add("Info", "Visibility changes", $"Members of '{o.Login}' with admin access can make a private repository public.", o.Login);
            if (o.MembersCanDeleteRepos == true)
                Add("Info", "Repository deletion", $"Members of '{o.Login}' with admin access can delete or transfer repositories.", o.Login);
            if (o.MembersCanInviteOutsideCollaborators == true)
                Add("Info", "Outside collaborator invites", $"Members of '{o.Login}' can invite outside collaborators.", o.Login);

            if (!o.ViewerIsOwner)
                Add("Info", "Limited visibility",
                    $"Organization '{o.Login}' was scanned without owner rights; settings only owners can see earned half points.", o.Login);
        }

        return findings
            .OrderBy(f => SeverityOrder(f.Severity))
            .ThenBy(f => f.Scope, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>One finding per organization for a per-repository check, naming the first few repositories.</summary>
    private static void Repos(OrgInfo o, List<RepoInfo> repos, Func<RepoInfo, bool?> check, string severity, string category,
        string what, Action<string, string, string, string> add)
    {
        var failing = repos.Where(r => check(r) == false).ToList();
        if (failing.Count == 0) return;
        var known = repos.Count(r => check(r) is not null);
        var sample = string.Join(", ", failing.Take(5).Select(r => r.Name));
        var more = failing.Count > 5 ? $" (+{failing.Count - 5} more)" : "";
        add(severity, category,
            $"{failing.Count} of {known} active repositor{(known == 1 ? "y" : "ies")} in '{o.Login}' {what}: {sample}{more}.", o.Login);
    }

    public static int SeverityOrder(string severity) => severity switch { "High" => 0, "Medium" => 1, _ => 2 };

    private static string S(int n) => n == 1 ? "" : "s";
}
