using RateMyGitHubEnterprise.Models;
using RateMyGitHubEnterprise.Services.Reports;

namespace RateMyGitHubEnterprise.Services;

/// <summary>Everything the reports need that isn't in the scan result itself.</summary>
public sealed class GheReportContext
{
    public string CustomerName { get; init; } = "";
    public string EnterpriseName { get; init; } = "";
    public string ReportAuthor { get; init; } = "";
    public DateTime ScanDate { get; init; } = DateTime.Now;
    public List<string> OrganizationLines { get; init; } = new();
    public GheScanResult? Scan { get; init; }
}

/// <summary>Builds the summary and detailed-findings reports (as a ReportDoc).</summary>
public static class GheReportService
{
    private const int MaxRepoRows = 60;

    public static byte[] SummaryDocx(GheReportContext ctx) => DocxReportRenderer.Render(BuildSummary(ctx));
    public static byte[] FindingsDocx(GheReportContext ctx) => DocxReportRenderer.Render(BuildFindings(ctx));
    public static string SummaryHtml(GheReportContext ctx) => HtmlReportRenderer.Render(BuildSummary(ctx));
    public static string FindingsHtml(GheReportContext ctx) => HtmlReportRenderer.Render(BuildFindings(ctx));

    public static string FileName(GheReportContext ctx, bool findings)
    {
        var customer = string.Concat((ctx.CustomerName ?? "").Where(c => char.IsLetterOrDigit(c) || c is '-' or '_'));
        if (string.IsNullOrEmpty(customer)) customer = "GitHub";
        return $"{customer}-GitHubEnterprise-{(findings ? "Findings" : "Summary")}-{ctx.ScanDate:yyyyMMdd}.docx";
    }

    // ── Summary report ───────────────────────────────────────────────────────

