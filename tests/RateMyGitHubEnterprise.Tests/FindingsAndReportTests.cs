using RateMyGitHubEnterprise.Models;
using RateMyGitHubEnterprise.Services;
using Xunit;

namespace RateMyGitHubEnterprise.Tests;

public class FindingsAndReportTests
{
    private static GheScanResult ScanOf(params OrgInfo[] orgs)
    {
        var result = new GheScanResult { Orgs = orgs.ToList(), OrgLogins = orgs.Select(o => o.Login).ToList() };
        GheRatingService.RateAll(result);
        result.Findings = GheFindingsBuilder.Build(result);
        return result;
    }

    private static GheScanResult DemoScan() =>
        DemoDataService.Scan(DemoDataService.Organizations().Select(o => o.Login).ToList());

    [Fact]
    public void PerfectOrganization_HasNoFindings() =>
        Assert.Empty(ScanOf(RatingServiceTests.Perfect()).Findings);

    [Fact]
    public void Findings_NameTheRepositories_AndCarryAFix()
    {
        var o = RatingServiceTests.Perfect(7);
        foreach (var repo in o.Repos.Take(6)) repo.DefaultBranchProtected = false;
        o.SsoEnforced = false;
        o.OpenSecretAlerts = OrgInfo.AlertCountCap;

        var findings = ScanOf(o).Findings;

        var branches = findings.Single(f => f.Category == "Unprotected default branches");
        Assert.Equal("High", branches.Severity);
        Assert.Contains("6 of 7 active repositories", branches.Message);
        Assert.Contains("repo-0, repo-1, repo-2, repo-3, repo-4 (+1 more)", branches.Message);
        Assert.Contains("ruleset", branches.Fix);

        Assert.Contains(findings, f => f is { Category: "No single sign-on", Severity: "High" });
        Assert.Contains("300+ open secret scanning alerts", findings.Single(f => f.Category == "Open secret alerts").Message);
        Assert.All(findings, f => Assert.False(string.IsNullOrWhiteSpace(f.Fix)));
        Assert.Equal(findings.OrderBy(f => GheFindingsBuilder.SeverityOrder(f.Severity)).Select(f => f.Severity), findings.Select(f => f.Severity));
    }

    [Fact]
    public void Findings_DoNotRepeatADownstreamGapForTheSameRepository()
    {
        // A repository with no secret scanning is not also reported for missing push protection.
        var o = RatingServiceTests.Perfect(2);
        o.Repos[0].SecretScanning = false;
        o.Repos[0].PushProtection = false;
        var findings = ScanOf(o).Findings;
        Assert.Contains(findings, f => f.Category == "Secret scanning off");
        Assert.DoesNotContain(findings, f => f.Category == "Push protection off");
    }

    [Fact]
    public void UnknownSettings_ProduceNoFindingsExceptLimitedVisibility()
    {
        var o = new OrgInfo { Login = "limited", ViewerIsOwner = false };
        o.Repos.Add(new RepoInfo { Name = "r" });
        Assert.Equal(["Limited visibility"], ScanOf(o).Findings.Select(f => f.Category));
    }

    [Fact]
    public void EveryFindingCategory_HasSpecificGuidance()
    {
        var categories = DemoScan().Findings.Select(f => f.Category).Distinct().ToList();
        Assert.True(categories.Count >= 15, string.Join(", ", categories));
        Assert.All(categories, c => Assert.True(GheFindingsBuilder.FixByCategory.ContainsKey(c), c));
    }

    [Fact]
    public void SampleScan_FiltersToTheSelectedOrganizations()
    {
        var scan = DemoDataService.Scan([DemoDataService.OrgPlatform, DemoDataService.OrgLegacy]);
        Assert.Equal(2, scan.Ratings.Count);
        Assert.Equal(DemoDataService.OrgLegacy, GheRatingService.Worst(scan.Ratings)!.Login);
        Assert.All(scan.Findings, f => Assert.NotEqual(DemoDataService.OrgApps, f.Scope));
    }

    private static GheReportContext Context(GheScanResult? scan) => new()
    {
        CustomerName = "Contoso (sample)", EnterpriseName = "Contoso (sample)", ReportAuthor = "tester",
        ScanDate = new DateTime(2026, 12, 11, 9, 30, 0), OrganizationLines = ["Contoso Apps (contoso-apps)"], Scan = scan,
    };

    [Fact]
    public void SummaryReport_HtmlCarriesTheGradeTheModelAndTheFindings()
    {
        var html = GheReportService.SummaryHtml(Context(DemoScan()));
        Assert.Contains("GitHub Enterprise — Summary Report", html);
        Assert.Contains("UNACCEPTABLE", html.ToUpperInvariant());
        Assert.Contains("contoso-legacy", html);
        Assert.Contains("Identity &amp; access 25", html);
        Assert.Contains("No single sign-on", html);
        Assert.Contains("read-only scan", html);
    }

    [Fact]
    public void FindingsReport_ListsBreakdownPoliciesAndRepositories()
    {
        var html = GheReportService.FindingsHtml(Context(DemoScan()));
        Assert.Contains("4. Score breakdown", html);
        Assert.Contains("contoso-data — grade C", html);
        Assert.Contains("5. Enterprise policies", html);
        Assert.Contains("vb6-billing", html);
        Assert.Contains("Fix:", html);
    }

    [Fact]
    public void Reports_EscapeNamesThatComeFromGitHub()
    {
        var o = RatingServiceTests.Perfect(1);
        o.Login = "acme";
        o.Repos[0].Name = "<script>alert(1)</script>";
        o.Repos[0].SecretScanning = false;
        var html = GheReportService.FindingsHtml(Context(ScanOf(o)));
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
    }

    [Fact]
    public void Reports_RenderWithoutAScan_AndAsWordDocuments()
    {
        Assert.Contains("No scan data", GheReportService.SummaryHtml(Context(null)));
        Assert.Contains("No scan data", GheReportService.FindingsHtml(Context(null)));

        foreach (var bytes in new[] { GheReportService.SummaryDocx(Context(DemoScan())), GheReportService.FindingsDocx(Context(DemoScan())) })
        {
            Assert.True(bytes.Length > 2000);
            Assert.Equal((byte)'P', bytes[0]);
            Assert.Equal((byte)'K', bytes[1]);
        }
    }

    [Fact]
    public void ReportFileName_IsSafe()
    {
        Assert.Equal("Contososample-GitHubEnterprise-Summary-20261211.docx", GheReportService.FileName(Context(null), findings: false));
        Assert.Equal("GitHub-GitHubEnterprise-Findings-20261211.docx",
            GheReportService.FileName(new GheReportContext { CustomerName = "../..", ScanDate = new DateTime(2026, 12, 11) }, findings: true));
    }
}
