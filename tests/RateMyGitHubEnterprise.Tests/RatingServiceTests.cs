using RateMyGitHubEnterprise.Models;
using RateMyGitHubEnterprise.Services;
using Xunit;

namespace RateMyGitHubEnterprise.Tests;

public class RatingServiceTests
{
    /// <summary>An organization that passes every check, with <paramref name="repos"/> fully protected repositories.</summary>
    internal static OrgInfo Perfect(int repos = 4)
    {
        var o = new OrgInfo
        {
            Login = "acme", Name = "Acme", ViewerIsOwner = true,
            SsoEnforced = true, SsoSource = "organization SAML", TwoFactorRequired = true,
            OwnerCount = 3, Owners = ["a", "b", "c"],
            DefaultRepositoryPermission = "read",
            MembersCanCreatePublicRepos = false, MembersCanForkPrivateRepos = false, MembersCanChangeRepoVisibility = false,
            MembersCanDeleteRepos = false, MembersCanInviteOutsideCollaborators = false,
            SecretScanningNewRepos = true, PushProtectionNewRepos = true, DependabotAlertsNewRepos = true, DependencyGraphNewRepos = true,
            ActionsEnabledRepositories = "all", AllowedActions = "selected", DefaultWorkflowPermissions = "read", ActionsCanApprovePullRequests = false,
            OpenSecretAlerts = 0, OpenCriticalDependabotAlerts = 0, OpenCriticalCodeScanningAlerts = 0,
        };
        for (var i = 0; i < repos; i++) o.Repos.Add(GoodRepo($"repo-{i}"));
        return o;
    }

    internal static RepoInfo GoodRepo(string name) => new()
    {
        Name = name, Visibility = "private", DefaultBranch = "main",
        DefaultBranchProtected = true, RequiresReview = true, RequiredApprovals = 1, RequiresStatusChecks = true,
        SecretScanning = true, PushProtection = true, DependabotAlerts = true, DependabotUpdates = true, CodeScanning = true,
    };

    private static RatingCategory Cat(OrgRating r, string name) => r.Categories.Single(c => c.Name == name);

    [Fact]
    public void Weights_SumToOneHundred()
    {
        Assert.Equal(100, GheRatingService.Weights.Sum(w => w.Points));
        Assert.Equal(100, GheRatingService.IdentityPts + GheRatingService.BranchPts + GheRatingService.SecretPts + GheRatingService.SupplyPts +
                          GheRatingService.ActionsPts + GheRatingService.GovernancePts + GheRatingService.BacklogPts);
    }

    [Fact]
    public void PerfectOrganization_ScoresOneHundredWithNothingToImprove()
    {
        var r = GheRatingService.Rate(Perfect());
        Assert.Equal(100, r.Score);
        Assert.Equal("A", r.Grade);
        Assert.Null(r.CapReason);
        Assert.Empty(r.Improvements);
        Assert.All(r.Categories, c => Assert.Equal(c.Possible, c.Earned));
    }

    [Theory]
    [InlineData(100, "A")] [InlineData(90, "A")] [InlineData(89, "B")] [InlineData(75, "B")] [InlineData(74, "C")]
    [InlineData(60, "C")] [InlineData(59, "D")] [InlineData(45, "D")] [InlineData(44, "E")] [InlineData(30, "E")] [InlineData(29, "F")] [InlineData(0, "F")]
    public void GradeBands(int score, string grade) => Assert.Equal(grade, GheRatingService.GradeForScore(score));

    [Fact]
    public void NoSsoAndNoTwoFactor_CapsAtD_AndEachFixLiftsTheRightCap()
    {
        var o = Perfect();
        o.SsoEnforced = false;
        o.TwoFactorRequired = false;
        var r = GheRatingService.Rate(o);

        Assert.Equal(81, r.Score);
        Assert.Equal("D", r.Grade);
        Assert.Contains("password", r.CapReason);

        // Single sign-on lifts both caps; two-factor alone still leaves the no-SSO cap (B).
        var sso = r.Improvements.Single(i => i.Action.Contains("single sign-on"));
        var twoFactor = r.Improvements.Single(i => i.Action.Contains("two-factor"));
        Assert.Equal((10, "A"), (sso.PointsGained, sso.ResultingGrade));
        Assert.Equal((9, "B"), (twoFactor.PointsGained, twoFactor.ResultingGrade));
    }

