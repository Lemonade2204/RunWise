using System.Globalization;
using RunWise.Models;

namespace RunWise.Services;

public enum AchievementGroup { TotalDistance, LongestRun, MonthlyDistance }

public enum AchievementTier { Bronze, Silver, Gold, Platinum }

public sealed record Achievement(string Id, AchievementGroup Group, string Icon, string Title, string Description,
    double Km, AchievementTier Tier, string? Image = null);

public sealed record AchievementStatus(Achievement Achievement, bool Unlocked, DateTime? UnlockedOn,
    double Progress, string ProgressText);

// Mileage achievements. Everything is worked out from the run history, so nothing is stored and
// badges earned before this feature existed show up with the date they were really earned.
public static class Achievements
{
    // GPS rarely lands exactly on 5.00 km: a run within 20 m of the mark counts
    private const double SingleRunToleranceKm = 0.02;

    public static IReadOnlyList<Achievement> All { get; } = new List<Achievement>
    {
        // Lifetime distance
        new("total_10", AchievementGroup.TotalDistance, "👟", "First 10 km", "Run 10 km in total.", 10, AchievementTier.Bronze, "badge_first_10km.png"),
        new("total_25", AchievementGroup.TotalDistance, "🚶", "Getting Going", "Run 25 km in total.", 25, AchievementTier.Bronze),
        new("total_50", AchievementGroup.TotalDistance, "🏃", "Half Century", "Run 50 km in total.", 50, AchievementTier.Silver, "badge_half_century.png"),
        new("total_100", AchievementGroup.TotalDistance, "💯", "Century", "Run 100 km in total.", 100, AchievementTier.Silver, "badge_century.png"),
        new("total_250", AchievementGroup.TotalDistance, "🔥", "Road Warrior", "Run 250 km in total.", 250, AchievementTier.Gold, "badge_road_warrior.png"),
        new("total_500", AchievementGroup.TotalDistance, "⚡", "500 Club", "Run 500 km in total.", 500, AchievementTier.Gold, "badge_500_club.png"),
        new("total_1000", AchievementGroup.TotalDistance, "🌍", "1,000 km Legend", "Run 1,000 km in total.", 1000, AchievementTier.Platinum, "badge_1000km_legend.png"),
        new("total_2000", AchievementGroup.TotalDistance, "🚀", "Ultra Distance", "Run 2,000 km in total.", 2000, AchievementTier.Platinum, "badge_ultra_distance.png"),

        // Single run
        new("run_3", AchievementGroup.LongestRun, "🌱", "3K Run", "Finish a run of 3 km or more.", 3, AchievementTier.Bronze, "badge_3k_run.png"),
        new("run_5", AchievementGroup.LongestRun, "🎽", "5K Finisher", "Finish a run of 5 km or more.", 5, AchievementTier.Bronze, "badge_5k_finisher.png"),
        new("run_10", AchievementGroup.LongestRun, "🔟", "10K Finisher", "Finish a run of 10 km or more.", 10, AchievementTier.Silver, "badge_10k_finisher.png"),
        new("run_15", AchievementGroup.LongestRun, "⛰️", "15K Finisher", "Finish a run of 15 km or more.", 15, AchievementTier.Silver, "badge_15k_finisher.png"),
        new("run_21", AchievementGroup.LongestRun, "🥈", "Half Marathon", "Finish a run of 21.1 km or more.", 21.0975, AchievementTier.Gold, "badge_half_marathon.png"),
        new("run_30", AchievementGroup.LongestRun, "💪", "30K Finisher", "Finish a run of 30 km or more.", 30, AchievementTier.Gold, "badge_30k_finisher.png"),
        new("run_42", AchievementGroup.LongestRun, "🏅", "Marathon", "Finish a run of 42.2 km or more.", 42.195, AchievementTier.Platinum, "badge_marathon.png"),

        // One calendar month
        new("month_25", AchievementGroup.MonthlyDistance, "📅", "25 km Month", "Run 25 km within one calendar month.", 25, AchievementTier.Bronze, "badge_month_25km.png"),
        new("month_50", AchievementGroup.MonthlyDistance, "📈", "50 km Month", "Run 50 km within one calendar month.", 50, AchievementTier.Silver, "badge_month_50km.png"),
        new("month_100", AchievementGroup.MonthlyDistance, "🏆", "100 km Month", "Run 100 km within one calendar month.", 100, AchievementTier.Gold, "badge_month_100km.png"),
        new("month_150", AchievementGroup.MonthlyDistance, "👑", "150 km Month", "Run 150 km within one calendar month.", 150, AchievementTier.Gold, "badge_month_150km.png"),
        new("month_200", AchievementGroup.MonthlyDistance, "💎", "200 km Month", "Run 200 km within one calendar month.", 200, AchievementTier.Platinum, "badge_month_200km.png"),
    };