    public static ReportDoc BuildSummary(GheReportContext ctx)
    {
        var scan = ctx.Scan;
        var orgs = scan?.Orgs ?? [];
        var findings = scan?.Findings ?? [];
        var active = orgs.SelectMany(o => o.ActiveRepos).ToList();

        var doc = new ReportDoc { Title = "GitHub Enterprise — Summary Report" };

        doc.H1("1. Document information");
        DocInfo(doc, ctx);

        doc.H1("2. Executive summary");
        if (scan is null)
        {
            doc.P("No scan data was available when this report was generated — run a scan to populate the sections below.");
        }
        else
        {
            var high = findings.Count(f => f.Severity == "High");
            var medium = findings.Count(f => f.Severity == "Medium");
            var info = findings.Count(f => f.Severity == "Info");
            doc.P($"The scan covered {orgs.Count} organization(s) and {scan.RepoCount} repositor{(scan.RepoCount == 1 ? "y" : "ies")} " +
                  $"({active.Count} active). It produced {findings.Count} finding(s): {high} High, {medium} Medium and {info} Info.");

            var concerns = new List<string>();
            var noSso = orgs.Count(o => o.SsoEnforced == false);
            var no2Fa = orgs.Count(o => o.TwoFactorRequired == false && !o.IsManagedUsers);
            var unprotected = active.Count(r => r.DefaultBranchProtected == false);
            var noSecret = active.Count(r => r.SecretScanning == false);
            var secrets = orgs.Sum(o => o.OpenSecretAlerts ?? 0);
            if (noSso > 0) concerns.Add($"{noSso} organization(s) without single sign-on");
            if (no2Fa > 0) concerns.Add($"{no2Fa} organization(s) that do not require two-factor authentication");
            if (unprotected > 0) concerns.Add($"{unprotected} active repositor{(unprotected == 1 ? "y" : "ies")} with an unprotected default branch");
            if (noSecret > 0) concerns.Add($"{noSecret} active repositor{(noSecret == 1 ? "y" : "ies")} without secret scanning");
            if (secrets > 0) concerns.Add($"{secrets} open secret scanning alert(s)");
            if (concerns.Count > 0) doc.P($"The most significant gaps: {string.Join("; ", concerns)}.");
        }
        doc.Note("This report is the output of a read-only scan; no setting was changed on GitHub.");

        doc.H1("3. Security rating");
        RatingSection(doc, ctx);

        doc.H1("4. Estate overview");
        doc.Table(["Metric", "Value"],
        [
            ["Organizations", Count(scan, orgs.Count)],
            ["Repositories (active)", scan is null ? "—" : $"{scan.RepoCount} ({active.Count})"],
            ["Default branches protected", Share(scan, active, r => r.DefaultBranchProtected)],
            ["Default branches requiring review", Share(scan, active, r => r.RequiresReview)],
            ["Repositories with secret scanning", Share(scan, active, r => r.SecretScanning)],
            ["Repositories with push protection", Share(scan, active, r => r.PushProtection)],
            ["Repositories with Dependabot alerts", Share(scan, active, r => r.DependabotAlerts)],
            ["Repositories with code scanning", Share(scan, active, r => r.CodeScanning)],
            ["Open secret scanning alerts", Count(scan, orgs.Sum(o => o.OpenSecretAlerts ?? 0))],
            ["Open critical Dependabot alerts", Count(scan, orgs.Sum(o => o.OpenCriticalDependabotAlerts ?? 0))],
            ["Total findings", Count(scan, findings.Count)],
        ], "No scan data available.");

        doc.H1("5. Organization settings");
        doc.Table(["Organization", "Single sign-on", "Two-factor", "Owners", "Base permission", "Actions policy"],
            orgs.OrderBy(o => o.Login, StringComparer.OrdinalIgnoreCase).Select(o => new[]
            {
                o.Login,
                o.SsoEnforced switch { true => o.SsoSource, false => "None", null => "Unknown" },
                o.IsManagedUsers ? "Identity provider" : YesNo(o.TwoFactorRequired, "Required", "Not required"),
                o.OwnerCount?.ToString() ?? "Unknown",
                o.DefaultRepositoryPermission ?? "Unknown",
                ActionsPolicy(o),
            }).ToList(),
            scan is null ? "No scan data available." : "No organizations in scope.");

        doc.H1("6. Findings summary");
        doc.Table(["Severity", "Category", "Finding", "Scope"],
            findings.Select(f => new[] { f.Severity, f.Category, f.Message, f.Scope }).ToList(),
            scan is null ? "No scan data available." : "No findings — the setup matches every check performed.",
            findings.Select(f => new string?[] { SeverityColor(f.Severity), null, null, null }).ToList());

        doc.H1("7. Recommendations");
        var recs = new List<string>();
        foreach (var r in (scan?.Ratings ?? []).OrderByDescending(r => r.Grade, StringComparer.Ordinal).ThenBy(r => r.Score))
            recs.AddRange(r.Improvements.Take(2).Select(i => $"{r.Login}: {i.Action} (+{i.PointsGained} points)"));
        if (recs.Count == 0)
            recs.Add("No immediate actions required — repeat the scan periodically to keep the current posture.");
        doc.Bullets(recs.Take(12));
        doc.Note("All recommendations are advisory. RateMyGitHubEnterprise does not change organization, repository or enterprise settings.");

        return doc;
    }

    // ── Detailed findings report ─────────────────────────────────────────────

