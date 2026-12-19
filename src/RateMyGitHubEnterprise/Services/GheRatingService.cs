using RateMyGitHubEnterprise.Models;

namespace RateMyGitHubEnterprise.Services;

/// <summary>
/// Pure, deterministic A-F rating calculator for one organization's GitHub Enterprise setup.
/// The weights put first what an attacker reaches first: who can sign in, what stops bad code reaching
/// the default branch, then secrets, dependencies and code scanning, the CI/CD pipeline, member privileges
/// and finally whether the alerts those tools raise are being dealt with.
///
/// 100 points across seven categories, mapped to grades
/// (A >= 90, B >= 75, C >= 60, D >= 45, E >= 30, F below), with hard caps:
/// neither SSO nor required 2FA = max D; no SSO = max B; no protected default branch = max D,
/// fewer than half protected = max C; secret scanning on no repository = max C;
/// base permission admin = max D, write = max B; unrestricted actions with a read-write token = max B.
///
/// A setting the token cannot read earns half its points and is never capped, so a low-privilege
/// scan cannot produce a better or a much worse grade than the truth.
/// </summary>
public static class GheRatingService
{
    // Category weights (sum = 100).
    public const int IdentityPts   = 25; // SSO 10 + 2FA 9 + owners 6
    public const int BranchPts     = 20; // protected 8 + review 8 + status checks 4
    public const int SecretPts     = 15; // secret scanning 7 + push protection 5 + new-repo defaults 3
    public const int SupplyPts     = 15; // Dependabot alerts 5 + security updates 3 + code scanning 5 + new-repo defaults 2
    public const int ActionsPts    = 10; // allowed actions 4 + read-only token 4 + no PR approval 2
    public const int GovernancePts = 10; // base permission 3 + public repos 2 + private forks 2 + visibility 1 + deletion 1 + outside collaborators 1
    public const int BacklogPts    = 5;  // secrets 2 + critical Dependabot 2 + critical code scanning 1

    public const string IdentityCategory   = "Identity & access";
    public const string BranchCategory     = "Branch protection & review";
    public const string SecretCategory     = "Secret protection";
    public const string SupplyCategory     = "Dependencies & code scanning";
    public const string ActionsCategory    = "GitHub Actions hardening";
    public const string GovernanceCategory = "Member privileges";
    public const string BacklogCategory    = "Alert backlog";

    /// <summary>The model as shown on the home page, the scoring page and in the reports.</summary>
    public static readonly (int Points, string Name, string Summary)[] Weights =
    [
        (IdentityPts, IdentityCategory, "SSO enforced 10 · two-factor required 9 · 2 to 5 owners 6"),
        (BranchPts, BranchCategory, "Default branch protected 8 · approving review 8 · status checks 4"),
        (SecretPts, SecretCategory, "Secret scanning 7 · push protection 5 · on for new repositories 3"),
        (SupplyPts, SupplyCategory, "Dependabot alerts 5 · security updates 3 · code scanning 5 · new-repository defaults 2"),
        (ActionsPts, ActionsCategory, "Allowed actions restricted 4 · read-only GITHUB_TOKEN 4 · workflows cannot approve pull requests 2"),
        (GovernancePts, GovernanceCategory, "Base permission 3 · public repositories 2 · private forks 2 · visibility 1 · deletion 1 · outside collaborators 1"),
        (BacklogPts, BacklogCategory, "No open secret alerts 2 · no critical Dependabot alerts 2 · no critical code scanning alerts 1"),
    ];

    public const string CapsSummary =
        "neither SSO nor required two-factor → at most D · no SSO → at most B · no protected default branch → at most D · " +
        "fewer than half protected → at most C · secret scanning on no repository → at most C · " +
        "base permission admin → at most D, write → at most B · any action allowed with a read-write token → at most B.";

    /// <summary>Computes and stores one rating per organization on the scan result.</summary>
    public static void RateAll(GheScanResult result) =>
        result.Ratings = result.Orgs.Select(Rate).ToList();

    /// <summary>Grade letter for a raw 0-100 score, before caps.</summary>
    public static string GradeForScore(int score) => score switch
    {
        >= 90 => "A",
        >= 75 => "B",
        >= 60 => "C",
        >= 45 => "D",
        >= 30 => "E",
        _ => "F"
    };

    public static string BandForGrade(string grade) => grade switch
    {
        "A" => "90–100", "B" => "75–89", "C" => "60–74", "D" => "45–59", "E" => "30–44", _ => "0–29"
    };