    [Fact]
    public void NoSso_WithTwoFactor_CapsAtB()
    {
        var o = Perfect();
        o.SsoEnforced = false;
        var r = GheRatingService.Rate(o);
        Assert.Equal(90, r.Score);
        Assert.Equal("B", r.Grade);
        Assert.Contains("Single sign-on", r.CapReason);
    }

    [Fact]
    public void ManagedUsers_EarnTwoFactorPointsWithoutTheOrganizationSetting()
    {
        var o = Perfect();
        o.IsManagedUsers = true;
        o.TwoFactorRequired = false;
        var r = GheRatingService.Rate(o);
        Assert.Equal(100, r.Score);
        Assert.Equal("A", r.Grade);
    }

    [Theory]
    [InlineData(1, 2)] [InlineData(2, 6)] [InlineData(5, 6)] [InlineData(6, 3)] [InlineData(10, 3)] [InlineData(11, 0)]
    public void OwnerCount_Scoring(int owners, int points)
    {
        var o = Perfect();
        o.OwnerCount = owners;
        Assert.Equal(19 + points, Cat(GheRatingService.Rate(o), GheRatingService.IdentityCategory).Earned);
    }

    [Fact]
    public void NoProtectedBranch_CapsAtD_AndFewerThanHalf_CapsAtC()
    {
        var none = Perfect(4);
        foreach (var repo in none.Repos) { repo.DefaultBranchProtected = false; repo.RequiresReview = false; repo.RequiresStatusChecks = false; }
        var r = GheRatingService.Rate(none);
        Assert.Equal(80, r.Score);
        Assert.Equal("D", r.Grade);
        Assert.Equal(0, Cat(r, GheRatingService.BranchCategory).Earned);

        var some = Perfect(4);
        some.Repos[0].DefaultBranchProtected = some.Repos[1].DefaultBranchProtected = some.Repos[2].DefaultBranchProtected = false;
        r = GheRatingService.Rate(some);
        Assert.Equal("C", r.Grade);
        Assert.Contains("1 of 4", r.CapReason);
        Assert.Equal("A", r.Improvements.Single(i => i.Action.Contains("Protect the default branch")).ResultingGrade);
    }

    [Fact]
    public void PartialCoverage_IsProRated_AndNeverFullOrZero()
    {
        var repos = Enumerable.Range(0, 100).Select(i => GoodRepo($"r{i}")).ToList();
        repos[0].SecretScanning = false;
        Assert.Equal((6, 99, 100), GheRatingService.Coverage(repos, r => r.SecretScanning, 7));

        foreach (var repo in repos.Skip(1)) repo.SecretScanning = false;
        repos[0].SecretScanning = true;
        Assert.Equal((1, 1, 100), GheRatingService.Coverage(repos, r => r.SecretScanning, 7));
    }

    [Fact]
    public void ArchivedRepositories_AreIgnored_AndAnEmptyOrganizationEarnsTheRepositoryPoints()
    {
        var o = Perfect(2);
        o.Repos.Add(new RepoInfo { Name = "old", IsArchived = true, DefaultBranchProtected = false, SecretScanning = false });
        Assert.Equal(100, GheRatingService.Rate(o).Score);

        var empty = Perfect(0);
        var r = GheRatingService.Rate(empty);
        Assert.Equal(100, r.Score);
        Assert.Contains("No active repositories", Cat(r, GheRatingService.BranchCategory).Details[0]);
    }

    [Fact]
    public void SecretScanningNowhere_CapsAtC()
    {
        var o = Perfect();
        foreach (var repo in o.Repos) { repo.SecretScanning = false; repo.PushProtection = false; }
        var r = GheRatingService.Rate(o);
        Assert.Equal(88, r.Score);
        Assert.Equal("C", r.Grade);
    }

    [Theory]
    [InlineData("admin", "D")] [InlineData("write", "B")] [InlineData("read", "A")] [InlineData("none", "A")]
    public void BasePermission_Caps(string permission, string grade)
    {
        var o = Perfect();
        o.DefaultRepositoryPermission = permission;
        Assert.Equal(grade, GheRatingService.Rate(o).Grade);
    }

