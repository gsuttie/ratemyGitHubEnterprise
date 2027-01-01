# RateMyGitHubEnterprise

Read the organizations in a GitHub Enterprise, grade each one **A to F**, and see exactly which change lifts the grade.

RateMyGitHubEnterprise is a read-only Blazor Server app. It is three steps: **Scope** (enterprise and organizations) → **Grades** (A–F per organization, findings with fixes, enterprise policies, Word reports) → **Repositories** (which repository is missing which control).

It is a sibling of RateMyWAF and shares its look, its grade bands and its "points, then caps" way of scoring.

## Scoring model

Each organization earns up to 100 points across seven categories. The categories are weighted in the order an attacker meets them: getting an account, getting code onto the default branch, finding a leaked secret, exploiting a dependency, abusing the pipeline, and using privileges members were never meant to have. The last category checks that the alerts are being acted on.

| Category | Points | What earns it |
|---|---|---|
| Identity & access | 25 | Single sign-on 10 · two-factor required 9 · 2 to 5 owners 6 |
| Branch protection & review | 20 | Default branch protected 8 · approving review required 8 · status checks required 4 (each pro-rated over active repositories) |
| Secret protection | 15 | Secret scanning 7 · push protection 5 (pro-rated) · both on for new repositories 3 |
| Dependencies & code scanning | 15 | Dependabot alerts 5 · security updates 3 · code scanning 5 (pro-rated) · dependency graph and alerts on for new repositories 2 |
| GitHub Actions hardening | 10 | Allowed actions restricted 4 · read-only `GITHUB_TOKEN` 4 · workflows cannot approve pull requests 2 |
| Member privileges | 10 | Base permission none/read 3 · no public repository creation 2 · no private forking 2 · visibility 1 · deletion 1 · outside collaborators 1 |
| Alert backlog | 5 | No open secret alerts 2 · no critical Dependabot alerts 2 · no critical code scanning alerts 1 |

Grade bands: **A** ≥ 90 · **B** ≥ 75 · **C** ≥ 60 · **D** ≥ 45 · **E** ≥ 30 · **F** below.

Caps, because some gaps cannot be made up for elsewhere:

| When | At most |
|---|---|
| Neither single sign-on nor two-factor is required | **D** |
| Single sign-on is not configured | **B** |
| No default branch is protected | **D** |
| Fewer than half of the default branches are protected | **C** |
| Secret scanning is on for no repository | **C** |
| Base permission is `admin` | **D** |
| Base permission is `write` | **B** |
| Any action is allowed *and* the workflow token is read-write | **B** |

The enterprise takes the grade of its weakest organization. Every improvement is listed with the points it gains and the grade it would produce, so the biggest win is always visible.

Details that matter:

- **Unknown is not off.** GitHub shows several settings only to organization owners. A setting the token cannot read earns half its points, never triggers a cap, and the scan says what it could not read.
- **Archived repositories are ignored** in the score (they are read-only) but still listed.
- **A protected default branch** means a ruleset or a classic branch protection rule that blocks force-pushes or deletion, or requires pull requests. Organization and enterprise rulesets count: the scan asks GitHub which rules apply to the branch.
- **Code scanning counts when results exist**: at least one uploaded analysis, from CodeQL default setup, a workflow or another tool.
- **Enterprise Managed Users** get the two-factor points automatically, because sign-in is enforced by the identity provider.

Not scored (and why) is listed on the app's **Scoring model** page: audit log streaming, the IP allow list, Copilot/Codespaces policies, signed commits, token policy and installed apps.

## Running it

