using System.Collections.Specialized;
using DDRGpScoreViewer.Data;
using DDRGpScoreViewer.Diagnostics;
using DDRGpScoreViewer.Models;
using DDRGpScoreViewer.ViewModels;
using Xunit;

namespace DDRGpScoreViewer.Tests;

public sealed class MainViewModelTests
{
    [Fact]
    public void Home_history_handoff_loads_the_target_into_the_existing_play_collection()
    {
        using var fixture = new DatabaseFixture();
        var repository = new ScoreViewerRepository();
        var date = DateTimeOffset.Parse("2026-11-28T12:00:00+09:00");
        for (var i = 0; i <= ScoreViewerRepository.RecentPlayPageSize; i++)
        {
            fixture.AddPlay($"play-{i}", date.AddMinutes(i).ToString("O"), 990_000, 1200);
        }

        var viewModel = new MainViewModel(repository);
        viewModel.Load(fixture.ScorePath, fixture.MasterPath, fixture.CatalogPath, persist: false);
        var olderPlay = Assert.Single(repository.LoadRecentPlays(
            fixture.ScorePath, fixture.MasterPath, ScoreViewerRepository.RecentPlayPageSize, 1));
        Assert.DoesNotContain(viewModel.Plays, play => play.PlayId == olderPlay.PlayId);

        Assert.True(viewModel.SelectHistoryPlayFromHome(new HomePlayItem(olderPlay, null, null)));

        Assert.Same(viewModel.Plays.Last(), viewModel.SelectedPlay);
        Assert.Equal("play-0", viewModel.SelectedPlay?.PlayId);
        Assert.Equal(MainViewModel.NavigationOrigin.Home, viewModel.BackOrigin);
        viewModel.ClearNavigationOrigin();
        Assert.Equal(MainViewModel.NavigationOrigin.None, viewModel.BackOrigin);
        Assert.Equal("play-0", viewModel.SelectedPlay?.PlayId);
    }

    [Fact]
    public void History_chart_uses_the_selected_play_and_keeps_the_history_origin()
    {
        using var fixture = new DatabaseFixture();
        fixture.AddMasterSongAndChart("another-song", "A different chart", "Artist", "another-chart",
            playStyle: "DOUBLE", difficulty: "CHALLENGE", level: 19);
        fixture.AddPlay("newer", "2026-11-28T12:00:00+09:00", 950_000, 1200);
        fixture.AddPlay("older", "2026-11-28T11:00:00+09:00", 914_500, 1000,
            "another-song", "another-chart");
        var viewModel = new MainViewModel(new ScoreViewerRepository());
        viewModel.Load(fixture.ScorePath, fixture.MasterPath, fixture.CatalogPath, persist: false);
        viewModel.SelectedPlay = null;
        Assert.False(viewModel.OpenSelectedHistoryChart());

        var play = viewModel.Plays.Last();
        Assert.True(viewModel.SelectHistoryPlayFromHome(new HomePlayItem(play, null, null)));
        Assert.Equal("SINGLE", viewModel.BestPlayStyleFilter);
        Assert.True(viewModel.OpenSelectedHistoryChart());
        Assert.Equal(MainViewModel.NavigationOrigin.PlayHistory, viewModel.BackOrigin);
        Assert.Equal("another-chart", viewModel.ChartDetailChart?.ChartId);
        Assert.Equal("older", Assert.Single(viewModel.ChartDetailHistory).Play.PlayId);
        Assert.Null(viewModel.SelectedChartBest);

        viewModel.ReturnToHistory();
        Assert.Equal(MainViewModel.NavigationOrigin.Home, viewModel.BackOrigin);
        Assert.Same(play, viewModel.SelectedPlay);
        Assert.Equal("SINGLE", viewModel.BestPlayStyleFilter);
    }

    [Fact]
    public void Load_projects_home_summary_recent_plays_and_best_updates()
    {
        using var fixture = new DatabaseFixture();
        var now = HomeDisplayPeriod.From(DateTimeOffset.Now).Start.AddHours(5);
        fixture.AddPlay("first", now.AddMinutes(-60).ToString("O"), 900_000, 1_000);
        fixture.AddPlay("score-update", now.AddMinutes(-50).ToString("O"), 950_000, 1_100);
        fixture.AddPlay("ex-update", now.AddMinutes(-40).ToString("O"), 940_000, 1_200);
        fixture.AddPlay("lower", now.AddMinutes(-30).ToString("O"), 930_000, 1_150);
        fixture.AddPlay("tie", now.AddMinutes(-20).ToString("O"), 950_000, 1_200);
        fixture.AddPlay("latest", now.AddMinutes(-10).ToString("O"), 960_000, 1_250);
        fixture.ExecuteScoreSql(
            "UPDATE plays SET created_at = '" +
            DateTimeOffset.UtcNow.ToString("O") +
            "'; " +
            "UPDATE plays SET clear_type = 'FC' WHERE play_id IN ('score-update', 'latest'); " +
            "UPDATE plays SET clear_type = 'PFC' WHERE play_id = 'ex-update';");

        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: new MemoryUserSettingsStore(null));
        viewModel.Load(fixture.ScorePath, fixture.MasterPath, persist: false);

        Assert.Equal(6, viewModel.HomeTodayPlayCount);
        Assert.Equal("2,958", viewModel.HomeTodayTotalNotesDisplay);
        Assert.Equal("—", viewModel.HomeTodayCaloriesDisplay);
        Assert.Contains("プレー数：6", viewModel.HomeTodaySummaryCopyText);
        Assert.Contains("総ノーツ数：2,958", viewModel.HomeTodaySummaryCopyText);
        Assert.Contains("消費カロリー：—", viewModel.HomeTodaySummaryCopyText);
        Assert.Equal("latest", viewModel.HomeLatestPlay?.Play.PlayId);
        Assert.Equal(5, viewModel.HomeRecentPlays.Count);
        Assert.Equal(
            ["tie", "lower", "ex-update", "score-update", "first"],
            viewModel.HomeRecentPlays.Select(play => play.Play.PlayId));
        Assert.Equal("1,250", viewModel.Plays[0].ExScoreDisplay);
        Assert.Equal(3, viewModel.HomeBestUpdates.Count);
        Assert.Equal(
            ["latest", "ex-update", "score-update"],
            viewModel.HomeBestUpdates.Select(play => play.Play.PlayId));

        Assert.NotNull(viewModel.HomeLatestPlay);
        var latest = viewModel.HomeLatestPlay!;
        Assert.Equal(950_000, latest.PreviousScore);
        Assert.Equal(1_200, latest.PreviousExScore);
        Assert.Equal("1,250", latest.ExScoreDisplay);
        Assert.Equal("Up", latest.ScoreBestDeltaGroup);
        Assert.Equal("Up", latest.ExScoreBestDeltaGroup);