    public static string GroupTitle(AchievementGroup group) => group switch
    {
        AchievementGroup.TotalDistance => "Total distance",
        AchievementGroup.LongestRun => "Longest run",
        _ => "Monthly mileage",
    };

    public static List<AchievementStatus> Evaluate(IEnumerable<RunSession> runs)
    {
        var ordered = runs.Where(r => r.DistanceKm > 0).OrderBy(r => r.LocalStartTime).ToList();
        var total = ordered.Sum(r => r.DistanceKm);
        var longest = ordered.Count > 0 ? ordered.Max(r => r.DistanceKm) : 0;

        var months = ordered
            .GroupBy(r => new DateTime(r.LocalStartTime.Year, r.LocalStartTime.Month, 1))
            .Select(g => (Start: g.Key, Km: g.Sum(r => r.DistanceKm)))
            .ToList();
        var thisMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var thisMonthKm = months.FirstOrDefault(m => m.Start == thisMonth).Km;
        var bestMonthKm = months.Count > 0 ? months.Max(m => m.Km) : 0;

        return All.Select(a => a.Group switch
        {
            AchievementGroup.TotalDistance => Status(a, FirstCumulative(ordered, a.Km), total,
                $"{total:0.#} / {a.Km:N0} km"),
            AchievementGroup.LongestRun => Status(a,
                ordered.FirstOrDefault(r => r.DistanceKm >= a.Km - SingleRunToleranceKm)?.LocalStartTime, longest,
                $"Longest: {longest:0.##} km"),
            _ => Status(a, FirstMonth(ordered, a.Km), bestMonthKm,
                $"This month: {thisMonthKm:0.#} km · best {bestMonthKm:0.#} km"),
        }).ToList();
    }

    // Ids unlocked by adding newRun to the earlier runs, for the "achievement unlocked" notification
    public static List<Achievement> NewlyUnlocked(IEnumerable<RunSession> earlierRuns, RunSession newRun)
    {
        var earlier = earlierRuns.Where(r => r.Id != newRun.Id).ToList();
        var before = Evaluate(earlier).Where(s => s.Unlocked).Select(s => s.Achievement.Id).ToHashSet();
        return Evaluate(earlier.Append(newRun))
            .Where(s => s.Unlocked && !before.Contains(s.Achievement.Id))
            .Select(s => s.Achievement)
            .ToList();
    }

    // The next locked lifetime milestone, for the Profile card and the page hero
    public static AchievementStatus? NextTotalMilestone(List<AchievementStatus> statuses) =>
        statuses.FirstOrDefault(s => s.Achievement.Group == AchievementGroup.TotalDistance && !s.Unlocked);

    private static AchievementStatus Status(Achievement a, DateTime? unlockedOn, double value, string progressText)
    {
        var unlocked = unlockedOn != null;
        return new AchievementStatus(a, unlocked, unlockedOn,
            unlocked ? 1 : Math.Clamp(value / a.Km, 0, 1),
            unlocked ? $"Earned {unlockedOn!.Value.ToString("MMM d, yyyy", CultureInfo.CurrentCulture)}" : progressText);
    }

    // Date of the run that pushed the lifetime total past km
    private static DateTime? FirstCumulative(List<RunSession> ordered, double km)
    {
        double sum = 0;
        foreach (var r in ordered)
        {
            sum += r.DistanceKm;
            if (sum >= km) return r.LocalStartTime;
        }
        return null;
    }

    // Date of the run that pushed a calendar month's total past km (earliest such month)
    private static DateTime? FirstMonth(List<RunSession> ordered, double km)
    {
        DateTime? month = null;
        double sum = 0;
        foreach (var r in ordered)
        {
            var m = new DateTime(r.LocalStartTime.Year, r.LocalStartTime.Month, 1);
            if (m != month) { month = m; sum = 0; }
            sum += r.DistanceKm;
            if (sum >= km) return r.LocalStartTime;
        }
        return null;
    }
}
