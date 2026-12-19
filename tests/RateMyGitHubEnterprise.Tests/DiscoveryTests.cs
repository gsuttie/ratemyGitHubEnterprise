using Microsoft.Extensions.Logging.Abstractions;
using RateMyGitHubEnterprise.Models;
using RateMyGitHubEnterprise.Services;
using RateMyGitHubEnterprise.Services.GitHub;
using Xunit;

namespace RateMyGitHubEnterprise.Tests;

/// <summary>The scan against canned GitHub responses: what is parsed, and what "could not be read" turns into.</summary>
public class DiscoveryTests
{
    private const string OrgJson = """
        {
          "login": "acme", "name": "Acme Corp", "plan": { "name": "enterprise" },
          "public_repos": 1, "total_private_repos": 3,
          "two_factor_requirement_enabled": true,
          "default_repository_permission": "read",
          "members_can_create_repositories": true,
          "members_can_create_public_repositories": false,
          "members_can_fork_private_repositories": false,
          "members_can_change_repo_visibility": false,
          "members_can_delete_repositories": true,
          "members_can_invite_outside_collaborators": false,
          "secret_scanning_enabled_for_new_repositories": true,
          "secret_scanning_push_protection_enabled_for_new_repositories": false,
          "dependabot_alerts_enabled_for_new_repositories": true,
          "dependency_graph_enabled_for_new_repositories": true
        }
        """;

    private const string ReposJson = """
        [
          { "name": "api", "visibility": "private", "archived": false, "fork": false, "default_branch": "main", "pushed_at": "2026-12-01T10:00:00Z",
            "security_and_analysis": { "secret_scanning": { "status": "enabled" }, "secret_scanning_push_protection": { "status": "enabled" }, "dependabot_security_updates": { "status": "enabled" } } },
          { "name": "web", "visibility": "internal", "archived": false, "fork": false, "default_branch": "release/1.x", "pushed_at": "2026-11-20T10:00:00Z",
            "security_and_analysis": { "secret_scanning": { "status": "enabled" }, "secret_scanning_push_protection": { "status": "disabled" }, "dependabot_security_updates": { "status": "disabled" } } },
          { "name": "scripts", "private": false, "archived": false, "fork": true, "default_branch": "master",
            "security_and_analysis": { "secret_scanning": { "status": "disabled" }, "secret_scanning_push_protection": { "status": "disabled" }, "dependabot_security_updates": { "status": "disabled" } } },
          { "name": "old", "visibility": "private", "archived": true, "fork": false, "default_branch": "main" }
        ]
        """;

    private const string ClassicJson = """
        { "data": { "organization": { "repositories": {
          "pageInfo": { "hasNextPage": false, "endCursor": null },
          "nodes": [
            { "name": "api", "hasVulnerabilityAlertsEnabled": true, "defaultBranchRef": { "branchProtectionRule": null } },
            { "name": "web", "hasVulnerabilityAlertsEnabled": true, "defaultBranchRef": { "branchProtectionRule":
                { "requiresApprovingReviews": true, "requiredApprovingReviewCount": 2, "requiresStatusChecks": false, "allowsForcePushes": false } } },
            { "name": "scripts", "hasVulnerabilityAlertsEnabled": false, "defaultBranchRef": { "branchProtectionRule": null } },
            { "name": "old", "hasVulnerabilityAlertsEnabled": false, "defaultBranchRef": null }
          ] } } } }
        """;