        var first = viewModel.HomeRecentPlays.Single(play => play.Play.PlayId == "first");
        Assert.Equal("1,000", first.ExScoreDisplay);
        Assert.Equal("First", first.ScoreBestDeltaGroup);
        Assert.Equal("初プレー", first.ScoreBestDeltaDisplay);
    }

    [Fact]
    public void Load_projects_unplayed_master_charts_when_score_db_has_no_plays()
    {
        using var fixture = new DatabaseFixture();
        fixture.AddMasterSongAndChart(
            "song-unplayed",
            "UNPLAYED SONG",
            "Artist",
            "chart-unplayed",
            version: "DDR WORLD");

        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: new MemoryUserSettingsStore(null));
        viewModel.Load(fixture.ScorePath, fixture.MasterPath, persist: false);
        viewModel.BestBrowseMode = UserSettings.TitleBrowseMode;

        Assert.Empty(viewModel.Plays);
        Assert.Equal(0, viewModel.HomeTodayPlayCount);
        Assert.Equal("—", viewModel.HomeTodayTotalNotesDisplay);
        Assert.Equal("—", viewModel.HomeTodayCaloriesDisplay);
        Assert.Contains("プレー数：0", viewModel.HomeTodaySummaryCopyText);
        Assert.Contains("総ノーツ数：—", viewModel.HomeTodaySummaryCopyText);
        Assert.Contains("消費カロリー：—", viewModel.HomeTodaySummaryCopyText);
        Assert.Equal(2, viewModel.ChartBestTotalCount);
        Assert.All(viewModel.ChartBests, item => Assert.False(item.IsPlayed));
        Assert.Contains(viewModel.ChartBests, item => item.ChartId == "chart-1");
        Assert.Contains(viewModel.ChartBests, item => item.ChartId == "chart-unplayed");
        Assert.True(viewModel.HasData);
        Assert.Equal(System.Windows.Visibility.Visible, viewModel.DataVisibility);
        Assert.Equal(System.Windows.Visibility.Collapsed, viewModel.StatusVisibility);
    }

    [Fact]
    public void RefreshHome_reloads_saved_plays_when_the_0700_period_changes()
    {
        using var fixture = new DatabaseFixture();
        fixture.AddPlay(
            "current-period",
            LocalTime(2026, 8, 14, 7).ToString("O"),
            900_000,
            1_000,
            ok: 4,
            calories: 10.5);
        fixture.AddPlay(
            "next-period",
            LocalTime(2026, 8, 15, 7).ToString("O"),
            910_000,
            1_100,
            ok: 6,
            calories: 20.25);

        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: new MemoryUserSettingsStore(null));
        viewModel.Load(fixture.ScorePath, fixture.MasterPath, persist: false);

        viewModel.RefreshHome(
            LocalTime(2026, 8, 15, 6, 59, 59),
            forceRefresh: true);
        Assert.Equal("2026/08/14", viewModel.HomeTodayDateDisplay);
        Assert.Equal(1, viewModel.HomeTodayPlayCount);
        Assert.Equal("497", viewModel.HomeTodayTotalNotesDisplay);
        Assert.Equal("10.5 kcal", viewModel.HomeTodayCaloriesDisplay);

        viewModel.RefreshHome(LocalTime(2026, 8, 15, 7));
        Assert.Equal("2026/08/15", viewModel.HomeTodayDateDisplay);
        Assert.Equal(1, viewModel.HomeTodayPlayCount);
        Assert.Equal("499", viewModel.HomeTodayTotalNotesDisplay);
        Assert.Equal("20.3 kcal", viewModel.HomeTodayCaloriesDisplay);

        var reloadedViewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: new MemoryUserSettingsStore(null));
        reloadedViewModel.Load(fixture.ScorePath, fixture.MasterPath, persist: false);
        reloadedViewModel.RefreshHome(
            LocalTime(2026, 8, 15, 7),
            forceRefresh: true);
        Assert.Equal(viewModel.HomeTodaySummary, reloadedViewModel.HomeTodaySummary);
    }

    [Fact]
    public void Chart_detail_uses_only_the_selected_chart_and_supports_unplayed_charts()
    {
        using var fixture = new DatabaseFixture();
        fixture.AddMasterSongAndChart(
            "song-unplayed",
            "UNPLAYED SONG",
            "Artist",
            "chart-unplayed",
            difficulty: "BEGINNER",
            level: 3,
            version: "DDR WORLD");
        fixture.AddPlay("first", "2026-07-10T10:00:00+00:00", 900_000, 1_000);
        fixture.AddPlay("score-best", "2026-07-11T10:00:00+00:00", 950_000, 1_100);
        fixture.AddPlay("ex-best", "2026-07-12T10:00:00+00:00", 940_000, 1_300);
        fixture.ExecuteScoreSql(
            "UPDATE plays SET rank = 'AA+', clear_type = 'FC', flare_rank = 'IX' " +
            "WHERE play_id = 'score-best'; " +
            "UPDATE plays SET rank = 'B', clear_type = 'PFC', flare_rank = 'VI' " +
            "WHERE play_id = 'ex-best';");

        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: new MemoryUserSettingsStore(null));
        viewModel.Load(fixture.ScorePath, fixture.MasterPath, persist: false);
        viewModel.BestBrowseMode = UserSettings.TitleBrowseMode;

        var requested = new List<string>();
        viewModel.ChartBestSelectionRequested += chart => requested.Add(chart.ChartId);
        var playedChart = viewModel.ChartBests.Single(item => item.ChartId == "chart-1");
        viewModel.SelectChartBest(playedChart);
        viewModel.SelectChartBest(playedChart);

        Assert.Equal(["chart-1", "chart-1"], requested);
        Assert.Equal("MAX 300", viewModel.ChartDetailSongTitle);
        Assert.Equal("950,000", viewModel.ChartDetailBestScoreDisplay);
        Assert.Equal("1,300", viewModel.ChartDetailBestExScoreDisplay);
        Assert.Equal("AA+", viewModel.ChartDetailRankDisplay);
        Assert.Equal("FC", viewModel.ChartDetailClearDisplay);
        Assert.Equal("IX", viewModel.ChartDetailFlareRankDisplay);
        Assert.Equal("3回", viewModel.ChartDetailPlayCountDisplay);
        Assert.Equal("2回", viewModel.ChartDetailFullComboCountDisplay);
        Assert.Equal(
            ["ex-best", "score-best", "first"],
            viewModel.ChartDetailHistory.Select(play => play.Play.PlayId));
        Assert.Equal(
            ["first", "score-best", "ex-best"],
            viewModel.ChartDetailAllPlayPoints.Select(play => play.Play.PlayId));
        Assert.Equal(
            ["first", "score-best"],
            viewModel.ChartDetailBestPlayPoints.Select(play => play.Play.PlayId));
        Assert.Equal("↓ -10,000", viewModel.ChartDetailLatestPlay?.ScoreBestDeltaDisplay);
        Assert.Equal("↑ +200", viewModel.ChartDetailLatestPlay?.ExScoreBestDeltaDisplay);
        Assert.Contains("2026/07/11", viewModel.ChartDetailScoreBestAtDisplay);
        Assert.Contains("2026/07/12", viewModel.ChartDetailExScoreBestAtDisplay);

        viewModel.SetChartDetailGraphMode("自己ベスト推移");
        Assert.Equal(MainViewModel.ChartDetailBestProgressionMode, viewModel.ChartDetailGraphMode);
        Assert.Equal(
            ["first", "score-best"],
            viewModel.ChartDetailGraphPlays.Select(play => play.Play.PlayId));

        viewModel.SelectChartBest(viewModel.ChartBests.Single(item => item.ChartId == "chart-unplayed"));

        Assert.Equal("UNPLAYED SONG", viewModel.ChartDetailSongTitle);
        Assert.Equal("—", viewModel.ChartDetailBestScoreDisplay);
        Assert.Equal("—", viewModel.ChartDetailBestExScoreDisplay);
        Assert.Equal("—", viewModel.ChartDetailRankDisplay);
        Assert.Equal("—", viewModel.ChartDetailClearDisplay);
        Assert.Equal("—", viewModel.ChartDetailFlareRankDisplay);
        Assert.Empty(viewModel.ChartDetailHistory);
        Assert.Empty(viewModel.ChartDetailGraphPlays);
        Assert.Equal("0回", viewModel.ChartDetailPlayCountDisplay);
        Assert.Equal(
            System.Windows.Visibility.Visible,
            viewModel.ChartDetailEmptyVisibility);
        Assert.Equal(System.Windows.Visibility.Collapsed, viewModel.ChartDetailRankBadgeVisibility);
        Assert.Equal(System.Windows.Visibility.Collapsed, viewModel.ChartDetailClearBadgeVisibility);
        Assert.Equal(System.Windows.Visibility.Collapsed, viewModel.ChartDetailFlareBadgeVisibility);
    }

    [Fact]
    public void Load_and_explicit_page_requests_keep_recent_history_and_detail_history_incremental()
    {
        using var fixture = new DatabaseFixture();
        var start = DateTimeOffset.Parse("2026-01-01T00:00:00+00:00");
        for (var index = 0; index < 101; index++)
        {
            fixture.AddPlay(
                $"play-{index:000}",
                start.AddMinutes(index).ToString("O"),
                800_000 + index * 10,
                1_000 + index);
        }
        fixture.ExecuteScoreSql("UPDATE plays SET clear_type = 'FC';");

        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: new MemoryUserSettingsStore(null));
        viewModel.Load(fixture.ScorePath, fixture.MasterPath, persist: false);
        viewModel.BestBrowseMode = UserSettings.TitleBrowseMode;

        Assert.Equal(50, viewModel.Plays.Count);
        Assert.Equal(101, viewModel.RecentPlayTotalCount);
        Assert.True(viewModel.CanLoadMorePlays);
        Assert.Equal("play-100", viewModel.Plays[0].PlayId);
        Assert.Equal("play-100", viewModel.HomeLatestPlay?.Play.PlayId);
        Assert.Equal(101, Assert.Single(viewModel.ChartBests).PlayCount);
        Assert.Equal(801_000, Assert.Single(viewModel.ChartBests).BestScore);
        Assert.Equal("101件", viewModel.DataManagementPlayCountDisplay);

        viewModel.LoadMorePlays();
        Assert.Equal(100, viewModel.Plays.Count);
        Assert.True(viewModel.CanLoadMorePlays);
        viewModel.LoadMorePlays();
        Assert.Equal(101, viewModel.Plays.Count);
        Assert.False(viewModel.CanLoadMorePlays);
        viewModel.LoadMorePlays();
        Assert.Equal(101, viewModel.Plays.Count);

        viewModel.SelectChartBest(Assert.Single(viewModel.ChartBests));
        Assert.Equal(10, viewModel.ChartDetailHistory.Count);
        Assert.Equal(101, viewModel.ChartDetailTotalCount);
        Assert.Equal("101回", viewModel.ChartDetailPlayCountDisplay);
        Assert.Equal("101回", viewModel.ChartDetailFullComboCountDisplay);
        Assert.Equal(100, viewModel.ChartDetailAllPlayPoints.Count);
        Assert.Equal("10 / 101プレー", viewModel.ChartDetailHistoryLoadMoreHintDisplay);
        var latest = viewModel.ChartDetailLatestPlay;
        viewModel.SetChartDetailGraphMode(MainViewModel.ChartDetailBestProgressionMode);
        Assert.Same(latest, viewModel.ChartDetailLatestPlay);
        Assert.Equal(10, viewModel.ChartDetailHistory.Count);

        viewModel.LoadMoreChartDetailHistory();
        Assert.Equal(20, viewModel.ChartDetailHistory.Count);
        for (var request = 0;
             request < 20 && viewModel.CanLoadMoreChartDetailHistory;
             request++)
        {
            viewModel.LoadMoreChartDetailHistory();
        }

        Assert.Equal(101, viewModel.ChartDetailHistory.Count);
        Assert.Equal("101 / 101プレー", viewModel.ChartDetailHistoryLoadMoreHintDisplay);
        Assert.False(viewModel.CanLoadMoreChartDetailHistory);
        Assert.Equal(
            System.Windows.Visibility.Collapsed,
            viewModel.ChartDetailLoadMoreVisibility);
    }

    [Fact]
    public void Selecting_chart_detail_does_not_reset_the_best_list_state()
    {
        using var fixture = new DatabaseFixture();
        for (var index = 2; index <= 61; index++)
        {
            var songId = $"song-{index}";
            var chartId = $"chart-{index}";
            fixture.AddMasterSongAndChart(
                songId,
                $"SONG {index:00}",
                "Artist",
                chartId,
                difficulty: "EXPERT",
                level: 17,
                version: "DDR WORLD");
            fixture.AddPlay(
                $"play-{index}",
                DateTimeOffset.UtcNow.AddMinutes(-index).ToString("O"),
                800_000 + index * 1_000,
                1_000 + index,
                songId,
                chartId);
        }

        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: new MemoryUserSettingsStore(null));
        viewModel.Load(fixture.ScorePath, fixture.MasterPath, persist: false);
        viewModel.LoadMoreChartBests();
        viewModel.BestBrowseMode = UserSettings.LevelBrowseMode;
        viewModel.BestLevelFilter = "level_17";
        viewModel.BestSortFilter = "曲名（昇順）";
        viewModel.LoadMoreChartBests();

        var displayedCount = viewModel.ChartBestDisplayedCount;
        var selected = viewModel.ChartBests[10];
        viewModel.SelectChartBest(selected);

        Assert.Equal(UserSettings.LevelBrowseMode, viewModel.BestBrowseMode);
        Assert.Equal("level_17", viewModel.BestLevelFilter);
        Assert.Equal(MainViewModel.BestSortTitleAscending, viewModel.BestSortFilter);
        Assert.Equal(displayedCount, viewModel.ChartBestDisplayedCount);
        Assert.Equal(displayedCount, viewModel.ChartBests.Count);
        Assert.Equal(selected.ChartId, viewModel.SelectedChartBest?.ChartId);
    }