    public static ReportDoc BuildFindings(GheReportContext ctx)
    {
        var scan = ctx.Scan;
        var doc = new ReportDoc { Title = "GitHub Enterprise — Detailed Findings" };

        doc.H1("1. Document information");
        DocInfo(doc, ctx);

        doc.H1("2. Security rating");
        RatingSection(doc, ctx);

        doc.H1("3. Detailed findings");
        if (scan is null)
            doc.P("No scan data was available when this report was generated.");
        else if (scan.Findings.Count == 0)
            doc.P("No findings — the setup matches every check performed.");
        else
            foreach (var group in scan.Findings.GroupBy(f => f.Severity).OrderBy(g => GheFindingsBuilder.SeverityOrder(g.Key)))
            {
                doc.P($"{group.Key} ({group.Count()})", bold: true, color: SeverityColor(group.Key));
                doc.Bullets(group.Select(f => $"{f.Category}: {f.Message} Fix: {f.Fix}"));
            }

        doc.H1("4. Score breakdown");
        if (scan is null || scan.Ratings.Count == 0) doc.P("No scan data available.");
        else
            foreach (var r in scan.Ratings.OrderBy(r => r.Login, StringComparer.OrdinalIgnoreCase))
            {
                doc.H2($"{r.Login} — grade {r.Grade}, {r.Score}/100");
                if (r.CapReason is not null) doc.P($"Grade capped: {r.CapReason}", color: "#C77700");
                doc.Table(["Category", "Score", "Detail"],
                    r.Categories.Select(c => new[] { c.Name, $"{c.Earned}/{c.Possible}", string.Join(" ", c.Details) }).ToList(), "");
            }

        doc.H1("5. Enterprise policies");
        if (scan?.Enterprise is not { } ent) doc.P("No enterprise was in scope.");
        else if (!ent.PoliciesReadable) doc.P($"The policies of enterprise '{ent.Slug}' could not be read with the token used for the scan.");
        else
            doc.Table(null,
            [
                ["Enterprise", ent.Name],
                ["Single sign-on", ent.OidcConfigured == true ? "OIDC (Enterprise Managed Users)" : ent.SamlConfigured == true ? "SAML" : "Not configured at enterprise level"],
                ["Two-factor policy", Setting(ent.TwoFactorRequiredSetting)],
                ["IP allow list", Setting(ent.IpAllowListSetting)],
                ["Base permission policy", Setting(ent.DefaultRepositoryPermissionSetting)],
                ["Enterprise owners", ent.AdminCount?.ToString() ?? "Unknown"],
            ], "", firstColHeader: true);

        doc.H1("6. Repositories with gaps");
        if (scan is null) doc.P("No scan data available.");
        else
            foreach (var o in scan.Orgs.OrderBy(o => o.Login, StringComparer.OrdinalIgnoreCase))
            {
                var gaps = o.ActiveRepos.Where(r => r.GapCount > 0).OrderByDescending(r => r.GapCount).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
                doc.H2($"{o.Login} — {gaps.Count} of {o.ActiveRepos.Count()} active repositories");
                doc.Table(["Repository", "Visibility", "Branch protected", "Review", "Secret scanning", "Push protection", "Dependabot", "Code scanning"],
                    gaps.Take(MaxRepoRows).Select(r => new[]
                    {
                        r.Name, r.Visibility, Mark(r.DefaultBranchProtected), Mark(r.RequiresReview), Mark(r.SecretScanning),
                        Mark(r.PushProtection), Mark(r.DependabotAlerts), Mark(r.CodeScanning),
                    }).ToList(),
                    "Every active repository passes every check.");
                if (gaps.Count > MaxRepoRows) doc.Note($"Showing the {MaxRepoRows} repositories with the most gaps; {gaps.Count - MaxRepoRows} more are listed in the app.");
            }

        return doc;
    }

    // ── Shared sections ──────────────────────────────────────────────────────

    private static void DocInfo(ReportDoc doc, GheReportContext ctx) =>
        doc.Table(null,
        [
            ["Customer", Fallback(ctx.CustomerName, "Unknown")],
            ["Prepared by", Fallback(ctx.ReportAuthor, "RateMyGitHubEnterprise")],
            ["Scan date", ctx.ScanDate.ToString("yyyy-MM-dd HH:mm")],
            ["Enterprise", Fallback(ctx.EnterpriseName, "None in scope")],
            ["Organizations in scope", ctx.OrganizationLines.Count > 0 ? string.Join("\n", ctx.OrganizationLines) : "None"],
            ["Generated by", "RateMyGitHubEnterprise — GitHub Enterprise assessment (read-only)"],
        ], "", firstColHeader: true);