    private static FakeGitHubApi FullApi() => new FakeGitHubApi()
        .Get("/orgs/acme", OrgJson)
        .List("/orgs/acme/members?role=admin&per_page=100", """[{"login":"ann"},{"login":"bob"},{"login":"cy"}]""")
        .Count("/orgs/acme/members", 42)
        .Count("/orgs/acme/outside_collaborators", 5)
        .GraphQl("samlIdentityProvider { ssoUrl } requiresTwoFactorAuthentication",
            """{ "data": { "organization": { "samlIdentityProvider": { "ssoUrl": "https://idp.example/sso" }, "requiresTwoFactorAuthentication": true } } }""")
        .Get("/orgs/acme/actions/permissions", """{ "enabled_repositories": "all", "allowed_actions": "selected" }""")
        .Get("/orgs/acme/actions/permissions/workflow", """{ "default_workflow_permissions": "read", "can_approve_pull_request_reviews": false }""")
        .List("/orgs/acme/repos?type=all&sort=pushed&direction=desc&per_page=100", ReposJson)
        .GraphQl("hasVulnerabilityAlertsEnabled", ClassicJson)
        // api: protected by an organization ruleset with one approval and status checks.
        .Get("/repos/acme/api/rules/branches/main?per_page=100",
            """[{"type":"deletion"},{"type":"non_fast_forward"},{"type":"pull_request","parameters":{"required_approving_review_count":1}},{"type":"required_status_checks","parameters":{}}]""")
        // web: no rulesets (classic protection only); the branch name must be URL-encoded.
        .Get("/repos/acme/web/rules/branches/release%2F1.x?per_page=100", "[]")
        .Get("/repos/acme/scripts/rules/branches/master?per_page=100", "[]")
        .Get("/repos/acme/api/code-scanning/analyses?per_page=1", """[{"id":1}]""")
        .Get("/repos/acme/scripts/code-scanning/analyses?per_page=1", """{"message":"Advanced Security must be enabled for this repository to use code scanning."}""", 403)
        .List("/orgs/acme/secret-scanning/alerts?state=open&per_page=100", """[{"number":1},{"number":2}]""")
        .List("/orgs/acme/dependabot/alerts?state=open&severity=critical&per_page=100", "[]")
        .List("/orgs/acme/code-scanning/alerts?state=open&severity=critical&per_page=100", """[{"number":7}]""");

    private static GitHubDiscoveryService Service(IGitHubApi api, int maxRepos = 300) =>
        new(api, new GitHubOptions { MaxReposPerOrg = maxRepos }, NullLogger<GitHubDiscoveryService>.Instance);

    private static readonly OrgSummary Owner = new() { Login = "acme", Role = "admin" };

    [Fact]
    public async Task ScanOrg_ReadsSettingsPeopleActionsAndAlerts()
    {
        var warnings = new List<string>();
        var o = await Service(FullApi()).ScanOrgAsync(Owner, null, warnings, null, default);

        Assert.Equal("Acme Corp", o.Name);
        Assert.Equal(4, o.TotalRepoCount);
        Assert.True(o.SsoEnforced);
        Assert.Equal("organization SAML", o.SsoSource);
        Assert.True(o.TwoFactorRequired);
        Assert.Equal(3, o.OwnerCount);
        Assert.Equal(42, o.MemberCount);
        Assert.Equal(5, o.OutsideCollaboratorCount);
        Assert.Equal("read", o.DefaultRepositoryPermission);
        Assert.False(o.MembersCanCreatePublicRepos);
        Assert.True(o.MembersCanDeleteRepos);
        Assert.True(o.SecretScanningNewRepos);
        Assert.False(o.PushProtectionNewRepos);
        Assert.Equal("selected", o.AllowedActions);
        Assert.Equal("read", o.DefaultWorkflowPermissions);
        Assert.False(o.ActionsCanApprovePullRequests);
        Assert.Equal(2, o.OpenSecretAlerts);
        Assert.Equal(0, o.OpenCriticalDependabotAlerts);
        Assert.Equal(1, o.OpenCriticalCodeScanningAlerts);
        Assert.False(o.IsManagedUsers);
        Assert.Empty(warnings);
    }

