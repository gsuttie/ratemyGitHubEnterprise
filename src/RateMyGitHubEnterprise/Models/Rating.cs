namespace RateMyGitHubEnterprise.Models;

/// <summary>A-F rating for one organization's GitHub Enterprise setup.</summary>
public sealed class OrgRating
{
    public string Login { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;

    /// <summary>Total score out of 100 across all categories.</summary>
    public int Score { get; set; }

    /// <summary>"A" (best) to "F" (worst), after caps.</summary>
    public string Grade { get; set; } = "F";
    public string GradeLabel { get; set; } = string.Empty;

    /// <summary>Why the grade was capped below what the raw score would give; null when uncapped.</summary>
    public string? CapReason { get; set; }

    public List<RatingCategory> Categories { get; set; } = new();

    /// <summary>Actions that raise the score, largest gain first.</summary>
    public List<Improvement> Improvements { get; set; } = new();
}

public sealed class RatingCategory
{
    public string Name { get; set; } = string.Empty;
    public int Earned { get; set; }
    public int Possible { get; set; }
    public List<string> Details { get; set; } = new();
}

public sealed class Improvement
{
    public string Action { get; set; } = string.Empty;
    public int PointsGained { get; set; }

    /// <summary>Grade after applying just this improvement (including any cap it lifts).</summary>
    public string ResultingGrade { get; set; } = string.Empty;
}