#if DEBUG
    [Fact]
    public async Task SaveAndReloadAsync_reflects_only_committed_saved_play()
    {
        using var fixture = new DatabaseFixture();
        var runner = new StubWorkflowRunner((_, databasePath) =>
        {
            Assert.Equal(fixture.ScorePath, databasePath);
            fixture.AddPlay("saved-by-workflow", "2026-07-13T12:00:00+00:00", 999_000, 2_600);
            return Result("saved", playId: "saved-by-workflow", written: true);
        });
        var viewModel = new MainViewModel(new ScoreViewerRepository(), runner);
        viewModel.BestBrowseMode = UserSettings.TitleBrowseMode;

        await viewModel.SaveAndReloadAsync("workflow.json", fixture.ScorePath, fixture.MasterPath);

        Assert.Equal("プレーを保存しました", viewModel.SaveStatusTitle);
        Assert.Equal("saved-by-workflow", Assert.Single(viewModel.Plays).PlayId);
        Assert.Single(viewModel.ChartBests);
        Assert.True(viewModel.HasData);
    }

    [Fact]
    public async Task SaveAndReloadAsync_preserves_selected_chart_detail_and_refreshes_it()
    {
        using var fixture = new DatabaseFixture();
        for (var index = 2; index <= 61; index++)
        {
            fixture.AddMasterSongAndChart(
                $"song-{index}",
                $"SONG {index:00}",
                "Artist",
                $"chart-{index}");
        }
        fixture.AddPlay("before-save", "2026-07-13T10:00:00+00:00", 900_000, 1_000);
        var runner = new StubWorkflowRunner((_, databasePath) =>
        {
            Assert.Equal(fixture.ScorePath, databasePath);
            fixture.AddPlay("after-save", "2026-07-13T12:00:00+00:00", 950_000, 1_200);
            return Result("saved", playId: "after-save", written: true);
        });
        var viewModel = new MainViewModel(new ScoreViewerRepository(), runner);
        viewModel.Load(fixture.ScorePath, fixture.MasterPath, persist: false);
        viewModel.BestBrowseMode = UserSettings.TitleBrowseMode;
        viewModel.LoadMoreChartBests();
        viewModel.SelectChartBest(
            viewModel.ChartBests.Single(item => item.ChartId == "chart-1"));
        var displayedCount = viewModel.ChartBestDisplayedCount;

        Assert.Equal("before-save", viewModel.ChartDetailLatestPlay?.Play.PlayId);
        Assert.Equal(61, displayedCount);

        await viewModel.SaveAndReloadAsync("workflow.json", fixture.ScorePath, fixture.MasterPath);

        Assert.Equal("chart-1", viewModel.SelectedChartBest?.ChartId);
        Assert.Equal(displayedCount, viewModel.ChartBestDisplayedCount);
        Assert.Equal(displayedCount, viewModel.ChartBests.Count);
        Assert.Equal("after-save", viewModel.ChartDetailLatestPlay?.Play.PlayId);
        Assert.Equal("950,000", viewModel.ChartDetailBestScoreDisplay);
        Assert.Equal("2回", viewModel.ChartDetailPlayCountDisplay);
        Assert.Contains(
            viewModel.ChartDetailHistory,
            play => play.Play.PlayId == "after-save");
    }

    [Theory]
    [InlineData("excluded", "保存対象外です")]
    [InlineData("duplicate", "重複するプレーです")]
    [InlineData("unresolved", "正式保存値が未解決です")]
    [InlineData("invalid", "workflow入力が不正です")]
    [InlineData("db_rejected", "保存先DBを使用できません")]
    [InlineData("artifact_created_db_failed", "DB保存に失敗しました")]
    public async Task SaveAndReloadAsync_maps_non_saved_status_without_readback(
        string status,
        string expectedTitle)
    {
        using var fixture = new DatabaseFixture();
        var runner = new StubWorkflowRunner((_, _) => Result(status));
        var viewModel = new MainViewModel(new ScoreViewerRepository(), runner);

        await viewModel.SaveAndReloadAsync("workflow.json", "missing.sqlite", fixture.MasterPath);

        Assert.Equal(expectedTitle, viewModel.SaveStatusTitle);
        Assert.Empty(viewModel.Plays);
        Assert.False(viewModel.HasData);
    }

    [Fact]
    public async Task SaveAndReloadAsync_rejects_missing_master_before_starting_workflow()
    {
        var runner = new StubWorkflowRunner((_, _) =>
            throw new InvalidOperationException("workflow must not start"));
        var viewModel = new MainViewModel(new ScoreViewerRepository(), runner);

        await viewModel.SaveAndReloadAsync(
            "workflow.json",
            "missing.sqlite",
            "missing-master.sqlite");

        Assert.Equal(0, runner.CallCount);
        Assert.Equal(MasterDatabaseStatus.Missing, viewModel.MasterDatabaseStatus);
        Assert.Contains("保存を開始しません", viewModel.SaveStatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveAndReloadAsync_rejects_missing_jacket_catalog_before_starting_workflow()
    {
        using var fixture = new DatabaseFixture();
        var runner = new StubWorkflowRunner((_, _) =>
            throw new InvalidOperationException("workflow must not start"));
        var viewModel = new MainViewModel(new ScoreViewerRepository(), runner);

        await viewModel.SaveAndReloadAsync(
            "workflow.json",
            fixture.ScorePath,
            fixture.MasterPath,
            Path.Combine(fixture.DirectoryPath, "missing-catalog.sqlite"));

        Assert.Equal(0, runner.CallCount);
        Assert.Equal(MasterDatabaseStatus.Compatible, viewModel.MasterDatabaseStatus);
        Assert.Equal(MasterDatabaseStatus.Missing, viewModel.CatalogDatabaseStatus);
        Assert.Contains("解析・正式保存を開始しません", viewModel.SaveStatusMessage, StringComparison.Ordinal);
    }
#endif

    [Fact]
    public void RestoreSavedPaths_ignores_arbitrary_saved_paths_even_in_the_same_environment()
    {
        using var fixture = new DatabaseFixture();
        var store = new MemoryViewerPathStore(new ViewerPathSelection(
            fixture.ScorePath,
            fixture.MasterPath,
            fixture.CatalogPath,
            ViewerDatabaseEnvironment.Development));
        var defaults = ViewerDatabasePaths.ForDevelopment(
            Path.Combine(fixture.DirectoryPath, "configured-root"));
        var first = new MainViewModel(
            new ScoreViewerRepository(),
            new StubWorkflowRunner((_, _) => Result("excluded")),
            pathStore: store,
            defaultDatabasePaths: defaults);
        first.RestoreSavedPaths();

        Assert.Equal(defaults.ScoreDatabasePath, first.ScoreDatabasePath);
        Assert.Equal(defaults.MasterDatabasePath, first.MasterDatabasePath);
        Assert.Equal(defaults.JacketCatalogDatabasePath, first.CatalogDatabasePath);
        Assert.Equal(MasterDatabaseStatus.Missing, first.MasterDatabaseStatus);
        Assert.Equal(MasterDatabaseStatus.Missing, first.CatalogDatabaseStatus);
        Assert.False(first.HasData);
        Assert.Contains("既定DBだけを使用", first.SaveStatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void RestoreSavedPaths_reuses_only_environment_defaults_and_revalidates_them_without_writing()
    {
        using var fixture = new DatabaseFixture();
        fixture.AddPlay("existing", "2026-07-13T12:00:00+00:00", 999_000, 2_600);
        var store = new MemoryViewerPathStore(new ViewerPathSelection(
            fixture.ScorePath,
            fixture.MasterPath,
            fixture.CatalogPath,
            ViewerDatabaseEnvironment.Development));
        var paths = ConfiguredPaths(fixture);
        var scoreHashBefore = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(fixture.ScorePath)));

        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            new StubWorkflowRunner((_, _) => Result("excluded")),
            pathStore: store,
            defaultDatabasePaths: paths);
        viewModel.RestoreSavedPaths();

        Assert.Equal(MasterDatabaseStatus.Compatible, viewModel.MasterDatabaseStatus);
        Assert.Equal(MasterDatabaseStatus.Compatible, viewModel.CatalogDatabaseStatus);
        Assert.Equal(fixture.CatalogPath, viewModel.CatalogDatabasePath);
        Assert.Equal("existing", Assert.Single(viewModel.Plays).PlayId);
        Assert.Equal(
            scoreHashBefore,
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(fixture.ScorePath))));

        fixture.ExecuteMasterSql("DROP TABLE charts;");
        var restarted = new MainViewModel(
            new ScoreViewerRepository(),
            new StubWorkflowRunner((_, _) => Result("excluded")),
            pathStore: store,
            defaultDatabasePaths: paths);
        restarted.RestoreSavedPaths();

        Assert.Equal(MasterDatabaseStatus.Incompatible, restarted.MasterDatabaseStatus);
        Assert.False(restarted.HasData);
        Assert.Equal(MonitoringResultSummary.Empty, restarted.MonitoringResults);
        Assert.Equal("データを読み込めませんでした", restarted.StatusTitle);
        Assert.Equal("アプリを再起動してください。解決しない場合は再インストールをお試しください。", restarted.StatusMessage);
    }

    [Fact]
    public void RestoreSavedPaths_does_not_implicitly_restore_a_path_from_the_other_environment()
    {
        using var fixture = new DatabaseFixture();
        var defaults = ViewerDatabasePaths.ForDevelopment(
            Path.Combine(fixture.DirectoryPath, "development-checkout"));
        var store = new MemoryViewerPathStore(new ViewerPathSelection(
            fixture.ScorePath,
            fixture.MasterPath,
            fixture.CatalogPath,
            ViewerDatabaseEnvironment.Production));
        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            new StubWorkflowRunner((_, _) => Result("excluded")),
            pathStore: store,
            defaultDatabasePaths: defaults);

        viewModel.RestoreSavedPaths();

        Assert.Equal(defaults.MasterDatabasePath, viewModel.MasterDatabasePath);
        Assert.Equal(defaults.JacketCatalogDatabasePath, viewModel.CatalogDatabasePath);
        Assert.Equal(MasterDatabaseStatus.Missing, viewModel.MasterDatabaseStatus);
        Assert.False(viewModel.HasData);
    }

    [Fact]
    public void RestoreSavedPaths_initializes_missing_fixed_score_db_and_loads_empty_state()
    {
        using var fixture = new DatabaseFixture();
        var paths = ConfiguredPaths(fixture) with
        {
            ScoreDatabasePath = Path.Combine(fixture.DirectoryPath, "initialized-score.sqlite"),
        };
        var initializer = new StubScoreDatabaseInitializer(path =>
        {
            Assert.Equal(paths.ScoreDatabasePath, path);
            File.Copy(fixture.ScorePath, path);
            return new ScoreDatabaseInitializationResult(
                true,
                true,
                "fixture initialized");
        });
        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            new StubWorkflowRunner((_, _) => Result("excluded")),
            pathStore: new MemoryViewerPathStore(null),
            defaultDatabasePaths: paths,
            scoreDatabaseInitializer: initializer);

        viewModel.BestBrowseMode = UserSettings.TitleBrowseMode;
        viewModel.RestoreSavedPaths();

        Assert.Equal(1, initializer.CallCount);
        Assert.True(File.Exists(paths.ScoreDatabasePath));
        Assert.Empty(viewModel.Plays);
        Assert.Contains(
            viewModel.ChartBests,
            item => item.ChartId == "chart-1" && !item.IsPlayed);
        Assert.True(viewModel.HasData);
        Assert.Equal(System.Windows.Visibility.Visible, viewModel.DataVisibility);
        Assert.Equal("まだプレーデータがありません", viewModel.StatusTitle);
        Assert.Equal(MasterDatabaseStatus.Compatible, viewModel.MasterDatabaseStatus);
        Assert.Equal(MasterDatabaseStatus.Compatible, viewModel.CatalogDatabaseStatus);
    }

    [Fact]
    public void RestoreSavedPaths_does_not_initialize_score_db_when_catalog_is_invalid()
    {
        using var fixture = new DatabaseFixture();
        var paths = ConfiguredPaths(fixture) with
        {
            JacketCatalogDatabasePath = Path.Combine(fixture.DirectoryPath, "missing-catalog.sqlite"),
            ScoreDatabasePath = Path.Combine(fixture.DirectoryPath, "not-created-score.sqlite"),
        };
        using var log = new ReleaseLog(paths.LogsDirectory);
        var initializer = new StubScoreDatabaseInitializer(
            _ => throw new InvalidOperationException("score initialization must not start"));
        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            new StubWorkflowRunner((_, _) => Result("excluded")),
            pathStore: new MemoryViewerPathStore(null),
            defaultDatabasePaths: paths,
            scoreDatabaseInitializer: initializer,
            releaseLog: log);

        viewModel.RestoreSavedPaths();

        Assert.Equal(0, initializer.CallCount);
        Assert.False(File.Exists(paths.ScoreDatabasePath));
        Assert.Equal(MasterDatabaseStatus.Compatible, viewModel.MasterDatabaseStatus);
        Assert.Equal(MasterDatabaseStatus.Missing, viewModel.CatalogDatabaseStatus);
        Assert.Equal("データを読み込めませんでした", viewModel.StatusTitle);
        Assert.Equal("アプリを再起動してください。解決しない場合は再インストールをお試しください。", viewModel.StatusMessage);
        var diagnostic = File.ReadAllText(Path.Combine(paths.LogsDirectory, "gp-score-log.log"));
        Assert.Contains("jacket参照catalog: Missing", diagnostic, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Startup_score_initializer_failure_updates_the_state_panel_and_logs_details(bool throws)
    {
        using var fixture = new DatabaseFixture();
        var paths = ConfiguredPaths(fixture);
        using var log = new ReleaseLog(paths.LogsDirectory);
        const string technicalDetail = "fixture score DB diagnostic";
        var initializer = new StubScoreDatabaseInitializer(
            _ => throws
                ? throw new InvalidOperationException(technicalDetail)
                : new ScoreDatabaseInitializationResult(false, false, technicalDetail));
        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            defaultDatabasePaths: paths,
            scoreDatabaseInitializer: initializer,
            releaseLog: log);

        Assert.Equal("記録を読み込んでいます", viewModel.StatusTitle);
        await viewModel.RestoreSavedPathsAsync();

        Assert.Equal(System.Windows.Visibility.Visible, viewModel.StatusVisibility);
        Assert.Equal("データを読み込めませんでした", viewModel.StatusTitle);
        Assert.Equal("アプリを再起動してください。解決しない場合は再インストールをお試しください。", viewModel.StatusMessage);
        var diagnostic = File.ReadAllText(Path.Combine(paths.LogsDirectory, "gp-score-log.log"));
        Assert.Contains(technicalDetail, diagnostic, StringComparison.Ordinal);
        if (throws)
        {
            Assert.Contains(nameof(InvalidOperationException), diagnostic, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Best_list_uses_exclusive_modes_and_adds_fifty_rows_at_a_time()
    {
        using var fixture = new DatabaseFixture();
        fixture.AddMasterSongAndChart(
            "song-unplayed",
            "UNPLAYED SONG",
            "Artist",
            "chart-unplayed",
            difficulty: "BEGINNER",
            level: 3,
            version: "DDR WORLD");
        fixture.AddPlay("base-play", "2026-08-01T12:00:00+00:00", 900_000, 1_000);

        for (var index = 2; index <= 61; index++)
        {
            var songId = $"song-{index}";
            var chartId = $"chart-{index}";
            fixture.AddMasterSongAndChart(
                songId,
                $"SONG {index:00}",
                "Artist",
                chartId,
                playStyle: "SINGLE",
                difficulty: index % 3 == 0 ? "EXPERT" : "BASIC",
                level: index % 19 + 1,
                version: index % 2 == 0 ? "DDR WORLD" : "DDR A3");
            fixture.AddPlay(
                $"play-{index}",
                DateTimeOffset.UtcNow.AddMinutes(-index).ToString("O"),
                800_000 + index * 1_000,
                1_000 + index,
                songId,
                chartId);
        }

        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: new MemoryUserSettingsStore(null));
        viewModel.Load(fixture.ScorePath, fixture.MasterPath, persist: false);

        viewModel.BestBrowseMode = UserSettings.TitleBrowseMode;
        Assert.Equal(50, viewModel.ChartBests.Count);
        Assert.Equal(62, viewModel.ChartBestTotalCount);
        Assert.Equal(50, viewModel.ChartBestDisplayedCount);
        Assert.True(viewModel.CanLoadMoreChartBests);

        viewModel.LoadMoreChartBests();
        Assert.Equal(62, viewModel.ChartBests.Count);
        Assert.False(viewModel.CanLoadMoreChartBests);

        viewModel.BestSongQuery = "UNPLAYED";
        Assert.Single(viewModel.ChartBests);
        Assert.Equal("UNPLAYED SONG", viewModel.ChartBests[0].SongTitle);
        Assert.Equal("表示 1〜1 / 全1譜面", viewModel.ChartBestRangeDisplay);
        Assert.Equal(1, viewModel.ChartBestDisplayedCount);

        viewModel.BestSongQuery = "";
        viewModel.BestBrowseMode = UserSettings.VersionBrowseMode;
        viewModel.BestVersionFilter = "DDR WORLD";
        Assert.All(viewModel.ChartBests, item => Assert.Equal("DDR WORLD", item.Version));
        Assert.Contains(viewModel.ChartBests, item => item.SongTitle == "UNPLAYED SONG");

        viewModel.BestBrowseMode = UserSettings.LevelBrowseMode;
        viewModel.BestLevelFilter = "Lv.17";
        Assert.All(viewModel.ChartBests, item => Assert.Equal("Lv.17", item.LevelDisplay));

        viewModel.BestBrowseMode = UserSettings.TitleBrowseMode;
        viewModel.BestSongQuery = "";
        viewModel.BestSortFilter = "曲名（昇順）";
        Assert.Equal("MAX 300", viewModel.ChartBests[0].SongTitle);
        Assert.Equal("SONG 02", viewModel.ChartBests[1].SongTitle);
        Assert.Equal(50, viewModel.ChartBestDisplayedCount);

        Assert.Equal(UserSettings.SinglePlayStyle, viewModel.BestPlayStyleFilter);
        Assert.Equal(50, viewModel.ChartBests.Count);
    }

    [Fact]
    public void Title_browse_uses_normalized_titles_and_search_aliases()
    {
        using var fixture = new DatabaseFixture();
        fixture.AddMasterSongAndChart("song_06d308e2e7cdf168", "TRUE♥LOVE", "Artist", "chart-heart");
        fixture.AddMasterSongAndChart("song-timepiece", "Timepiece phase Ⅱ", "Artist", "chart-timepiece");
        fixture.AddMasterSongAndChart("song-uber", "Übertreffen", "Artist", "chart-uber");
        fixture.AddMasterSongAndChart("song-aether", "ÆTHER", "Artist", "chart-aether");
        fixture.AddMasterSongAndChart("song-kana", "ガ", "Artist", "chart-kana");
        fixture.AddMasterSongAndChart("song-arrows", "↑↑↓↓←→←→BA", "Artist", "chart-arrows");
        fixture.ExecuteMasterSql(
            "INSERT INTO song_aliases (alias_id, song_id, alias_title) " +
            "VALUES ('alias-timepiece', 'song-timepiece', 'Timepiece phase II');");

        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: new MemoryUserSettingsStore(null));
        viewModel.Load(fixture.ScorePath, fixture.MasterPath, persist: false);
        viewModel.BestBrowseMode = UserSettings.TitleBrowseMode;

        viewModel.BestSongQuery = "TRUE LOVE";
        Assert.Equal("chart-heart", Assert.Single(viewModel.ChartBests).ChartId);
        viewModel.BestSongQuery = "Timepiece phase II";
        Assert.Equal("chart-timepiece", Assert.Single(viewModel.ChartBests).ChartId);
        viewModel.BestSongQuery = "Ubertreffen";
        Assert.Equal("chart-uber", Assert.Single(viewModel.ChartBests).ChartId);
        viewModel.BestSongQuery = "aether";
        Assert.Equal("chart-aether", Assert.Single(viewModel.ChartBests).ChartId);
        viewModel.BestSongQuery = "カ";
        Assert.Empty(viewModel.ChartBests);
        viewModel.BestSongQuery = "↑↑↓↓←→←→BA";
        Assert.Equal("chart-arrows", Assert.Single(viewModel.ChartBests).ChartId);
        viewModel.BestSongQuery = "うえうえしたした";
        Assert.Empty(viewModel.ChartBests);
    }

    [Fact]
    public void Best_progress_counts_use_cumulative_chart_level_states()
    {
        using var fixture = new DatabaseFixture();
        fixture.AddMasterSongAndChart(
            "song-world-a",
            "WORLD A",
            "Artist",
            "chart-world-a",
            level: 17,
            version: "DDR WORLD");
        fixture.AddMasterSongAndChart(
            "song-world-b",
            "WORLD B",
            "Artist",
            "chart-world-b",
            level: 17,
            version: "DDR WORLD");
        fixture.AddMasterSongAndChart(
            "song-world-missing",
            "WORLD MISSING",
            "Artist",
            "chart-world-missing",
            level: 17,
            version: "DDR WORLD");
        fixture.AddPlay(
            "play-base",
            "2026-08-01T11:00:00+00:00",
            910_000,
            1_050);
        fixture.AddPlay(
            "play-world-a",
            "2026-08-01T12:00:00+00:00",
            900_000,
            1_000,
            "song-world-a",
            "chart-world-a");
        fixture.AddPlay(
            "play-world-b-high",
            "2026-08-01T12:01:00+00:00",
            950_000,
            1_100,
            "song-world-b",
            "chart-world-b");
        fixture.AddPlay(
            "play-world-b-aaa",
            "2026-08-01T12:02:00+00:00",
            900_000,
            1_000,
            "song-world-b",
            "chart-world-b");
        fixture.ExecuteScoreSql(
            "UPDATE plays SET rank = 'AA+', clear_type = 'FC' " +
            "WHERE play_id = 'play-world-a'; " +
            "UPDATE plays SET rank = 'A', clear_type = 'CLEAR' " +
            "WHERE play_id = 'play-world-b-high'; " +
            "UPDATE plays SET rank = 'AAA', clear_type = 'PFC' " +
            "WHERE play_id = 'play-world-b-aaa';");

        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: new MemoryUserSettingsStore(null));
        viewModel.Load(fixture.ScorePath, fixture.MasterPath, persist: false);
        viewModel.BestBrowseMode = UserSettings.LevelBrowseMode;
        viewModel.BestLevelFilter = "level_17";

        Assert.Equal(4, viewModel.BestProgressTargetCount);
        Assert.Equal(3, viewModel.BestProgressRecordedCount);
        Assert.Equal(1, viewModel.BestProgressUnrecordedCount);
        Assert.Equal(3, viewModel.BestProgressClearCount);
        Assert.Equal(2, viewModel.BestProgressFullComboCount);
        Assert.Equal(2, viewModel.BestProgressAaaCount);
        Assert.Equal(1, viewModel.BestProgressAaBandCount);
        Assert.Equal(0, viewModel.BestProgressAOrLowerCount);

        viewModel.BestBrowseMode = UserSettings.VersionBrowseMode;
        viewModel.BestVersionFilter = "DDR WORLD";

        Assert.Equal(3, viewModel.BestProgressTargetCount);
        Assert.Equal(2, viewModel.BestProgressRecordedCount);
        Assert.Equal(1, viewModel.BestProgressUnrecordedCount);
        Assert.Equal(2, viewModel.BestProgressClearCount);
        Assert.Equal(2, viewModel.BestProgressFullComboCount);
        Assert.Equal(1, viewModel.BestProgressAaaCount);
        Assert.Equal(1, viewModel.BestProgressAaBandCount);
        Assert.Equal(0, viewModel.BestProgressAOrLowerCount);
    }

    [Fact]
    public void Retired_charts_do_not_count_toward_progress_and_restored_plays_still_resolve()
    {
        using var fixture = new DatabaseFixture();
        fixture.AddMasterSongAndChart("active", "Active", "", "chart-active");
        fixture.AddMasterSongAndChart("retired-played", "Retired played", "", "chart-retired-played");
        fixture.AddMasterSongAndChart("retired-unplayed", "Retired unplayed", "", "chart-retired-unplayed");
        fixture.AddPlay("played-before-retirement", "2026-08-01T10:00:00+00:00", 990_000, 1_100,
            "retired-played", "chart-retired-played");
        var backup = new PersonalScoreDataBackupService();
        var backupPath = Path.Combine(fixture.DirectoryPath, "before-retirement.json");
        Assert.True(backup.CreateBackup(fixture.ScorePath, backupPath).Succeeded);

        fixture.ExecuteMasterSql("UPDATE charts SET is_removed = 1 WHERE chart_id LIKE 'chart-retired-%';");
        Assert.True(backup.RestoreBackup(fixture.ScorePath, backupPath).Succeeded);

        var repository = new ScoreViewerRepository();
        var data = repository.Load(fixture.ScorePath, fixture.MasterPath);
        Assert.Equal(2, data.ChartCatalog.Count);
        Assert.Equal("Retired played", Assert.Single(data.Plays).SongTitle);
        var best = Assert.Single(data.ChartBests);
        Assert.Equal("chart-retired-played", best.ChartId);
        Assert.True(best.IsRemoved);
        var history = repository.LoadChartDetail(
            fixture.ScorePath, fixture.MasterPath, best.SongId, best.ChartId, 0, 10);
        Assert.Equal("played-before-retirement", Assert.Single(history.History).Play.PlayId);

        var viewModel = new MainViewModel(repository, userSettingsStore: new MemoryUserSettingsStore(null));
        viewModel.Load(fixture.ScorePath, fixture.MasterPath, persist: false);
        viewModel.BestBrowseMode = UserSettings.LevelBrowseMode;
        viewModel.BestLevelFilter = "level_17";
        Assert.Equal(2, viewModel.BestProgressTargetCount);
        Assert.Equal(0, viewModel.BestProgressRecordedCount);
        Assert.Contains(viewModel.ChartBests, chart => chart.ChartId == best.ChartId && chart.IsPlayed);
        Assert.DoesNotContain(viewModel.ChartBests, chart => chart.ChartId == "chart-retired-unplayed");

        viewModel.BestBrowseMode = UserSettings.VersionBrowseMode;
        viewModel.BestVersionFilter = UserSettings.DefaultBestVersion;
        Assert.Equal(2, viewModel.BestProgressTargetCount);
        Assert.Equal(0, viewModel.BestProgressRecordedCount);
    }

    [Fact]
    public void Best_detail_filters_narrow_each_browse_axis_without_changing_attainment_or_goals()
    {
        using var fixture = new DatabaseFixture();
        var charts = new[]
        {
            (Id: "gold", Rank: "AAA", Clear: "MFC", Score: 999_000, Difficulty: "EXPERT"),
            (Id: "plus", Rank: "AA+", Clear: "PFC", Score: 960_000, Difficulty: "EXPERT"),
            (Id: "middle", Rank: "AA", Clear: "GFC", Score: 920_000, Difficulty: "CHALLENGE"),
            (Id: "minus", Rank: "AA-", Clear: "FC", Score: 890_000, Difficulty: "EXPERT"),
            (Id: "low", Rank: "A+", Clear: "CLEAR", Score: 850_000, Difficulty: "BASIC"),
            (Id: "failed", Rank: "E", Clear: "FAILED", Score: 600_000, Difficulty: "DIFFICULT"),
            (Id: "missing-rank", Rank: "", Clear: "FAILED", Score: 500_000, Difficulty: "BEGINNER"),
        };
        foreach (var (id, rank, clear, score, difficulty) in charts)
        {
            fixture.AddMasterSongAndChart(id, $"Filter {id}", "Artist", id, difficulty: difficulty, version: "DDR WORLD");
            fixture.AddPlay(id, "2026-11-26T00:00:00Z", score, 1000, id, id);
            fixture.ExecuteScoreSql($"UPDATE plays SET rank = '{rank}', clear_type = '{clear}' WHERE play_id = '{id}';");
        }
        for (var index = 0; index < 52; index++)
        {
            fixture.AddMasterSongAndChart($"unplayed-{index}", $"Unplayed {index}", "Artist",
                $"unplayed-{index}", difficulty: "CHALLENGE", version: "DDR WORLD");
        }
        fixture.AddMasterSongAndChart("double-aa", "Double AA", "Artist", "double-aa",
            playStyle: "DOUBLE", version: "DDR WORLD");
        fixture.AddMasterSongAndChart("double-empty", "Double unplayed", "Artist", "double-empty",
            playStyle: "DOUBLE", version: "DDR WORLD");
        fixture.AddPlay("double-aa", "2026-11-26T00:00:00Z", 920_000, 850, "double-aa", "double-aa");
        fixture.ExecuteScoreSql("UPDATE plays SET rank = 'aa' WHERE play_id = 'double-aa';");
        fixture.ExecuteMasterSql("INSERT INTO song_aliases (alias_id, song_id, alias_title) VALUES ('alias-plus', 'plus', 'Mirrored name');");

        var vm = new MainViewModel(new ScoreViewerRepository(), userSettingsStore: new MemoryUserSettingsStore(null));
        vm.Load(fixture.ScorePath, fixture.MasterPath, persist: false);
        vm.BestLevelFilter = "level_17";
        vm.BestVersionFilter = "DDR WORLD";

        void AssertBands(int target, int aaa, int aa, int lower, int unrecorded)
        {
            Assert.Equal(target, vm.BestProgressTargetCount);
            Assert.Equal(aaa, vm.BestProgressAaaCount);
            Assert.Equal(aa, vm.BestProgressAaBandCount);
            Assert.Equal(lower, vm.BestProgressAOrLowerCount);
            Assert.Equal(unrecorded, vm.BestProgressUnrecordedCount);
            Assert.Equal(target, vm.BestProgressAaaCount + vm.BestProgressAaBandCount +
                                 vm.BestProgressAOrLowerCount + vm.BestProgressUnrecordedCount);
            Assert.Equal(aa, vm.BestProgressAaBandWidth.Value);
        }

        AssertBands(60, 1, 3, 3, 53);
        vm.LoadMoreChartBests();
        Assert.Equal(60, vm.ChartBestDisplayedCount);
        vm.BestPlayStatusFilter = "unplayed";
        Assert.Equal(53, vm.ChartBestTotalCount);
        Assert.Equal(50, vm.ChartBestDisplayedCount);
        Assert.All(vm.ChartBests, item => Assert.False(item.IsPlayed));
        AssertBands(60, 1, 3, 3, 53);

        vm.BestBrowseMode = UserSettings.VersionBrowseMode;
        AssertBands(59, 1, 3, 3, 52);
        vm.BestPlayStatusFilter = "played";
        vm.BestDifficultyFilter = "EXPERT";
        vm.BestRankFilter = "belowAAA";
        vm.BestClearFilter = "FC";
        Assert.Equal(["plus", "minus"], vm.ChartBests.Select(item => item.ChartId));
        Assert.Equal(4, vm.BestDetailFilterCount);
        AssertBands(59, 1, 3, 3, 52);
        vm.RemoveBestDetailFilter(nameof(MainViewModel.BestDifficultyFilter));
        Assert.Equal(["plus", "middle", "minus"], vm.ChartBests.Select(item => item.ChartId));
        Assert.Equal(3, vm.BestConditionChips.Count);

        vm.BestBrowseMode = UserSettings.TitleBrowseMode;
        vm.BestSongQuery = "mirrored";
        Assert.Equal("plus", Assert.Single(vm.ChartBests).ChartId);
        vm.BestClearFilter = "MFC";
        Assert.Empty(vm.ChartBests);
        vm.BestBrowseMode = UserSettings.GoalBrowseMode;
        Assert.Contains(vm.ChartBests, item => item.ChartId == "minus");
        Assert.DoesNotContain(vm.ChartBests, item => item.ChartId == "gold" || !item.IsPlayed);
        vm.BestRankFilter = "AAA";
        Assert.Contains(vm.ChartBests, item => item.ChartId == "minus");
        vm.BestBrowseMode = UserSettings.TitleBrowseMode;
        Assert.Empty(vm.ChartBests);
        vm.ClearBestDetailFilters();
        Assert.Empty(vm.BestConditionChips);
        Assert.Equal("plus", Assert.Single(vm.ChartBests).ChartId);

        vm.BestBrowseMode = UserSettings.VersionBrowseMode;
        vm.BestRankFilter = "AA";
        Assert.Equal(["plus", "middle", "minus"], vm.ChartBests.Select(item => item.ChartId));
        vm.BestRankFilter = "A";
        vm.BestClearFilter = "FAILED";
        Assert.Equal(["failed", "missing-rank"], vm.ChartBests.Select(item => item.ChartId));
        vm.BestClearFilter = "CLEAR";
        Assert.Equal("low", Assert.Single(vm.ChartBests).ChartId);
        vm.BestRankFilter = "";
        vm.BestClearFilter = "PFC";
        Assert.Equal(["gold", "plus"], vm.ChartBests.Select(item => item.ChartId));
        vm.BestClearFilter = "MFC";
        vm.BestRankFilter = "AAA";
        Assert.Equal("gold", Assert.Single(vm.ChartBests).ChartId);

        vm.ClearBestDetailFilters();
        Assert.Equal(50, vm.ChartBestDisplayedCount);
        AssertBands(59, 1, 3, 3, 52);
        vm.BestPlayStyleFilter = "DOUBLE";
        AssertBands(2, 0, 1, 0, 1);
        vm.BestBrowseMode = UserSettings.LevelBrowseMode;
        AssertBands(2, 0, 1, 0, 1);
    }

    [Theory]
    [InlineData("AAA", 989_990, 10)]
    [InlineData("AAA", 990_000, 0)]
    [InlineData("AAA", 1_000_000, 0)]
    [InlineData("AA+", 949_990, 10)]
    [InlineData("AA+", 950_000, 0)]
    [InlineData("AA+", 990_000, 0)]
    [InlineData("AA", 899_990, 10)]
    [InlineData("AA", 900_000, 0)]
    [InlineData("AA", 950_000, 0)]
    public void Goal_mode_uses_rank_boundary_scores_for_remaining_points(
        string goal,
        int score,
        int expectedRemaining)
    {
        using var fixture = new DatabaseFixture();
        fixture.AddPlay(
            "goal-play",
            "2026-08-01T12:00:00+00:00",
            score,
            1_000);

        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: new MemoryUserSettingsStore(null));
        viewModel.Load(fixture.ScorePath, fixture.MasterPath, persist: false);
        viewModel.BestBrowseMode = UserSettings.GoalBrowseMode;
        viewModel.BestGoalFilter = goal;

        if (expectedRemaining == 0)
        {
            Assert.Empty(viewModel.ChartBests);
            Assert.Equal(0, viewModel.ChartBestTotalCount);
            return;
        }

        var chart = Assert.Single(viewModel.ChartBests);
        Assert.Equal("chart-1", chart.ChartId);
        Assert.Equal(expectedRemaining, chart.GoalRemainingScore);
        Assert.Equal($"あと {expectedRemaining:N0}点", chart.GoalRemainingScoreDisplay);
    }

    [Fact]
    public void Goal_mode_filters_recorded_unmet_charts_by_play_style_and_distance()
    {
        using var fixture = new DatabaseFixture();
        fixture.AddMasterSongAndChart(
            "song-near",
            "NEAR SONG",
            "Artist",
            "chart-near",
            level: 5,
            version: "DDR WORLD");
        fixture.AddMasterSongAndChart(
            "song-far",
            "FAR SONG",
            "Artist",
            "chart-far",
            level: 18,
            version: "DDR A3");
        fixture.AddMasterSongAndChart(
            "song-achieved",
            "ACHIEVED SONG",
            "Artist",
            "chart-achieved",
            level: 10,
            version: "DDR WORLD");
        fixture.AddMasterSongAndChart(
            "song-no-record",
            "NO RECORD SONG",
            "Artist",
            "chart-no-record",
            level: 12,
            version: "DDR WORLD");
        fixture.AddMasterSongAndChart(
            "song-double",
            "DOUBLE SONG",
            "Artist",
            "chart-double",
            playStyle: UserSettings.DoublePlayStyle,
            level: 12,
            version: "DDR WORLD");
        fixture.AddPlay("play-near", "2026-08-01T12:00:00+00:00", 989_000, 1_000, "song-near", "chart-near");
        fixture.AddPlay("play-far", "2026-08-01T12:01:00+00:00", 980_000, 1_000, "song-far", "chart-far");
        fixture.AddPlay("play-achieved", "2026-08-01T12:02:00+00:00", 990_000, 1_000, "song-achieved", "chart-achieved");
        fixture.AddPlay("play-double", "2026-08-01T12:03:00+00:00", 989_500, 1_000, "song-double", "chart-double");

        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: new MemoryUserSettingsStore(null));
        viewModel.Load(fixture.ScorePath, fixture.MasterPath, persist: false);
        viewModel.BestBrowseMode = UserSettings.GoalBrowseMode;
        viewModel.BestGoalFilter = "AAA";
        viewModel.BestSortFilter = MainViewModel.BestSortTitleAscending;

        Assert.Equal("AAAを目指す", viewModel.BestSelectionDisplay);
        Assert.Equal(["chart-near", "chart-far"], viewModel.ChartBests.Select(item => item.ChartId));
        Assert.Equal([1_000, 10_000], viewModel.ChartBests.Select(item => item.GoalRemainingScore));
        Assert.DoesNotContain(viewModel.ChartBests, item => item.ChartId is "chart-achieved" or "chart-no-record");
        Assert.Equal(System.Windows.Visibility.Collapsed, viewModel.BestProgressVisibility);
        Assert.Equal(System.Windows.Visibility.Collapsed, viewModel.BestSortVisibility);
        Assert.Equal(0, viewModel.BestProgressTargetCount);

        viewModel.BestPlayStyleFilter = UserSettings.DoublePlayStyle;

        var doubleChart = Assert.Single(viewModel.ChartBests);
        Assert.Equal("chart-double", doubleChart.ChartId);
        Assert.Equal(500, doubleChart.GoalRemainingScore);
    }

    [Fact]
    public void Goal_mode_paginates_fifty_rows_and_loads_the_remaining_rows()
    {
        using var fixture = new DatabaseFixture();
        for (var index = 1; index <= 52; index++)
        {
            var songId = $"goal-song-{index:00}";
            var chartId = $"goal-chart-{index:00}";
            fixture.AddMasterSongAndChart(songId, $"GOAL SONG {index:00}", "Artist", chartId);
            fixture.AddPlay(
                $"goal-play-{index:00}",
                DateTimeOffset.UtcNow.AddMinutes(-index).ToString("O"),
                989_000,
                1_000,
                songId,
                chartId);
        }

        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: new MemoryUserSettingsStore(null));
        viewModel.Load(fixture.ScorePath, fixture.MasterPath, persist: false);
        viewModel.BestBrowseMode = UserSettings.GoalBrowseMode;

        Assert.Equal(52, viewModel.ChartBestTotalCount);
        Assert.Equal(50, viewModel.ChartBests.Count);
        Assert.True(viewModel.CanLoadMoreChartBests);

        viewModel.LoadMoreChartBests();

        Assert.Equal(52, viewModel.ChartBests.Count);
        Assert.False(viewModel.CanLoadMoreChartBests);
        Assert.All(viewModel.ChartBests, item => Assert.Equal(1_000, item.GoalRemainingScore));

        var selected = viewModel.ChartBests[10];
        viewModel.SelectChartBest(selected);

        Assert.Equal(52, viewModel.ChartBestDisplayedCount);
        Assert.Equal(52, viewModel.ChartBests.Count);
        Assert.Equal(selected.ChartId, viewModel.SelectedChartBest?.ChartId);
    }

    [Fact]
    public void Goal_mode_selection_opens_the_same_chart_detail_as_other_best_modes()
    {
        using var fixture = new DatabaseFixture();
        fixture.AddMasterSongAndChart(
            "song-goal-detail",
            "GOAL DETAIL SONG",
            "Artist",
            "chart-goal-detail");
        fixture.AddPlay(
            "goal-detail-play",
            "2026-08-01T12:00:00+00:00",
            989_000,
            1_000,
            "song-goal-detail",
            "chart-goal-detail");

        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: new MemoryUserSettingsStore(null));
        viewModel.Load(fixture.ScorePath, fixture.MasterPath, persist: false);
        viewModel.BestBrowseMode = UserSettings.GoalBrowseMode;

        var chart = viewModel.ChartBests.Single(item => item.ChartId == "chart-goal-detail");
        viewModel.SelectChartBest(chart);

        Assert.Equal("chart-goal-detail", viewModel.SelectedChartBest?.ChartId);
        Assert.Equal("GOAL DETAIL SONG", viewModel.ChartDetailSongTitle);
        Assert.Equal("989,000", viewModel.ChartDetailBestScoreDisplay);
    }

    [Theory]
    [InlineData(49, 49, 49)]
    [InlineData(50, 50, 50)]
    [InlineData(51, 50, 51)]
    [InlineData(100, 50, 100)]
    [InlineData(101, 50, 100)]
    public void Best_list_paging_respects_count_boundaries(
        int totalCount,
        int expectedInitialCount,
        int expectedAfterFirstRequest)
    {
        using var fixture = new DatabaseFixture();
        for (var index = 2; index <= totalCount; index++)
        {
            fixture.AddMasterSongAndChart(
                $"song-{index}",
                $"SONG {index:00}",
                "Artist",
                $"chart-{index}");
        }

        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: new MemoryUserSettingsStore(null));
        viewModel.BestBrowseMode = UserSettings.TitleBrowseMode;
        viewModel.Load(fixture.ScorePath, fixture.MasterPath, persist: false);

        Assert.Equal(expectedInitialCount, viewModel.ChartBests.Count);
        Assert.Equal(expectedInitialCount, viewModel.ChartBestDisplayedCount);
        Assert.Equal(totalCount > expectedInitialCount, viewModel.CanLoadMoreChartBests);

        viewModel.LoadMoreChartBests();

        Assert.Equal(expectedAfterFirstRequest, viewModel.ChartBests.Count);
        Assert.Equal(expectedAfterFirstRequest, viewModel.ChartBestDisplayedCount);
        Assert.Equal(
            expectedAfterFirstRequest < totalCount,
            viewModel.CanLoadMoreChartBests);

        viewModel.LoadMoreChartBests();

        Assert.Equal(totalCount, viewModel.ChartBests.Count);
        Assert.Equal(totalCount, viewModel.ChartBestDisplayedCount);
        Assert.False(viewModel.CanLoadMoreChartBests);
    }

    [Fact]
    public void Best_list_paging_appends_rows_without_resetting_existing_rows()
    {
        using var fixture = new DatabaseFixture();
        for (var index = 2; index <= 101; index++)
        {
            fixture.AddMasterSongAndChart(
                $"song-{index}",
                $"SONG {index:00}",
                "Artist",
                $"chart-{index}");
        }

        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: new MemoryUserSettingsStore(null));
        viewModel.BestBrowseMode = UserSettings.TitleBrowseMode;
        viewModel.Load(fixture.ScorePath, fixture.MasterPath, persist: false);
        var firstChart = viewModel.ChartBests[0];
        var changes = new List<NotifyCollectionChangedEventArgs>();
        viewModel.ChartBests.CollectionChanged += (_, args) => changes.Add(args);

        viewModel.LoadMoreChartBests();

        Assert.DoesNotContain(changes, args => args.Action == NotifyCollectionChangedAction.Reset);
        Assert.All(changes, args => Assert.Equal(NotifyCollectionChangedAction.Add, args.Action));
        Assert.Equal(50, changes.Sum(args => args.NewItems?.Count ?? 0));
        Assert.Same(firstChart, viewModel.ChartBests[0]);
        Assert.Equal(100, viewModel.ChartBests.Count);
    }

    [Fact]
    public void Best_chart_page_request_gate_ignores_reentrant_scroll_events_until_completion()
    {
        var gate = new BestChartPageRequestGate();

        Assert.True(gate.TryBegin());
        Assert.False(gate.TryBegin());
        Assert.False(gate.TryBegin());

        gate.Complete();

        Assert.True(gate.TryBegin());
    }

    [Fact]
    public void Exploration_selection_items_update_codes_and_follow_external_changes()
    {
        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: new MemoryUserSettingsStore(null));

        viewModel.BestBrowseMode = UserSettings.VersionBrowseMode;
        viewModel.SelectedBestLevelOption = viewModel.BestLevelOptions
            .Single(option => option.Code == "level_17");
        viewModel.SelectedBestVersionOption = viewModel.BestVersionOptions
            .Single(option => option.Code == "DDR WORLD");
        viewModel.SelectedBestSortOption = viewModel.BestSortOptions
            .Single(option => option.Code == MainViewModel.BestSortTitleAscending);
        viewModel.SelectedStartupPageOption = viewModel.StartupPageOptions
            .Single(option => option.Code == UserSettings.HistoryStartupPage);
        viewModel.SelectedLanguageOption = viewModel.LanguageOptions
            .Single(option => option.Code == UserSettings.KoreanLanguage);

        Assert.Equal(UserSettings.VersionBrowseMode, viewModel.BestBrowseMode);
        Assert.Equal("level_17", viewModel.BestLevelFilter);
        Assert.Equal("DDR WORLD", viewModel.BestVersionFilter);
        Assert.Equal(MainViewModel.BestSortTitleAscending, viewModel.BestSortFilter);
        Assert.Equal(UserSettings.HistoryStartupPage, viewModel.StartupPage);
        Assert.Equal(UserSettings.KoreanLanguage, viewModel.Language);

        viewModel.StartupPage = UserSettings.BestStartupPage;
        viewModel.Language = UserSettings.EnglishLanguage;

        Assert.Equal(UserSettings.BestStartupPage, viewModel.SelectedStartupPageOption?.Code);
        Assert.Equal(UserSettings.EnglishLanguage, viewModel.SelectedLanguageOption?.Code);
    }

    [Fact]
    public void Best_version_options_are_fixed_and_follow_the_official_order()
    {
        using var fixture = new DatabaseFixture();
        fixture.AddMasterSongAndChart(
            "song-double",
            "DOUBLE SONG",
            "Artist",
            "chart-double",
            playStyle: "DOUBLE",
            version: "DDR A20");
        fixture.AddPlay(
            "double-play",
            "2026-08-01T12:00:00+00:00",
            900_000,
            1_000,
            songId: "song-double",
            chartId: "chart-double");

        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: new MemoryUserSettingsStore(null));
        viewModel.Load(fixture.ScorePath, fixture.MasterPath, persist: false);

        Assert.Contains(
            "DDR A20",
            viewModel.BestVersionOptions.Select(option => option.Code));
        Assert.DoesNotContain("all", viewModel.BestVersionOptions.Select(option => option.Code));

        viewModel.BestBrowseMode = UserSettings.VersionBrowseMode;
        viewModel.BestPlayStyleFilter = "DOUBLE";
        Assert.Contains(
            "DDR A20",
            viewModel.BestVersionOptions.Select(option => option.Code));
        Assert.Equal(UserSettings.DefaultBestVersion, viewModel.BestVersionFilter);

        viewModel.BestVersionFilter = "DDR A20";
        viewModel.BestPlayStyleFilter = "SINGLE";
        Assert.Contains(
            "DDR A20",
            viewModel.BestVersionOptions.Select(option => option.Code));
        Assert.Equal("DDR A20", viewModel.BestVersionFilter);
    }

    [Fact]
    public void Best_version_options_use_release_labels_and_the_requested_order()
    {
        using var fixture = new DatabaseFixture();
        var sourceVersions = new[]
        {
            "2023/04/03配信",
            "DanceDanceRevolution WORLD",
            "DanceDanceRevolution A3",
            "DanceDanceRevolution A20 PL US",
            "DanceDanceRevolution A20",
            "DanceDanceRevolution A",
            "DanceDanceRevolution (2014)",
            "DanceDanceRevolution (2013)",
            "DDR X3 VS 2ndMIX",
            "DDR X2",
            "DDR X",
            "DDR SuperNOVA 2",
            "DDR SuperNOVA",
            "DDR EXTREME",
            "DDRMAX2",
            "DDRMAX",
            "DDR 5thMIX",
            "DDR 4thMIX",
            "DDR 3rdMIX",
            "DDR 2ndMIX",
            "DDR 1st",
        };
        for (var index = 0; index < sourceVersions.Length; index++)
        {
            fixture.AddMasterSongAndChart(
                $"song-version-{index}",
                $"VERSION SONG {index:00}",
                "Artist",
                $"chart-version-{index}",
                version: sourceVersions[index]);
        }

        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: new MemoryUserSettingsStore(null));
        viewModel.Load(fixture.ScorePath, fixture.MasterPath, persist: false);

        Assert.Equal(
            [
                "DDR GRAND PRIX", "DDR WORLD", "DDR A3", "DDR A20 PLUS", "DDR A20", "DDR A",
                "DDR (2014)", "DDR (2013)", "X3 VS 2ndMIX", "X2", "X", "SuperNOVA 2",
                "SuperNOVA", "EXTREME", "DDRMAX2", "DDRMAX", "5thMIX", "4thMIX", "3rdMIX",
                "2ndMIX", "1st",
            ],
            viewModel.BestVersionOptions.Select(option => option.Code));

        viewModel.BestBrowseMode = UserSettings.VersionBrowseMode;
        viewModel.BestVersionFilter = "DDR GRAND PRIX";
        Assert.Contains(viewModel.ChartBests, item => item.SongTitle == "VERSION SONG 00");
    }

    private static DateTimeOffset LocalTime(
        int year,
        int month,
        int day,
        int hour,
        int minute = 0,
        int second = 0)
    {
        var local = new DateTime(
            year,
            month,
            day,
            hour,
            minute,
            second,
            DateTimeKind.Unspecified);
        return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
    }

    private static PersonalScoreDbWorkflowResult Result(
        string status,
        string? playId = null,
        bool written = false) =>
        new(
            status,
            status == "artifact_created_db_failed" ? "created" : "not_requested",
            status is "saved" or "duplicate" ? "ready" : status,
            written ? "written" : "not_checked",
            written,
            null,
            null,
            playId,
            ["fixture_reason"],
            null,
            "score.sqlite");

    private static ViewerDatabasePaths ConfiguredPaths(DatabaseFixture fixture) =>
        new(
            ViewerDatabaseEnvironment.Development,
            fixture.DirectoryPath,
            fixture.MasterPath,
            fixture.CatalogPath,
            fixture.ScorePath,
            Path.Combine(fixture.DirectoryPath, "evaluation.db"),
            Path.Combine(fixture.DirectoryPath, "data"),
            Path.Combine(fixture.DirectoryPath, "logs"),
            Path.Combine(fixture.DirectoryPath, "viewer-paths.json"));

    private sealed class StubWorkflowRunner(
        Func<string, string, PersonalScoreDbWorkflowResult> run)
        : IPersonalScoreDbWorkflowRunner
    {
        public int CallCount { get; private set; }

        public Task<PersonalScoreDbWorkflowResult> RunAsync(
            string workflowInputPath,
            string scoreDatabasePath,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(run(workflowInputPath, scoreDatabasePath));
        }
    }

    private sealed class StubScoreDatabaseInitializer(
        Func<string, ScoreDatabaseInitializationResult> initialize)
        : IScoreDatabaseInitializer
    {
        public int CallCount { get; private set; }

        public Task<ScoreDatabaseInitializationResult> InitializeIfMissingAsync(
            string scoreDatabasePath,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(initialize(scoreDatabasePath));
        }
    }

    private sealed class MemoryViewerPathStore(ViewerPathSelection? selection) : IViewerPathStore
    {
        public ViewerPathSelection? Load() => selection;

        public void Save(ViewerPathSelection value) => selection = value;
    }
}