    [Fact]
    public async Task ScanOrg_CombinesRulesetsAndClassicBranchProtection()
    {
        var o = await Service(FullApi()).ScanOrgAsync(Owner, null, [], null, default);
        var api = o.Repos.Single(r => r.Name == "api");
        var web = o.Repos.Single(r => r.Name == "web");
        var scripts = o.Repos.Single(r => r.Name == "scripts");
        var old = o.Repos.Single(r => r.Name == "old");

        Assert.Equal((true, true, true, "ruleset", 1), (api.DefaultBranchProtected, api.RequiresReview, api.RequiresStatusChecks, api.ProtectionSource, api.RequiredApprovals));
        Assert.Equal((true, true, false, "branch protection", 2), (web.DefaultBranchProtected, web.RequiresReview, web.RequiresStatusChecks, web.ProtectionSource, web.RequiredApprovals));
        Assert.Equal((false, false, false, ""), (scripts.DefaultBranchProtected, scripts.RequiresReview, scripts.RequiresStatusChecks, scripts.ProtectionSource));

        Assert.Equal("internal", web.Visibility);
        Assert.Equal("public", scripts.Visibility);
        Assert.True(scripts.IsFork);

        // Archived repositories are listed but not probed.
        Assert.True(old.IsArchived);
        Assert.Null(old.DefaultBranchProtected);
        Assert.Equal(3, o.ActiveRepos.Count());
    }

    [Fact]
    public async Task ScanOrg_ReadsSecurityFeaturesPerRepository()
    {
        var o = await Service(FullApi()).ScanOrgAsync(Owner, null, [], null, default);
        var api = o.Repos.Single(r => r.Name == "api");
        var web = o.Repos.Single(r => r.Name == "web");
        var scripts = o.Repos.Single(r => r.Name == "scripts");

        Assert.Equal((true, true, true, true, true), (api.SecretScanning, api.PushProtection, api.DependabotAlerts, api.DependabotUpdates, api.CodeScanning));
        // No analysis uploaded answers 404; Advanced Security switched off answers 403. Both mean "no code scanning".
        Assert.Equal((true, false, true, false, false), (web.SecretScanning, web.PushProtection, web.DependabotAlerts, web.DependabotUpdates, web.CodeScanning));
        Assert.Equal((false, false, false, false, false), (scripts.SecretScanning, scripts.PushProtection, scripts.DependabotAlerts, scripts.DependabotUpdates, scripts.CodeScanning));
    }

    [Fact]
    public async Task ScanOrg_OnlySendsReads()
    {
        var api = FullApi();
        await Service(api).ScanOrgAsync(Owner, null, [], null, default);
        Assert.All(api.Calls, c => Assert.Matches("^(GET|LIST|COUNT|GRAPHQL)", c));
        Assert.DoesNotContain(api.Calls, c => c.Contains("/old/"));
    }

    [Fact]
    public async Task ScanOrg_AsMember_LeavesUnreadableSettingsUnknown_AndSaysSo()
    {
        // A member sees the public profile and the repositories, and nothing else.
        var api = new FakeGitHubApi()
            .Get("/orgs/acme", """{ "login": "acme", "name": "Acme Corp", "public_repos": 1 }""")
            .List("/orgs/acme/repos?type=all&sort=pushed&direction=desc&per_page=100",
                """[{ "name": "api", "visibility": "public", "archived": false, "default_branch": "main" }]""")
            .GraphQl("samlIdentityProvider { ssoUrl } requiresTwoFactorAuthentication",
                """{ "data": { "organization": { "samlIdentityProvider": null, "requiresTwoFactorAuthentication": null } } }""");
        var warnings = new List<string>();

        var o = await Service(api).ScanOrgAsync(new OrgSummary { Login = "acme", Role = "member" }, null, warnings, null, default);

        Assert.Null(o.SsoEnforced);
        Assert.Null(o.TwoFactorRequired);
        Assert.Null(o.OwnerCount);
        Assert.Null(o.DefaultRepositoryPermission);
        Assert.Null(o.AllowedActions);
        Assert.Null(o.OpenSecretAlerts);
        var repo = Assert.Single(o.Repos);
        Assert.Null(repo.DefaultBranchProtected);
        Assert.Null(repo.SecretScanning);

        var warning = Assert.Single(warnings);
        Assert.Contains("single sign-on", warning);
        Assert.Contains("organization owner", warning);

        // Unknown must not be punished as "off": no cap, and a mid-table score.
        var rating = GheRatingService.Rate(o);
        Assert.Null(rating.CapReason);
        Assert.InRange(rating.Score, 45, 60);
    }