    public static string LabelForGrade(string grade) => grade switch
    {
        "A" => "Excellent",
        "B" => "Good",
        "C" => "Average",
        "D" => "Below Average",
        "E" => "Poor",
        _ => "Unacceptable"
    };

    /// <summary>Traffic-light colour for a grade (hex, with leading '#'). Green to dark red.</summary>
    public static string ColorForGrade(string grade) => grade switch
    {
        "A" => "#388E3C",
        "B" => "#7CB342",
        "C" => "#FBC02D",
        "D" => "#F57C00",
        "E" => "#E64A19",
        _ => "#C62828"
    };

    /// <summary>The A-F legend shown in the app and in the reports.</summary>
    public static readonly (string Grade, string Label, string Description)[] Legend =
    [
        ("A", "EXCELLENT", "Outstanding — exceeds expectations"),
        ("B", "GOOD", "Above average — meets most expectations"),
        ("C", "AVERAGE", "Satisfactory — meets basic expectations"),
        ("D", "BELOW AVERAGE", "Below expectations — needs improvement"),
        ("E", "POOR", "Far below expectations — significant improvement needed"),
        ("F", "UNACCEPTABLE", "Unacceptable — does not meet minimum requirements"),
    ];

    /// <summary>The worse (further down the alphabet) of two grades.</summary>
    public static string WorstGrade(string a, string b) =>
        string.CompareOrdinal(a, b) >= 0 ? a : b;

    /// <summary>Overall grade for a set of ratings: the weakest organization sets the grade.</summary>
    public static OrgRating? Worst(IEnumerable<OrgRating> ratings) =>
        ratings.OrderByDescending(r => r.Grade, StringComparer.Ordinal).ThenBy(r => r.Score).FirstOrDefault();

    // ── The engine ───────────────────────────────────────────────────────────