Prerequisites: .NET 10 SDK and the [GitHub CLI](https://cli.github.com/), signed in to an account that is an **owner** of the organizations you want to rate.

```powershell
gh auth login
gh auth refresh -s admin:org,read:enterprise,security_events
cd src/RateMyGitHubEnterprise
dotnet run
```

Open <http://localhost:5220>. Pick the organizations, scan, and read the grades.

No GitHub access? Click **Try with sample data** on the home page. The whole flow then runs on a built-in fictional enterprise that covers every grade band, without calling GitHub.

### Authentication

> [!WARNING]
> **RateMyGitHubEnterprise has no login of its own.** Every visitor to the site uses the same GitHub token the app was started with. Run it on your own workstation, or put it behind authentication you control. If you host it with a token and no auth in front, **anyone who can reach the URL can read everything that token can.**

The token is taken from, in order: `GitHub:Token` in configuration, the `GH_TOKEN` / `GITHUB_TOKEN` environment variables, then `gh auth token`. Prefer the CLI or an environment variable to putting a token in a file.

Scopes, and what each is for (the app only ever reads):

| Scope | Needed for |
|---|---|
| `read:org` | Listing your organizations and their members |
| `repo` | Listing private repositories, their branch rules and security settings |
| `admin:org` | GitHub only returns the full organization settings (two-factor, member privileges, Actions policy, single sign-on) to an owner token with this scope |
| `security_events` | Code scanning results and open alert counts |
| `read:enterprise` | Enterprise policies (optional; needs an enterprise owner) |

If your organizations enforce SAML single sign-on, authorize the token for them (`gh auth refresh` does this in the browser).

Scanning as a plain member works, but most of the score is then "unknown" and sits around the middle of the range.

### GitHub Enterprise Server and data residency

Set `GitHub:ApiUrl` in `appsettings.json` or as the environment variable `GitHub__ApiUrl`:

| Product | `GitHub:ApiUrl` |
|---|---|
| GitHub Enterprise Cloud | `https://api.github.com` (default) |
| Enterprise Cloud with data residency | `https://api.SUBDOMAIN.ghe.com` |
| GitHub Enterprise Server | `https://HOSTNAME/api/v3` |

The app is written against the GitHub Enterprise Cloud API. Server versions that lack rulesets or organization-level alert lists report those checks as unknown.

### What the scan reads

Everything is a `GET` request or a GraphQL query:

- Your organizations, your role in each, and the enterprise that owns them
- Organization settings: two-factor requirement, base permission, member privileges, defaults for new repositories
- Owners, member and outside collaborator counts, and whether a SAML identity provider is configured
- The Actions policy: allowed actions, default `GITHUB_TOKEN` permission, whether workflows can approve pull requests
- Repositories: visibility, archived state, secret scanning, push protection, Dependabot alerts and security updates
- For each active repository: the rules that apply to the default branch (rulesets and classic branch protection) and whether a code scanning analysis exists
- Counts of open secret scanning alerts and critical Dependabot and code scanning alerts (counts only, capped at 300)
- Enterprise policies: single sign-on, two-factor policy, IP allow list, base permission policy, number of owners

Cost: two requests per active repository plus about fifteen per organization. `GitHub:MaxReposPerOrg` (default 300) limits the scan to the most recently pushed repositories of each organization and says so when it applies; the standard rate limit is 5,000 requests an hour.

RateMyGitHubEnterprise never changes a setting. The fixes it suggests are steps you carry out yourself.

## Tests

```powershell
dotnet test
```

The suite covers the rating engine (every category, cap and threshold), parsing of the GitHub responses through a fake API (including what a member, rather than an owner, gets back), findings, Word/HTML reports, the sample enterprise, and the Blazor components (bUnit).

## Project layout

```
src/RateMyGitHubEnterprise/
  Components/Pages         Home, OrganizationsPage (the wizard), ScoringPage
  Components/Shared        ScopeStep, GradesStep, ReposStep, StepBar, modals, badges
  Services/
    GheRatingService       The A–F engine
    GitHubDiscoveryService Organization, repository, policy and alert discovery
    GheFindingsBuilder     Findings with remediation guidance
    GheReportService       Summary and detailed-findings reports (docx + HTML preview)
    DemoDataService        The sample enterprise
    GitHub/                REST + GraphQL client, token lookup, options
tests/RateMyGitHubEnterprise.Tests   xUnit + bUnit
```

## 🎥 Watch on YouTube

These related GitHub security videos cover push protection, dependency review and leftover secret alerts, which are among the controls RateMyGitHubEnterprise scores.

[![GitHub Push Protection: Control Secret Bypasses](https://img.youtube.com/vi/LRVsiSjFjOE/hqdefault.jpg)](https://www.youtube.com/watch?v=LRVsiSjFjOE)
[![GitHub Dependency Review: Block Vulnerable Packages](https://img.youtube.com/vi/i6XxZ1F7Uk0/hqdefault.jpg)](https://www.youtube.com/watch?v=i6XxZ1F7Uk0)
[![Deleted a leaked token? Why GitHub's alert stays open | Azure Greg #Shorts](https://img.youtube.com/vi/yJo3NAaxOl8/hqdefault.jpg)](https://www.youtube.com/shorts/yJo3NAaxOl8)

[![Subscribe on YouTube](https://img.shields.io/badge/YouTube-Subscribe-red?logo=youtube)](https://www.youtube.com/@GregorSuttie?sub_confirmation=1) New Azure and GitHub videos every week.

Not affiliated with or endorsed by GitHub.