    [Fact]
    public async Task ScanOrg_AsOwner_NoIdentityProvider_MeansNoSso()
    {
        var noSaml = new FakeGitHubApi()
            .Get("/orgs/acme", OrgJson)
            .List("/orgs/acme/repos?type=all&sort=pushed&direction=desc&per_page=100", "[]")
            .GraphQl("samlIdentityProvider { ssoUrl } requiresTwoFactorAuthentication",
                """{ "data": { "organization": { "samlIdentityProvider": null, "requiresTwoFactorAuthentication": true } } }""");
        var o = await Service(noSaml).ScanOrgAsync(Owner, null, [], null, default);
        Assert.False(o.SsoEnforced);

        // The same null with a permission error attached is "unknown", not "none".
        var forbidden = new FakeGitHubApi()
            .Get("/orgs/acme", OrgJson)
            .List("/orgs/acme/repos?type=all&sort=pushed&direction=desc&per_page=100", "[]")
            .GraphQl("samlIdentityProvider { ssoUrl } requiresTwoFactorAuthentication",
                """{ "data": { "organization": { "samlIdentityProvider": null } }, "errors": [{ "message": "Insufficient scopes", "path": ["organization", "samlIdentityProvider"] }] }""");
        o = await Service(forbidden).ScanOrgAsync(Owner, null, [], null, default);
        Assert.Null(o.SsoEnforced);
    }

    [Fact]
    public async Task EnterprisePolicies_FlowDownToTheOrganization()
    {
        var api = new FakeGitHubApi()
            .Get("/orgs/acme", OrgJson.Replace("\"two_factor_requirement_enabled\": true", "\"two_factor_requirement_enabled\": false"))
            .List("/orgs/acme/repos?type=all&sort=pushed&direction=desc&per_page=100", "[]")
            .GraphQl("enterprise(slug: $slug)", """
                { "data": { "enterprise": { "name": "Acme Inc", "ownerInfo": {
                    "samlIdentityProvider": { "ssoUrl": "https://idp.example" }, "oidcProvider": null,
                    "twoFactorRequiredSetting": "ENABLED", "ipAllowListEnabledSetting": "DISABLED",
                    "defaultRepositoryPermissionSetting": "READ", "admins": { "totalCount": 2 } } } } }
                """);
        var service = Service(api);
        var warnings = new List<string>();

        var ent = await service.ReadEnterpriseAsync("acme-inc", warnings, default);
        Assert.True(ent.PoliciesReadable);
        Assert.True(ent.SamlConfigured);
        Assert.False(ent.OidcConfigured);
        Assert.True(ent.TwoFactorRequired);
        Assert.Equal(2, ent.AdminCount);
        Assert.Empty(warnings);

        var o = await service.ScanOrgAsync(Owner, ent, warnings, null, default);
        Assert.True(o.SsoEnforced);
        Assert.Equal("enterprise SAML", o.SsoSource);
        Assert.True(o.TwoFactorRequired);
    }

    [Fact]
    public async Task EnterprisePolicies_NotVisible_WarnsAndStaysUnknown()
    {
        var api = new FakeGitHubApi().GraphQl("enterprise(slug: $slug)", """{ "data": { "enterprise": { "name": "Acme Inc", "ownerInfo": null } } }""");
        var warnings = new List<string>();
        var ent = await Service(api).ReadEnterpriseAsync("acme-inc", warnings, default);

        Assert.False(ent.PoliciesReadable);
        Assert.Null(ent.SamlConfigured);
        Assert.Contains("read:enterprise", Assert.Single(warnings));
    }

