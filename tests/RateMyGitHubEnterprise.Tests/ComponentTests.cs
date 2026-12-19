using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RateMyGitHubEnterprise.Components.Pages;
using RateMyGitHubEnterprise.Components.Shared;
using RateMyGitHubEnterprise.Services;
using RateMyGitHubEnterprise.Services.GitHub;
using System.Text.Json;
using Xunit;

namespace RateMyGitHubEnterprise.Tests;

/// <summary>Rendering tests for the UI components, driven by the sample enterprise (no GitHub).</summary>
public class ComponentTests : BunitContext
{
    /// <summary>An API that must never be called: sample mode keeps everything local.</summary>
    private sealed class ThrowingApi : IGitHubApi
    {
        private static InvalidOperationException No() => new("GitHub must not be called in sample mode");
        public Task<ApiResult> TryGetAsync(string path, CancellationToken ct = default) => throw No();
        public Task<List<JsonElement>> GetListAsync(string path, int maxItems = int.MaxValue, CancellationToken ct = default) => throw No();
        public Task<int> CountAsync(string path, CancellationToken ct = default) => throw No();
        public Task<JsonElement> GraphQlAsync(string query, object? variables = null, CancellationToken ct = default) => throw No();
    }

    private sealed class NoToken : IGitHubTokenProvider
    {
        public Task<string> GetTokenAsync(CancellationToken ct = default) => throw new InvalidOperationException("No token in tests");
        public void Reset() { }
    }

    private GheFlowService Flows { get; }

    public ComponentTests()
    {
        var options = new GitHubOptions();
        Services.AddSingleton(options);
        Services.AddSingleton<IGitHubTokenProvider, NoToken>();
        Services.AddSingleton(new GitHubDiscoveryService(new ThrowingApi(), options, NullLogger<GitHubDiscoveryService>.Instance));
        Services.AddScoped<SessionState>();
        Services.AddScoped<GheFlowService>();
        JSInterop.Mode = JSRuntimeMode.Loose;

        Flows = Services.GetRequiredService<GheFlowService>();
        Flows.EnterDemoMode();
    }

    private async Task ScanAllAsync()
    {
        foreach (var o in Flows.Organizations) Flows.State.SelectedOrgLogins.Add(o.Login);
        await Flows.ScanAsync();
    }

    [Fact]
    public void GradeBadge_RendersLetterAndColour()
    {
        var cut = Render<GradeBadge>(p => p.Add(x => x.Grade, "B").Add(x => x.Large, true));
        var span = cut.Find("span.grade-badge");
        Assert.Equal("B", span.TextContent);
        Assert.Contains("lg", span.ClassName);
        Assert.Contains("#7CB342", span.GetAttribute("style"));
        Assert.Contains("Good", span.GetAttribute("title"));
    }

    [Fact]
    public void Home_ShowsTheSevenWeightsAndTheLegend()
    {
        var cut = Render<Home>();
        Assert.Equal(7, cut.FindAll(".weight").Count);
        Assert.Equal(100, cut.FindAll(".weight-pts").Sum(e => int.Parse(e.TextContent)));
        Assert.Equal(6, cut.FindAll(".legend-row").Count);
        Assert.Contains("Try with sample data", cut.Markup);
    }

    [Fact]
    public void ScoringPage_ExplainsEveryCategoryAndCap()
    {
        var cut = Render<ScoringPage>();
        Assert.Equal(7, cut.FindAll(".score-cat").Count);
        foreach (var (_, name, _) in GheRatingService.Weights) Assert.Contains(name.Replace("&", "&amp;"), cut.Markup);
        // The points listed per check must add up to the category total.
        foreach (var card in cut.FindAll(".score-cat"))
        {
            var total = int.Parse(card.QuerySelector(".weight-pts")!.TextContent.Replace("POINTS", ""));
            Assert.Equal(total, card.QuerySelectorAll("tbody td.num").Sum(td => int.Parse(td.TextContent)));
        }
    }

    [Fact]
    public void ScopeStep_ListsTheSampleOrganizations_AndScanIsDisabledUntilOneIsPicked()
    {
        var cut = Render<ScopeStep>();
        cut.WaitForAssertion(() => Assert.Equal(6, cut.FindAll(".sub-row").Count));
        Assert.True(cut.Find("button.btn-lg").HasAttribute("disabled"));

        cut.Find(".sub-list-tools button.link").Click();
        cut.WaitForAssertion(() => Assert.Contains("Scan 6 organizations", cut.Find("button.btn-lg").TextContent));
        Assert.False(cut.Find("button.btn-lg").HasAttribute("disabled"));
    }

    [Fact]
    public async Task GradesStep_OpensTheWeakestOrganization_WithItsCapAndFixes()
    {
        await ScanAllAsync();
        var cut = Render<GradesStep>();

        Assert.Equal("F", cut.Find(".overall .grade-badge").TextContent);
        Assert.Equal(6, cut.FindAll("article.rating").Count);
        Assert.Equal(["F", "E", "D", "C", "B", "A"], cut.FindAll("article.rating .rating-row .grade-badge").Select(b => b.TextContent));

        var open = cut.Find("article.rating.open");
        Assert.Contains("contoso-legacy", open.TextContent);
        // contoso-data earns a B on points but is held at C by its unprotected branches.
        Assert.Contains("Grade capped: Only 4 of 10 default branches are protected.", cut.Markup);
        Assert.Equal(7, open.QuerySelectorAll("table.cats tr").Length);
        Assert.NotEmpty(open.QuerySelectorAll("ol.improvements li"));

        Assert.Contains("Enterprise policies", cut.Markup);
        cut.Find(".findings li button.link").Click();
        Assert.NotEmpty(cut.FindAll(".findings .fix"));
    }

    [Fact]
    public async Task ReposStep_ShowsGapsFirst_AndFilters()
    {
        await ScanAllAsync();
        var cut = Render<ReposStep>();

        Assert.Equal(6, cut.FindAll(".stat").Count);
        var rows = cut.FindAll("tr.repo-row");
        Assert.NotEmpty(rows);
        // contoso-platform passes everything, so none of its repositories are listed while "only gaps" is on.
        Assert.DoesNotContain("contoso-platform", cut.Find("tbody").TextContent);
        Assert.DoesNotContain("archived", cut.Find("tbody").TextContent);

        cut.Find("input[type=search]").Input("vb6");
        Assert.Contains("vb6-billing", Assert.Single(cut.FindAll("tr.repo-row")).TextContent);
    }

    [Fact]
    public async Task ReportModal_PreviewsBothReports()
    {
        await ScanAllAsync();
        var cut = Render<ReportModal>();
        await cut.InvokeAsync(() => cut.Instance.Open(false));
        Assert.Contains("Summary Report", cut.Find(".report-preview").InnerHtml);

        cut.FindAll(".report-tabs .tab")[1].Click();
        Assert.Contains("Detailed Findings", cut.Find(".report-preview").InnerHtml);
    }

    [Fact]
    public void StepBar_LocksLaterStepsUntilThereIsAScan()
    {
        var cut = Render<StepBar>(p => p.Add(x => x.Current, "scope").Add(x => x.HasScan, false));
        Assert.Equal(2, cut.FindAll(".step.locked").Count);

        cut = Render<StepBar>(p => p.Add(x => x.Current, "grades").Add(x => x.HasScan, true));
        Assert.Empty(cut.FindAll(".step.locked"));
        Assert.Equal("/organizations/repositories", cut.Find(".step.ready a").GetAttribute("href"));
    }
}
