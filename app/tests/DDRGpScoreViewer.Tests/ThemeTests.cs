using DDRGpScoreViewer;
using DDRGpScoreViewer.Data;
using DDRGpScoreViewer.Models;
using Xunit;

namespace DDRGpScoreViewer.Tests;

public sealed class ThemeTests
{
    [Theory]
    [InlineData(UserSettings.SystemTheme, true, UserSettings.LightTheme)]
    [InlineData(UserSettings.SystemTheme, false, UserSettings.DarkTheme)]
    [InlineData(UserSettings.SystemTheme, null, UserSettings.LightTheme)]
    [InlineData(UserSettings.LightTheme, false, UserSettings.LightTheme)]
    [InlineData(UserSettings.DarkTheme, true, UserSettings.DarkTheme)]
    [InlineData("unsupported", false, UserSettings.DarkTheme)]
    [InlineData(null, false, UserSettings.DarkTheme)]
    [InlineData("", true, UserSettings.LightTheme)]
    public void Theme_resolution_uses_system_app_mode_only_for_system_selection(
        string? requestedTheme,
        bool? appsUseLightTheme,
        string expectedTheme)
    {
        Assert.Equal(
            expectedTheme,
            ThemeManager.ResolveTheme(requestedTheme, appsUseLightTheme));
    }

    [Theory]
    [InlineData("system", "system")]
    [InlineData(" LIGHT ", "light")]
    [InlineData("Dark", "dark")]
    [InlineData("unknown", "system")]
    [InlineData("", "system")]
    [InlineData(null, "system")]
    public void Theme_selection_normalizes_saved_values(string? input, string expected) =>
        Assert.Equal(expected, UserSettings.NormalizeTheme(input));

    [Theory]
    [InlineData("AAA", "AAA")]
    [InlineData("AA+", "AA")]
    [InlineData("AA", "AA")]
    [InlineData("AA-", "AA")]
    [InlineData("A+", "A")]
    [InlineData("A", "A")]
    [InlineData("A-", "A")]
    [InlineData("B+", "B")]
    [InlineData("B", "B")]
    [InlineData("B-", "B")]
    [InlineData("C+", "C")]
    [InlineData("C", "C")]
    [InlineData("C-", "C")]
    [InlineData("D+", "D")]
    [InlineData("D", "D")]
    [InlineData("E", "E")]
    [InlineData("", "Neutral")]
    public void Rank_color_group_is_shared_by_bests_and_history(string rank, string expected)
    {
        Assert.Equal(expected, (Best with { Rank = rank }).RankBadgeGroup);
        Assert.Equal(expected, (Play with { Rank = rank }).RankBadgeGroup);
    }

    [Theory]
    [InlineData("MFC", "Mfc", "MFC")]
    [InlineData("PFC", "Pfc", "PFC")]
    [InlineData("GFC", "Gfc", "GFC")]
    [InlineData("FC", "Fc", "FC")]
    [InlineData("FULL COMBO", "Fc", "FC")]
    [InlineData("CLEAR", "Clear", "CLEAR")]
    [InlineData("FAILED", "Failed", "FAILED")]
    public void Clear_color_group_and_label_are_shared_by_bests_and_history(string clear, string group, string label)
    {
        var best = Best with { ClearType = clear };
        var play = Play with { ClearType = clear };
        Assert.Equal((group, label), (best.ClearBadgeGroup, best.ClearDisplay));
        Assert.Equal((group, label), (play.ClearBadgeGroup, play.ClearDisplay));
    }

    [Theory]
    [InlineData("I", "I")]
    [InlineData("II", "II")]
    [InlineData("III", "III")]
    [InlineData("IV", "IV")]
    [InlineData("V", "V")]
    [InlineData("VI", "VI")]
    [InlineData("VII", "VII")]
    [InlineData("VIII", "VIII")]
    [InlineData("IX", "IX")]
    [InlineData("EX", "EX")]
    [InlineData(null, "None")]
    public void Flare_color_group_is_shared_by_bests_and_history(string? flare, string expected)
    {
        Assert.Equal(expected, (Best with { FlareRank = flare }).FlareBadgeGroup);
        var play = Play with { FlareRank = flare };
        Assert.Equal(expected, play.FlareBadgeGroup);
        Assert.Equal(flare != null, new HomePlayItem(play, null, null).HasFlare);
    }

    [Theory]
    [InlineData("D", 540000, "CLEAR", "D+", 550000)]
    [InlineData("AA", 920000, "CLEAR", "AA+", 950000)]
    [InlineData("AA+", 950000, "CLEAR", "AAA", 990000)]
    [InlineData("E", 540000, "CLEAR", null, 0)]
    [InlineData("AA", 920000, "FAILED", null, 0)]
    [InlineData("AAA", 990000, "CLEAR", null, 0)]
    public void Home_goal_matches_marker(string rank, int score, string clear, string? target, int boundary)
    {
        var item = new HomePlayItem(Play with { Rank = rank, Score = score, ClearType = clear }, null, null);
        Assert.Equal(target != null, item.HasScoreGoal);
        Assert.Equal(boundary, item.GoalMarkerStart.Value);
        Assert.Equal(1_000_000 - boundary, item.GoalMarkerEnd.Value);
        var expected = target == null ? Localization.Get(rank == "AAA" ? "AAA到達" : "次はクリア")
            : Localization.Format("{0} {1:N0} まであと {2:N0}", target, boundary, boundary - score);
        Assert.Equal(expected, item.ScoreGoalDisplay);
    }

    [Theory]
    [InlineData("A20 PL US")]
    [InlineData("DanceDanceRevolution A20 PL US")]
    [InlineData("DanceDanceRevolution A20 PLUS")]
    public void Chart_detail_displays_canonical_version(string version)
    {
        var chart = Best with { Version = version };
        Assert.Equal("DanceDanceRevolution A20 PLUS", chart.DetailVersionDisplay);
        Assert.Equal(version, chart.Version);
    }

    private static readonly ChartBestItem Best = new("song", "chart", "Title", "SINGLE", "EXPERT",
        17, 990_000, 1250, "", 1, false);

    private static readonly PlayHistoryItem Play = new("play", "", "", "song", "chart", "Title", "SINGLE",
        "EXPERT", 17, 990_000, 1250, "", "", null, 0, 0, 0, 0, 0, 0, null, null, "manual", false);
}