    public static OrgRating Rate(OrgInfo o)
    {
        var rating = new OrgRating { Login = o.Login, Name = o.DisplayName };

        // Caps collected as (key, max grade, reason); an improvement may lift caps by key.
        var caps = new List<(string Key, string MaxGrade, string Reason)>();
        var improvements = new List<(Improvement Item, string[] LiftsCapKeys)>();

        void Improve(string action, int points, params string[] liftsCapKeys)
        {
            if (points > 0)
                improvements.Add((new Improvement { Action = action, PointsGained = points }, liftsCapKeys));
        }

        var active = o.ActiveRepos.ToList();

        // ── 1. Identity & access (25) ────────────────────────────────────────
        // Everything else assumes the person signing in is who they claim to be, so this weighs most.
        var identity = new RatingCategory { Name = IdentityCategory, Possible = IdentityPts };
        switch (o.SsoEnforced)
        {
            case true:
                identity.Earned += 10;
                identity.Details.Add($"Single sign-on is in place ({(string.IsNullOrEmpty(o.SsoSource) ? "SAML" : o.SsoSource)}).");
                break;
            case null:
                identity.Earned += 5;
                identity.Details.Add("Single sign-on could not be read — half points awarded.");
                break;
            case false:
                identity.Details.Add("No single sign-on: access is not tied to the company identity provider.");
                caps.Add(("nosso", "B", "Single sign-on is not configured — leavers keep access until someone removes them by hand."));
                Improve($"Enforce SAML single sign-on for '{o.Login}' so access follows the identity provider.", 10, "nosso", "noidentity");
                break;
        }

        if (o.IsManagedUsers)
        {
            identity.Earned += 9;
            identity.Details.Add("Managed users: sign-in and multi-factor are handled by the identity provider.");
        }
        else switch (o.TwoFactorRequired)
        {
            case true:
                identity.Earned += 9;
                identity.Details.Add("Two-factor authentication is required for every member.");
                break;
            case null:
                identity.Earned += 4;
                identity.Details.Add("The two-factor requirement could not be read — half points awarded.");
                break;
            case false:
                identity.Details.Add("Two-factor authentication is not required.");
                Improve($"Require two-factor authentication for every member of '{o.Login}'.", 9, "noidentity");
                break;
        }

        if (o.SsoEnforced == false && o.TwoFactorRequired == false && !o.IsManagedUsers)
            caps.Add(("noidentity", "D", "Neither single sign-on nor two-factor authentication is required — a password alone opens the organization."));

        switch (o.OwnerCount)
        {
            case null:
                identity.Earned += 3;
                identity.Details.Add("Owners could not be listed — half points awarded.");
                break;
            case >= 2 and <= 5:
                identity.Earned += 6;
                identity.Details.Add($"{o.OwnerCount} owners.");
                break;
            case <= 1:
                identity.Earned += 2;
                identity.Details.Add($"{o.OwnerCount} owner: one lost account locks everyone out.");
                Improve($"Add a second owner to '{o.Login}' so one lost account cannot lock the organization.", 4);
                break;
            case <= 10:
                identity.Earned += 3;
                identity.Details.Add($"{o.OwnerCount} owners: every one of them can delete the organization.");
                Improve($"Reduce the {o.OwnerCount} owners of '{o.Login}' to five or fewer; use security manager and custom roles for the rest.", 3);
                break;
            default:
                identity.Details.Add($"{o.OwnerCount} owners: far too many accounts hold full control.");
                Improve($"Reduce the {o.OwnerCount} owners of '{o.Login}' to five or fewer; use security manager and custom roles for the rest.", 6);
                break;
        }
        rating.Categories.Add(identity);

        // ── 2. Branch protection & review (20) ───────────────────────────────
        var branch = new RatingCategory { Name = BranchCategory, Possible = BranchPts };
        var prot = Coverage(active, r => r.DefaultBranchProtected, 8);
        var review = Coverage(active, r => r.RequiresReview, 8);
        var checks = Coverage(active, r => r.RequiresStatusChecks, 4);
        branch.Earned = prot.Earned + review.Earned + checks.Earned;
        if (active.Count == 0)
        {
            branch.Details.Add("No active repositories — nothing to protect.");
        }
        else if (prot.Known == 0)
        {
            branch.Details.Add("Branch rules could not be read on any repository — half points awarded.");
        }
        else
        {
            branch.Details.Add($"{prot.Have} of {prot.Known} default branches are protected, {review.Have} require an approving review, {checks.Have} require status checks.");
            if (prot.Have == 0)
                caps.Add(("nobranch", "D", "No default branch is protected — anyone with write access can force-push or delete history."));
            else if (prot.Have * 2 < prot.Known)
                caps.Add(("nobranch", "C", $"Only {prot.Have} of {prot.Known} default branches are protected."));

            if (prot.Have < prot.Known)
                Improve($"Protect the default branch of the {prot.Known - prot.Have} unprotected repositor{Y(prot.Known - prot.Have)} with an organization ruleset (block force-pushes and deletion).",
                    8 - prot.Earned, "nobranch");
            if (review.Have < review.Known)
                Improve($"Require a pull request with at least one approval on {review.Known - review.Have} more default branch{Es(review.Known - review.Have)}.",
                    8 - review.Earned);
            if (checks.Have < checks.Known)
                Improve($"Require status checks to pass before merging on {checks.Known - checks.Have} more default branch{Es(checks.Known - checks.Have)}.",
                    4 - checks.Earned);
        }
        rating.Categories.Add(branch);

        // ── 3. Secret protection (15) ────────────────────────────────────────
        var secret = new RatingCategory { Name = SecretCategory, Possible = SecretPts };
        var scanning = Coverage(active, r => r.SecretScanning, 7);
        var push = Coverage(active, r => r.PushProtection, 5);
        secret.Earned = scanning.Earned + push.Earned;
        if (active.Count == 0)
        {
            secret.Details.Add("No active repositories to scan.");
        }
        else if (scanning.Known == 0)
        {
            secret.Details.Add("Secret scanning settings could not be read — half points awarded.");
        }
        else
        {
            secret.Details.Add($"Secret scanning is on for {scanning.Have} of {scanning.Known} repositories, push protection for {push.Have}.");
            if (scanning.Have == 0)
                caps.Add(("nosecret", "C", "Secret scanning is not enabled on any repository — leaked credentials go unnoticed."));
            if (scanning.Have < scanning.Known)
                Improve($"Enable secret scanning on the {scanning.Known - scanning.Have} repositor{Y(scanning.Known - scanning.Have)} without it.", 7 - scanning.Earned, "nosecret");
            if (push.Have < push.Known)
                Improve($"Enable push protection on {push.Known - push.Have} more repositor{Y(push.Known - push.Have)} so secrets are stopped before they are committed.", 5 - push.Earned);
        }

        var secretDefault = Tri(o.SecretScanningNewRepos, 2);
        var pushDefault = o.PushProtectionNewRepos == false ? 0 : 1;
        secret.Earned += secretDefault + pushDefault;
        secret.Details.Add((o.SecretScanningNewRepos, o.PushProtectionNewRepos) switch
        {
            (true, true) => "New repositories get secret scanning and push protection automatically.",
            (null, null) => "Defaults for new repositories could not be read.",
            _ => $"New repositories: secret scanning {OnOff(o.SecretScanningNewRepos)}, push protection {OnOff(o.PushProtectionNewRepos)}."
        });
        if (o.SecretScanningNewRepos == false || o.PushProtectionNewRepos == false)
            Improve("Turn on secret scanning and push protection by default for new repositories.", 3 - secretDefault - pushDefault);
        rating.Categories.Add(secret);

        // ── 4. Dependencies & code scanning (15) ─────────────────────────────
        var supply = new RatingCategory { Name = SupplyCategory, Possible = SupplyPts };
        var depAlerts = Coverage(active, r => r.DependabotAlerts, 5);
        var depUpdates = Coverage(active, r => r.DependabotUpdates, 3);
        var codeScan = Coverage(active, r => r.CodeScanning, 5);
        supply.Earned = depAlerts.Earned + depUpdates.Earned + codeScan.Earned;
        if (active.Count == 0)
        {
            supply.Details.Add("No active repositories to assess.");
        }
        else
        {
            supply.Details.Add(depAlerts.Known == 0
                ? "Dependabot alert settings could not be read — half points awarded."
                : $"Dependabot alerts are on for {depAlerts.Have} of {depAlerts.Known} repositories, security updates for {depUpdates.Have} of {depUpdates.Known}.");
            supply.Details.Add(codeScan.Known == 0
                ? "Code scanning could not be read — half points awarded."
                : $"Code scanning has results for {codeScan.Have} of {codeScan.Known} repositories.");
            if (depAlerts.Known > 0 && depAlerts.Have < depAlerts.Known)
                Improve($"Enable Dependabot alerts on the {depAlerts.Known - depAlerts.Have} repositor{Y(depAlerts.Known - depAlerts.Have)} without them.", 5 - depAlerts.Earned);
            if (codeScan.Known > 0 && codeScan.Have < codeScan.Known)
                Improve($"Enable code scanning (CodeQL default setup) on {codeScan.Known - codeScan.Have} more repositor{Y(codeScan.Known - codeScan.Have)}.", 5 - codeScan.Earned);
            if (depUpdates.Known > 0 && depUpdates.Have < depUpdates.Known)
                Improve($"Enable Dependabot security updates on {depUpdates.Known - depUpdates.Have} more repositor{Y(depUpdates.Known - depUpdates.Have)} so fixes arrive as pull requests.", 3 - depUpdates.Earned);
        }
        var depDefault = (o.DependabotAlertsNewRepos == false ? 0 : 1) + (o.DependencyGraphNewRepos == false ? 0 : 1);
        supply.Earned += depDefault;
        if (depDefault < 2)
        {
            supply.Details.Add($"New repositories: dependency graph {OnOff(o.DependencyGraphNewRepos)}, Dependabot alerts {OnOff(o.DependabotAlertsNewRepos)}.");
            Improve("Turn on the dependency graph and Dependabot alerts by default for new repositories.", 2 - depDefault);
        }
        rating.Categories.Add(supply);

        // ── 5. GitHub Actions hardening (10) ─────────────────────────────────
        var actions = new RatingCategory { Name = ActionsCategory, Possible = ActionsPts };
        if (string.Equals(o.ActionsEnabledRepositories, "none", StringComparison.OrdinalIgnoreCase))
        {
            actions.Earned = ActionsPts;
            actions.Details.Add("GitHub Actions is disabled for the organization.");
        }
        else
        {
            switch (o.AllowedActions?.ToLowerInvariant())
            {
                case null:
                    actions.Earned += 2;
                    actions.Details.Add("The allowed-actions policy could not be read — half points awarded.");
                    break;
                case "all":
                    actions.Details.Add("Any action from any publisher may run.");
                    Improve("Restrict GitHub Actions to actions from your enterprise, GitHub and an allow-list of verified publishers.", 4, "actions");
                    break;
                default:
                    actions.Earned += 4;
                    actions.Details.Add(o.AllowedActions!.Equals("local_only", StringComparison.OrdinalIgnoreCase)
                        ? "Only actions from the enterprise's own repositories may run."
                        : "Only selected actions may run.");
                    break;
            }

            switch (o.DefaultWorkflowPermissions?.ToLowerInvariant())
            {
                case null:
                    actions.Earned += 2;
                    actions.Details.Add("The default GITHUB_TOKEN permission could not be read — half points awarded.");
                    break;
                case "read":
                    actions.Earned += 4;
                    actions.Details.Add("GITHUB_TOKEN is read-only by default.");
                    break;
                default:
                    actions.Details.Add("GITHUB_TOKEN is read-write by default.");
                    Improve("Set the default GITHUB_TOKEN permission to read-only; let workflows ask for more with a permissions block.", 4, "actions");
                    break;
            }

            switch (o.ActionsCanApprovePullRequests)
            {
                case false:
                    actions.Earned += 2;
                    actions.Details.Add("Workflows cannot approve pull requests.");
                    break;
                case null:
                    actions.Earned += 1;
                    break;
                case true:
                    actions.Details.Add("Workflows can create and approve pull requests.");
                    Improve("Stop GitHub Actions from creating and approving pull requests, so a workflow cannot satisfy a required review.", 2);
                    break;
            }

            if (string.Equals(o.AllowedActions, "all", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(o.DefaultWorkflowPermissions, "write", StringComparison.OrdinalIgnoreCase))
                caps.Add(("actions", "B", "Any third-party action may run with a read-write token — one compromised action can change every repository."));
        }
        rating.Categories.Add(actions);

        // ── 6. Member privileges (10) ────────────────────────────────────────
        var governance = new RatingCategory { Name = GovernanceCategory, Possible = GovernancePts };
        switch (o.DefaultRepositoryPermission?.ToLowerInvariant())
        {
            case null:
                governance.Earned += 1;
                governance.Details.Add("The base permission could not be read.");
                break;
            case "none" or "read":
                governance.Earned += 3;
                governance.Details.Add($"Base permission is '{o.DefaultRepositoryPermission}'.");
                break;
            case "admin":
                governance.Details.Add("Base permission is 'admin': every member administers every repository.");
                caps.Add(("baseperm", "D", "The base permission is 'admin' — every member can change settings on, and delete, every repository."));
                Improve($"Lower the base permission of '{o.Login}' from admin to read (or none) and grant access through teams.", 3, "baseperm");
                break;
            default:
                governance.Details.Add($"Base permission is '{o.DefaultRepositoryPermission}': every member can push to every repository.");
                caps.Add(("baseperm", "B", "The base permission is 'write' — every member can push to every repository."));
                Improve($"Lower the base permission of '{o.Login}' from write to read (or none) and grant access through teams.", 3, "baseperm");
                break;
        }

        governance.Earned += Tri(Not(o.MembersCanCreatePublicRepos), 2);
        if (o.MembersCanCreatePublicRepos == true)
            Improve("Stop members creating public repositories; publishing code should be a deliberate, reviewed step.", 2);

        governance.Earned += Tri(Not(o.MembersCanForkPrivateRepos), 2);
        if (o.MembersCanForkPrivateRepos == true)
            Improve("Disable forking of private and internal repositories so code does not leave to personal accounts.", 2);

        var loose = new List<string>();
        if (o.MembersCanCreatePublicRepos == true) loose.Add("create public repositories");
        if (o.MembersCanForkPrivateRepos == true) loose.Add("fork private repositories");

        if (o.MembersCanChangeRepoVisibility != true) governance.Earned += 1;
        else { loose.Add("change repository visibility"); Improve("Restrict changing repository visibility to organization owners.", 1); }

        if (o.MembersCanDeleteRepos != true) governance.Earned += 1;
        else { loose.Add("delete or transfer repositories"); Improve("Restrict deleting and transferring repositories to organization owners.", 1); }

        if (o.MembersCanInviteOutsideCollaborators != true) governance.Earned += 1;
        else { loose.Add("invite outside collaborators"); Improve("Let only organization owners invite outside collaborators.", 1); }

        governance.Details.Add(loose.Count == 0
            ? "Members cannot publish, fork out, delete or re-share repositories on their own."
            : $"Members can {string.Join(", ", loose)}.");
        rating.Categories.Add(governance);

        // ── 7. Alert backlog (5) ─────────────────────────────────────────────
        // Turning the scanners on earns points above; this checks somebody is acting on what they find.
        var backlog = new RatingCategory { Name = BacklogCategory, Possible = BacklogPts };
        var secretPts = o.OpenSecretAlerts switch { null => 1, 0 => 2, <= 5 => 1, _ => 0 };
        backlog.Earned += secretPts;
        if (o.OpenSecretAlerts > 0)
            Improve($"Resolve the {OrgInfo.AlertCountText(o.OpenSecretAlerts)} open secret scanning alert{S(o.OpenSecretAlerts.Value)}: revoke and rotate each exposed credential.", 2 - secretPts);

        var depPts = o.OpenCriticalDependabotAlerts switch { null => 1, 0 => 2, <= 10 => 1, _ => 0 };
        backlog.Earned += depPts;
        if (o.OpenCriticalDependabotAlerts > 0)
            Improve($"Fix the {OrgInfo.AlertCountText(o.OpenCriticalDependabotAlerts)} open critical Dependabot alert{S(o.OpenCriticalDependabotAlerts.Value)}.", 2 - depPts);

        var codePts = o.OpenCriticalCodeScanningAlerts > 0 ? 0 : 1;
        backlog.Earned += codePts;
        if (o.OpenCriticalCodeScanningAlerts > 0)
            Improve($"Fix the {OrgInfo.AlertCountText(o.OpenCriticalCodeScanningAlerts)} open critical code scanning alert{S(o.OpenCriticalCodeScanningAlerts.Value)}.", 1);

        backlog.Details.Add(o.OpenSecretAlerts is null && o.OpenCriticalDependabotAlerts is null && o.OpenCriticalCodeScanningAlerts is null
            ? "Alert counts could not be read — about half points awarded."
            : $"Open alerts: {OrgInfo.AlertCountText(o.OpenSecretAlerts)} secret, {OrgInfo.AlertCountText(o.OpenCriticalDependabotAlerts)} critical Dependabot, {OrgInfo.AlertCountText(o.OpenCriticalCodeScanningAlerts)} critical code scanning.");
        rating.Categories.Add(backlog);

        // ── Score, caps and grade ────────────────────────────────────────────
        rating.Score = rating.Categories.Sum(c => c.Earned);

        var scoreGrade = GradeForScore(rating.Score);
        var finalGrade = caps.Aggregate(scoreGrade, (g, cap) => WorstGrade(g, cap.MaxGrade));

        rating.Grade = finalGrade;
        rating.GradeLabel = LabelForGrade(finalGrade);
        rating.CapReason = finalGrade != scoreGrade
            ? caps.Where(c => c.MaxGrade == finalGrade).Select(c => c.Reason).FirstOrDefault()
            : null;

        // ── Resulting grade per improvement (score + points, minus any lifted cap) ──
        foreach (var (item, liftsCapKeys) in improvements)
        {
            var newScore = Math.Min(100, rating.Score + item.PointsGained);
            var remainingCaps = caps.Where(c => !liftsCapKeys.Contains(c.Key));
            // Fixing only one half of the "any action + read-write token" pair already lifts that cap,
            // and enabling two-factor leaves the no-SSO cap in place: both fall out of the key lists.
            item.ResultingGrade = remainingCaps.Aggregate(GradeForScore(newScore), (g, cap) => WorstGrade(g, cap.MaxGrade));
        }
        rating.Improvements = improvements
            .Select(i => i.Item)
            .OrderByDescending(i => i.PointsGained)
            .ToList();

        return rating;
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Points for a per-repository check, pro-rated over the repositories where the answer is known.
    /// No repositories at all earns full points (nothing at risk); nothing readable earns half.
    /// </summary>
    internal static (int Earned, int Have, int Known) Coverage(List<RepoInfo> active, Func<RepoInfo, bool?> check, int points)
    {
        if (active.Count == 0) return (points, 0, 0);
        var known = active.Count(r => check(r) is not null);
        if (known == 0) return (points / 2, 0, 0);
        var have = active.Count(r => check(r) == true);
        var earned = (int)Math.Round(points * (double)have / known);
        if (have > 0 && have < known) earned = Math.Clamp(earned, 1, points - 1);
        return (earned, have, known);
    }

    /// <summary>Full points when true, half (rounded down) when unknown, none when false.</summary>
    private static int Tri(bool? value, int points) => value switch { true => points, null => points / 2, false => 0 };

    private static bool? Not(bool? value) => value is null ? null : !value;
    private static string OnOff(bool? value) => value switch { true => "on", false => "off", null => "unknown" };
    private static string Y(int n) => n == 1 ? "y" : "ies";
    private static string Es(int n) => n == 1 ? "" : "es";
    private static string S(int n) => n == 1 ? "" : "s";
}