    [Theory]
    [InlineData(true, "ann_acme", "bob_acme")]
    [InlineData(true, "ann-smith_acme", "bob_ACME", "cy_acme")]
    [InlineData(false, "ann_acme")]
    [InlineData(false, "ann_acme", "bob")]
    [InlineData(false, "ann_acme", "bob_other")]
    [InlineData(false, "ann", "bob")]
    public void ManagedUsers_AreRecognisedByASharedAccountSuffix(bool expected, params string[] owners) =>
        Assert.Equal(expected, GitHubDiscoveryService.LooksLikeManagedUsers(owners));

    [Fact]
    public async Task RepositoryLimit_IsReportedNotHidden()
    {
        var warnings = new List<string>();
        var o = await Service(FullApi(), maxRepos: 2).ScanOrgAsync(Owner, null, warnings, null, default);
        Assert.Equal(2, o.Repos.Count);
        Assert.True(o.ReposTruncated);
        Assert.Contains(warnings, w => w.Contains("2 most recently pushed of 4"));
    }

    [Fact]
    public async Task ListOrganizations_GroupsByEnterprise_AndFallsBackWithoutMemberships()
    {
        var api = new FakeGitHubApi()
            .Get("/user", """{ "login": "ann" }""")
            .List("/user/memberships/orgs?state=active&per_page=100",
                """[{ "role": "admin", "organization": { "login": "acme" } }, { "role": "member", "organization": { "login": "side-project" } }]""")
            .GraphQl("viewer { enterprises", """
                { "data": { "viewer": { "enterprises": { "nodes": [
                    { "slug": "acme-inc", "name": "Acme Inc", "organizations": { "nodes": [{ "login": "acme" }, { "login": "not-mine" }] } },
                    { "slug": "empty", "name": "Empty", "organizations": { "nodes": [] } } ] } } } }
                """)
            .Get("/orgs/acme", OrgJson);

        var listing = await Service(api).ListOrganizationsAsync();

        Assert.Equal("ann", listing.Viewer);
        Assert.Equal(["Acme Inc"], listing.Enterprises.Select(e => e.Name));
        var acme = listing.Organizations.Single(o => o.Login == "acme");
        Assert.Equal(("acme-inc", true, 4, "Acme Corp"), (acme.EnterpriseSlug, acme.IsOwner, acme.RepoCount, acme.DisplayName));
        var side = listing.Organizations.Single(o => o.Login == "side-project");
        Assert.Equal(("", false, "side-project"), (side.EnterpriseSlug, side.IsOwner, side.DisplayName));

        var fineGrained = new FakeGitHubApi()
            .Get("/user", """{ "login": "ann" }""")
            .List("/user/orgs?per_page=100", """[{ "login": "acme" }]""");
        listing = await Service(fineGrained).ListOrganizationsAsync();
        Assert.Equal(["acme"], listing.Organizations.Select(o => o.Login));
        Assert.Empty(listing.Enterprises);
    }

    [Fact]
    public async Task ListOrganizations_BadToken_Throws()
    {
        var api = new FakeGitHubApi().Get("/user", """{ "message": "Bad credentials" }""", 401);
        var ex = await Assert.ThrowsAsync<GitHubApiException>(() => Service(api).ListOrganizationsAsync());
        Assert.Equal(401, ex.Status);
    }

    [Theory]
    [InlineData("https://api.github.com", "https://api.github.com/graphql", "github.com")]
    [InlineData("https://api.github.com/", "https://api.github.com/graphql", "github.com")]
    [InlineData("https://api.contoso.ghe.com", "https://api.contoso.ghe.com/graphql", "contoso.ghe.com")]
    [InlineData("https://github.contoso.com/api/v3", "https://github.contoso.com/api/graphql", "github.contoso.com")]
    public void Options_DeriveGraphQlUrlAndCliHost(string apiUrl, string graphQl, string host)
    {
        var options = new GitHubOptions { ApiUrl = apiUrl };
        Assert.Equal(graphQl, options.GraphQlUrl);
        Assert.Equal(host, options.CliHost);
    }
}