    [Fact]
    public void AnyActionWithReadWriteToken_CapsAtB_AndFixingEitherLiftsIt()
    {
        var o = Perfect();
        o.AllowedActions = "all";
        o.DefaultWorkflowPermissions = "write";
        var r = GheRatingService.Rate(o);
        Assert.Equal(92, r.Score);
        Assert.Equal("B", r.Grade);
        Assert.All(r.Improvements, i => Assert.Equal("A", i.ResultingGrade));

        o.DefaultWorkflowPermissions = "read";
        Assert.Equal("A", GheRatingService.Rate(o).Grade);
    }

    [Fact]
    public void ActionsDisabled_EarnsTheWholeCategory()
    {
        var o = Perfect();
        o.ActionsEnabledRepositories = "none";
        o.AllowedActions = null;
        o.DefaultWorkflowPermissions = null;
        o.ActionsCanApprovePullRequests = null;
        Assert.Equal(10, Cat(GheRatingService.Rate(o), GheRatingService.ActionsCategory).Earned);
    }

    [Fact]
    public void AlertBacklog_Thresholds()
    {
        var o = Perfect();
        o.OpenSecretAlerts = 5; o.OpenCriticalDependabotAlerts = 10; o.OpenCriticalCodeScanningAlerts = 1;
        Assert.Equal(2, Cat(GheRatingService.Rate(o), GheRatingService.BacklogCategory).Earned);
        o.OpenSecretAlerts = 6; o.OpenCriticalDependabotAlerts = 11;
        Assert.Equal(0, Cat(GheRatingService.Rate(o), GheRatingService.BacklogCategory).Earned);
    }

    [Fact]
    public void UnknownSettings_EarnAboutHalf_AndNeverCap()
    {
        var o = new OrgInfo { Login = "limited" };
        o.Repos.Add(new RepoInfo { Name = "r", DefaultBranch = "main" });
        var r = GheRatingService.Rate(o);

        Assert.Null(r.CapReason);
        Assert.Equal(GheRatingService.GradeForScore(r.Score), r.Grade);
        Assert.InRange(r.Score, 45, 60);
        Assert.Empty(r.Improvements);
    }

    [Fact]
    public void Improvements_AreSortedByGain_AndNeverExceedTheMissingPoints()
    {
        foreach (var o in DemoDataService.Estate())
        {
            var r = GheRatingService.Rate(o);
            Assert.Equal(r.Improvements.OrderByDescending(i => i.PointsGained).Select(i => i.PointsGained), r.Improvements.Select(i => i.PointsGained));
            Assert.Equal(100 - r.Score, r.Improvements.Sum(i => i.PointsGained) + UnknownShortfall(o));
            Assert.All(r.Categories, c => Assert.InRange(c.Earned, 0, c.Possible));
        }
    }

    /// <summary>Points withheld for alert counts the sample estate marks as unreadable (no improvement can be offered for those).</summary>
    private static int UnknownShortfall(OrgInfo o) =>
        (o.OpenSecretAlerts is null ? 1 : 0) + (o.OpenCriticalDependabotAlerts is null ? 1 : 0);

    [Fact]
    public void SampleEstate_CoversEveryGrade()
    {
        var grades = DemoDataService.Estate().ToDictionary(o => o.Login, o => GheRatingService.Rate(o));
        var summary = string.Join(", ", grades.Select(g => $"{g.Key}={g.Value.Grade}/{g.Value.Score}"));
        Assert.True(grades[DemoDataService.OrgPlatform].Grade == "A", summary);
        Assert.True(grades[DemoDataService.OrgApps].Grade == "B", summary);
        Assert.True(grades[DemoDataService.OrgData].Grade == "C", summary);
        Assert.True(grades[DemoDataService.OrgLabs].Grade == "D", summary);
        Assert.True(grades[DemoDataService.OrgAcquired].Grade == "E", summary);
        Assert.True(grades[DemoDataService.OrgLegacy].Grade == "F", summary);
        Assert.Equal(100, grades[DemoDataService.OrgPlatform].Score);
    }

    [Fact]
    public void Worst_PicksTheLowestGradeThenTheLowestScore()
    {
        var ratings = new[]
        {
            new OrgRating { Login = "a", Grade = "B", Score = 80 },
            new OrgRating { Login = "b", Grade = "D", Score = 70 },
            new OrgRating { Login = "c", Grade = "D", Score = 50 },
        };
        Assert.Equal("c", GheRatingService.Worst(ratings)!.Login);
        Assert.Null(GheRatingService.Worst([]));
    }
}