    private static void RatingSection(ReportDoc doc, GheReportContext ctx)
    {
        var ratings = ctx.Scan?.Ratings ?? [];
        if (ratings.Count == 0)
        {
            doc.P(ctx.Scan is null ? "No scan data available." : "No organizations in scope — no rating produced.");
            doc.Legend();
            return;
        }

        var worst = GheRatingService.Worst(ratings)!;
        var avg = (int)Math.Round(ratings.Average(r => r.Score));
        doc.Grade(worst.Grade, worst.GradeLabel, ratings.Count == 1
            ? $"Organization '{worst.Login}' scores {worst.Score}/100." + (worst.CapReason is null ? "" : $" Grade capped: {worst.CapReason}")
            : $"Set by the weakest organization '{worst.Login}' ({worst.Score}/100). Average score {avg}/100 across {ratings.Count} organizations.");

        var rows = new List<string[]>();
        var colors = new List<string?[]>();
        foreach (var r in ratings.OrderBy(r => r.Login, StringComparer.OrdinalIgnoreCase))
        {
            rows.Add([r.Login, $"{r.Grade} — {r.GradeLabel}", $"{r.Score}/100", r.CapReason ?? r.Improvements.FirstOrDefault()?.Action ?? "No gaps identified."]);
            var c = GheRatingService.ColorForGrade(r.Grade);
            colors.Add([null, c, c, null]);
        }
        doc.Table(["Organization", "Grade", "Score", "Biggest gap"], rows, "", colors);

        doc.P("Scoring model: " + string.Join(" · ", GheRatingService.Weights.Select(w => $"{w.Name} {w.Points}")) + ". " +
              "Grade bands: A ≥ 90, B ≥ 75, C ≥ 60, D ≥ 45, E ≥ 30, F < 30. Caps: " + GheRatingService.CapsSummary);
        doc.Legend();

        var any = false;
        foreach (var r in ratings.OrderByDescending(r => r.Grade, StringComparer.Ordinal).ThenBy(r => r.Login, StringComparer.OrdinalIgnoreCase))
        {
            if (r.Improvements.Count == 0) continue;
            any = true;
            doc.P($"{r.Login} (grade {r.Grade}, {r.Score}/100)", bold: true, color: GheRatingService.ColorForGrade(r.Grade));
            doc.Bullets(r.Improvements.Select(i => $"+{i.PointsGained} pts — {i.Action}" +
                (GheRatingService.WorstGrade(i.ResultingGrade, r.Grade) != i.ResultingGrade ? $" (raises the grade to {i.ResultingGrade})" : "")));
        }
        if (!any) doc.P("No improvements required — every organization in scope earns full marks.");
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static string Fallback(string value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;
    private static string Count(GheScanResult? scan, int count) => scan is null ? "—" : count.ToString();
    private static string YesNo(bool? value, string yes, string no) => value switch { true => yes, false => no, null => "Unknown" };
    private static string Mark(bool? value) => value switch { true => "Yes", false => "NO", null => "Unknown" };
    private static string Setting(string? value) => string.IsNullOrEmpty(value) ? "Unknown" : value.Replace('_', ' ').ToLowerInvariant();

    private static string Share(GheScanResult? scan, List<RepoInfo> active, Func<RepoInfo, bool?> check)
    {
        if (scan is null) return "—";
        var known = active.Count(r => check(r) is not null);
        return known == 0 ? "Unknown" : $"{active.Count(r => check(r) == true)} of {known}";
    }

    public static string ActionsPolicy(OrgInfo o)
    {
        if (string.Equals(o.ActionsEnabledRepositories, "none", StringComparison.OrdinalIgnoreCase)) return "Actions disabled";
        var allowed = o.AllowedActions switch { "all" => "any action", "local_only" => "enterprise actions only", "selected" => "selected actions", _ => "unknown actions" };
        var token = o.DefaultWorkflowPermissions switch { "read" => "read-only token", "write" => "read-write token", _ => "unknown token" };
        return $"{allowed}, {token}";
    }

    public static string SeverityColor(string severity) => severity switch
    {
        "High" => "#D32F2F",
        "Medium" => "#F57C00",
        _ => "#1976D2"
    };
}
