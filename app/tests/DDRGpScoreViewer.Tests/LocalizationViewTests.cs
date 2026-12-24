using System.Threading;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DDRGpScoreViewer;
using DDRGpScoreViewer.Controls;
using DDRGpScoreViewer.Data;
using DDRGpScoreViewer.Models;
using DDRGpScoreViewer.ViewModels;
using DDRGpScoreViewer.WebBestSync;
using DDRGpScoreViewer.WebIdentity;
using Microsoft.Data.Sqlite;
using Xunit;

namespace DDRGpScoreViewer.Tests;

[CollectionDefinition("Localized WPF views", DisableParallelization = true)]
public sealed class LocalizationViewCollection;

[Collection("Localized WPF views")]
public sealed class LocalizationViewTests(LocalizationApplicationFixture applicationFixture)
    : IClassFixture<LocalizationApplicationFixture>
{

    [Theory]
    [InlineData(1280, 760, true, false)]
    [InlineData(960, 640, true, true)]
    [InlineData(960, 640, false, false)]
    public void Settings_keyboard_focus_follows_local_web_and_save_order(
        double width, double height, bool registered, bool expandAccount)
    {
        using var fixture = new DatabaseFixture();
        applicationFixture.Run(() =>
        {
            MainWindow? window = null;
            try
            {
                PrepareStartupResources();
                var paths = StartupPaths(fixture);
                if (registered)
                {
                    new FileWebPlayerIdentityStore(paths.WebPlayerIdentityPath, paths.WebPlayerCredentialPath)
                        .SaveRegistered("p_XXXXXXXXXXXXXXXXXXXXXX", "test-credential", "Player");
                }
                window = new MainWindow(paths)
                {
                    MinWidth = width,
                    MinHeight = height,
                    Width = width,
                    Height = height,
                };
                window.Show();
                window.SettingsNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.ViewModel.ApplyWebBestSyncState(new WebBestSyncSnapshot(
                    true, false, WebBestSyncStatus.Idle, null, 0, null, null, []));
                window.WebConnectionExpander.IsExpanded = expandAccount;
                DrainDispatcher(window.Dispatcher);
                var checkBoxes = FindVisualChildren<CheckBox>(window.LocalSettingsPanel).ToArray();
                var selectors = FindVisualChildren<ComboBox>(window.LocalSettingsPanel).ToArray();
                var expected = new List<Control>
                {
                    checkBoxes[0], checkBoxes[1], window.SettingsSinglePlayStyleButton,
                    window.SettingsDoublePlayStyleButton, selectors[0], selectors[1], selectors[2],
                    window.ResetSettingsButton,
                };
                if (registered) expected.Add(window.WebBestSyncToggle);
                expected.Add(FindVisualChildren<System.Windows.Controls.Primitives.ToggleButton>(
                    window.WebPublicRecordsExpander).First());
                expected.AddRange(registered
                    ? [window.SyncWebBestsNowButton, window.OpenPublicPlayerPageButton, window.OpenWebProfileButton]
                    : [window.ConnectWebAccountButton]);
                Assert.True(expected[0].Focus());
                var visited = new List<UIElement> { expected[0] };
                void Next()
                {
                    Assert.True(((UIElement)Keyboard.FocusedElement).MoveFocus(
                        new TraversalRequest(FocusNavigationDirection.Next)));
                    DrainDispatcher(window.Dispatcher);
                    visited.Add((UIElement)Keyboard.FocusedElement);
                }
                foreach (var control in expected.Skip(1))
                {
                    Next();
                    Assert.Same(control, Keyboard.FocusedElement);
                }
                Next();
                Assert.True(window.WebConnectionExpander.IsKeyboardFocusWithin);
                if (expandAccount)
                {
                    Next();
                    Assert.Same(window.GoogleSettingsButton, Keyboard.FocusedElement);
                }
                Next();
                Assert.Same(window.SaveSettingsButton, Keyboard.FocusedElement);
                foreach (var control in visited.AsEnumerable().Reverse().Skip(1))
                {
                    Assert.True(((UIElement)Keyboard.FocusedElement).MoveFocus(
                        new TraversalRequest(FocusNavigationDirection.Previous)));
                    DrainDispatcher(window.Dispatcher);
                    Assert.Same(control, Keyboard.FocusedElement);
                }
            }
            finally
            {
                window?.PrepareForApplicationExit();
                window?.Close();
            }
        });
    }

    [Theory]
    [InlineData(1280, 760)]
    [InlineData(960, 640)]
    public void Records_keyboard_focus_follows_copy_details_and_image_order(double width, double height)
    {
        using var fixture = new DatabaseFixture();
        applicationFixture.Run(() =>
        {
            MainWindow? window = null;
            try
            {
                PrepareStartupResources();
                window = new MainWindow(StartupPaths(fixture))
                {
                    MinWidth = width,
                    MinHeight = height,
                    Width = width,
                    Height = height,
                };
                window.ViewModel.Load(fixture.ScorePath, fixture.MasterPath, fixture.CatalogPath, persist: false);
                window.Show();
                window.DataManagementNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                Assert.True(window.SaveRecordCopyButton.Focus());
                var visited = new List<UIElement> { window.SaveRecordCopyButton };
                void Next()
                {
                    Assert.True(((UIElement)Keyboard.FocusedElement).MoveFocus(
                        new TraversalRequest(FocusNavigationDirection.Next)));
                    DrainDispatcher(window.Dispatcher);
                    visited.Add((UIElement)Keyboard.FocusedElement);
                }
                Next();
                Assert.Same(window.RestoreRecordCopyButton, Keyboard.FocusedElement);
                Next();
                Assert.True(window.BackupScopeExpander.IsKeyboardFocusWithin);
                Next();
                Assert.True(window.RecordInfoExpander.IsKeyboardFocusWithin);
                Next();
                Assert.True(window.ImageRequirementsExpander.IsKeyboardFocusWithin);
                Next();
                Assert.Same(window.SelectResultImagesButton, Keyboard.FocusedElement);
                foreach (var control in visited.AsEnumerable().Reverse().Skip(1))
                {
                    Assert.True(((UIElement)Keyboard.FocusedElement).MoveFocus(
                        new TraversalRequest(FocusNavigationDirection.Previous)));
                    DrainDispatcher(window.Dispatcher);
                    Assert.Same(control, Keyboard.FocusedElement);
                }
            }
            finally
            {
                window?.PrepareForApplicationExit();
                window?.Close();
            }
        });
    }

    [Theory]
    [InlineData("ja", "light", 1280, 760)]
    [InlineData("en", "dark", 960, 640)]
    [InlineData("ko", "light", 960, 640)]
    public void Settings_and_records_keep_save_fixed_and_supplements_reachable(
        string language, string theme, double width, double height)
    {
        using var fixture = new DatabaseFixture();
        fixture.AddPlay("saved", "2026-10-18T14:26:12+09:00", 980000, 1300);
        fixture.ExecuteScoreSql("UPDATE plays SET created_at = '2026-10-20T10:00:00+09:00'");
        applicationFixture.Run(() =>
        {
            MainWindow? window = null;
            try
            {
                PrepareStartupResources();
                Localization.Configure(language);
                ThemeManager.Apply(theme);
                // Keep the requested logical size even on a smaller CI desktop.
                window = new MainWindow(StartupPaths(fixture))
                {
                    MinWidth = width,
                    MinHeight = height,
                    Width = width,
                    Height = height,
                };
                window.ViewModel.Load(fixture.ScorePath, fixture.MasterPath, fixture.CatalogPath, persist: false);
                window.Show();
                window.SettingsNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.WebConnectionExpander.IsExpanded = true;
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(width, window.ActualWidth);
                Assert.Equal(height, window.ActualHeight);
                var savePosition = window.SettingsSaveBar.TranslatePoint(new Point(), window);
                window.ViewModel.StartMonitoringOnLaunch = !window.ViewModel.StartMonitoringOnLaunch;
                window.SettingsBodyScrollViewer.ScrollToEnd();
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(savePosition, window.SettingsSaveBar.TranslatePoint(new Point(), window));
                Assert.True(savePosition.Y + window.SettingsSaveBar.ActualHeight <= window.ActualHeight);
                Assert.False(string.IsNullOrWhiteSpace(window.ViewModel.SettingsStatusMessage));
                Assert.True(window.SaveSettingsButton.IsVisible);
                Assert.Equal(0, window.SettingsBodyScrollViewer.ScrollableWidth);
                Assert.Equal(window.SettingsBodyScrollViewer.ScrollableHeight, window.SettingsBodyScrollViewer.VerticalOffset);
                Assert.Equal(width <= 1100 ? 1 : 0, Grid.GetRow(window.WebSettingsCard));
                Assert.Equal(width <= 1100 ? 0 : 1, Grid.GetColumn(window.WebSettingsCard));
                Assert.Equal(window.ViewModel.CanBeginWebAuthorization, window.ConnectWebAccountButton.IsEnabled);
                Assert.Equal(window.ViewModel.CanToggleWebSync, window.WebBestSyncToggle.IsEnabled);
                Assert.Equal(window.FindResource("TextPrimaryBrush"), window.WebConnectionExpander.Foreground);
                foreach (var checkBox in FindVisualChildren<CheckBox>(window.LocalSettingsPanel))
                {
                    Assert.Equal(window.FindResource("TextPrimaryBrush"), checkBox.Foreground);
                    Assert.True(checkBox.ActualHeight >= 36);
                }
                AssertSecondaryNumber(window.WebBestSyncPendingText, window);
                AssertSecondaryNumber(FindBoundText(window.WebSettingsCard,
                    nameof(window.ViewModel.WebBestSyncLastSuccessDisplay)), window);
                Assert.Equal(new Thickness(width <= 1100 ? 12 : 16), window.SettingsSaveBar.Padding);

                window.DataManagementNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.BackupScopeExpander.IsExpanded = true;
                window.RecordInfoExpander.IsExpanded = true;
                window.ImageRequirementsExpander.IsExpanded = true;
                DrainDispatcher(window.Dispatcher);
                window.RecordsBodyScrollViewer.ScrollToEnd();
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(0, window.RecordsBodyScrollViewer.ScrollableWidth);
                Assert.Equal(window.RecordsBodyScrollViewer.ScrollableHeight, window.RecordsBodyScrollViewer.VerticalOffset);
                Assert.Equal(width <= 1100 ? 1 : 0, Grid.GetRow(window.ImageImportCard));
                Assert.Equal(window.ViewModel.CanManagePersonalData, window.SaveRecordCopyButton.IsEnabled);
                Assert.Equal(window.ViewModel.CanManagePersonalData, window.RestoreRecordCopyButton.IsEnabled);
                Assert.Equal(window.ViewModel.CanStartScreenshotImport, window.SelectResultImagesButton.IsEnabled);
                var dropzoneStack = Assert.IsType<StackPanel>(window.SelectResultImagesButton.Parent);
                foreach (var child in dropzoneStack.Children.OfType<FrameworkElement>())
                {
                    var center = child.TranslatePoint(new Point(child.ActualWidth / 2, 0), dropzoneStack).X;
                    Assert.InRange(center, dropzoneStack.ActualWidth / 2 - 1, dropzoneStack.ActualWidth / 2 + 1);
                }
                Assert.Equal(window.FindResource("TextPrimaryBrush"), window.RecordInfoExpander.Foreground);
                Assert.Equal(window.FindResource("TextPrimaryBrush"), window.ImageRequirementsExpander.Foreground);
                Assert.Contains("2026/10/20", window.ViewModel.DataManagementLastSavedDisplay);
                Assert.DoesNotContain("2026/10/18", window.ViewModel.DataManagementLastSavedDisplay);
                var texts = FindVisualChildren<TextBlock>(window).Select(text => text.Text).ToArray();
                Assert.Contains(Localization.Get("PNG・1280×720の画像が使えます。"), texts);
                Assert.Contains(Localization.Get("バックアップと復元は個人スコアデータだけを対象にします。"), texts);
                Assert.DoesNotContain(Localization.Get("コピーから戻すと、今の記録がその内容に置き換わります。"), texts);
                Assert.Equal(Localization.Get("バックアップを作成"), window.SaveRecordCopyButton.Content);
                Assert.Equal(Localization.Get("バックアップから復元"), window.RestoreRecordCopyButton.Content);
                foreach (var property in new[]
                {
                    nameof(window.ViewModel.DataManagementPlayCountDisplay),
                    nameof(window.ViewModel.DataManagementBestChartCountDisplay),
                    nameof(window.ViewModel.PersonalScoreDataStatusDisplay),
                    nameof(window.ViewModel.DataManagementLastSavedDisplay),
                    nameof(window.ViewModel.BundledChartCountDisplay),
                    nameof(window.ViewModel.BundledDataVersionDisplay),
                })
                {
                    Assert.Equal(FontNumeralAlignment.Tabular,
                        Typography.GetNumeralAlignment(FindBoundText(window.RecordsBodyScrollViewer, property)));
                }
                Assert.Same(window.FindResource("MonitoringSuccessBrush"), FindBoundText(window.RecordsBodyScrollViewer,
                    nameof(window.ViewModel.PersonalScoreDataStatusDisplay)).Foreground);
                Assert.Empty(window.ViewModel.DataManagementStatusMessage);
                var operationMessage = FindVisualChildren<TextBlock>(window.RecordsBodyScrollViewer)
                    .Single(text => BindingOperations.GetBinding(text, TextBlock.TextProperty)?.Path.Path == nameof(window.ViewModel.DataManagementStatusMessage));
                Assert.False(operationMessage.IsVisible);
                Assert.True(window.ViewModel.CreatePersonalScoreBackup(Path.Combine(fixture.DirectoryPath, "backup.json")).Succeeded);
                DrainDispatcher(window.Dispatcher);
                Assert.True(operationMessage.IsVisible);
                Assert.Equal(window.ViewModel.DataManagementStatusMessage, operationMessage.Text);

                foreach (var status in Enum.GetValues<ScreenshotImportItemStatus>())
                {
                    window.ViewModel.ScreenshotImportResults.Add(new ScreenshotImportItemResult(
                        $"{status}.png", status, "Result reason", []));
                }
                var results = FindVisualChildren<ItemsControl>(window.ImageImportCard)
                    .Single(control => ReferenceEquals(control.ItemsSource, window.ViewModel.ScreenshotImportResults));
                ((FrameworkElement)results.Parent).GetBindingExpression(UIElement.VisibilityProperty)!.UpdateTarget();
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(4, results.Items.Count);
                foreach (var result in window.ViewModel.ScreenshotImportResults.Where(result =>
                    result.Status is ScreenshotImportItemStatus.RecognitionFailed or ScreenshotImportItemStatus.InputError))
                {
                    var statusText = FindVisualChildren<TextBlock>(results)
                        .Single(text => ReferenceEquals(text.DataContext, result) && text.Text == result.StatusDisplay);
                    Assert.Same(window.FindResource("DangerBrush"), statusText.Foreground);
                }

            }
            finally
            {
                window?.PrepareForApplicationExit();
                window?.Close();
                ThemeManager.Apply(UserSettings.LightTheme);
                Localization.Configure(UserSettings.JapaneseLanguage);
            }
        });
    }

    [Theory]
    [InlineData("ja", "light", 1280, 760)]
    [InlineData("en", "dark", 1280, 760)]
    [InlineData("ko", "light", 1280, 760)]
    [InlineData("ja", "dark", 960, 640)]
    [InlineData("en", "light", 960, 640)]
    [InlineData("ko", "dark", 960, 640)]
    public void History_initial_columns_fit_headers_scores_and_badges(
        string language, string theme, double width, double height)
    {
        using var fixture = new DatabaseFixture();
        fixture.AddMasterSongAndChart("long-song", "50th Memorial Songs -二人の時 ～under the cherry blossoms～-",
            "Artist", "double-chart", "DOUBLE", "CHALLENGE", 19);
        fixture.AddPlay("history-max", "2026-10-18T14:26:12+09:00", 1_000_000, 9_999,
            "long-song", "double-chart", flareRank: "EX", ok: null);
        var playedAt = DateTimeOffset.Parse("2026-10-18T14:26:12+09:00");
        for (var index = 1; index <= 20; index++)
        {
            fixture.AddPlay($"older-{index}", playedAt.AddMinutes(-index).ToString("O"), 990_000, 1_200,
                "long-song", "double-chart", flareRank: "VIII");
        }
        fixture.ExecuteScoreSql(
            $"UPDATE plays SET clear_type = '{(theme == "light" ? "FAILED" : "MFC")}', " +
            "marvelous = 400, perfect = 80, great = 10, good = 8, miss = 2");
        applicationFixture.Run(() =>
        {
            MainWindow? window = null;
            try
            {
                PrepareStartupResources();
                Localization.Configure(language);
                ThemeManager.Apply(theme);
                window = new MainWindow(StartupPaths(fixture)) { MinWidth = width, MinHeight = height, Width = width, Height = height };
                window.ViewModel.Load(fixture.ScorePath, fixture.MasterPath, fixture.CatalogPath, persist: false);
                window.Show();
                window.HistoryNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                var grid = window.RecentPlayGrid;
                var play = window.ViewModel.Plays.First();
                Assert.Equal(8, grid.Columns.Count);
                var listScroll = Assert.Single(FindVisualChildren<ScrollViewer>(grid));
                Assert.True(listScroll.ScrollableHeight > 0);
                if (width == 1280)
                {
                    Assert.Equal(0, listScroll.ScrollableWidth);
                    Assert.Equal(Visibility.Collapsed, listScroll.ComputedHorizontalScrollBarVisibility);
                }
                else
                {
                    var detailViewport = Assert.Single(FindVisualChildren<ScrollContentPresenter>(window.HistoryDetailScrollViewer));
                    var badges = window.HistoryResultBadges;
                    var badgeBottom = badges.TranslatePoint(new Point(0, badges.ActualHeight), detailViewport).Y;
                    Assert.True(badgeBottom <= detailViewport.ActualHeight + 1,
                        $"Result badges end at {badgeBottom} inside a {detailViewport.ActualHeight}-pixel detail viewport.");
                }
                foreach (var column in grid.Columns)
                {
                    grid.ScrollIntoView(play, column);
                    DrainDispatcher(window.Dispatcher);
                    var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(play);
                    var cell = FindVisualChildren<DataGridCell>(row).Single(cell => cell.Column == column);
                    // The title deliberately truncates, with the full title also in the detail pane.
                    if (column == grid.Columns[1])
                    {
                        Assert.True(cell.ActualWidth >= 220);
                        Assert.Equal(play.SongTitle, FindVisualChildren<TextBlock>(cell).Single().ToolTip);
                        continue;
                    }
                    foreach (var text in FindVisualChildren<TextBlock>(cell).Where(text => text.IsVisible))
                    {
                        AssertTextFits(text, cell);
                    }
                    if (column == grid.Columns[0])
                    {
                        var time = Assert.Single(FindVisualChildren<TextBlock>(cell));
                        AssertSecondaryNumber(time, window);
                        Assert.Equal(play.PlayedAtDisplay, time.ToolTip);
                    }
                    if (column == grid.Columns[3] || column == grid.Columns[4])
                    {
                        var number = Assert.Single(FindVisualChildren<TextBlock>(cell));
                        Assert.Equal(TextAlignment.Right, number.TextAlignment);
                        if (column == grid.Columns[3])
                        {
                            Assert.Same(window.FindResource("TextPrimaryBrush"), number.Foreground);
                            Assert.Equal(FontWeights.Bold, number.FontWeight);
                            Assert.Equal(FontNumeralAlignment.Tabular, Typography.GetNumeralAlignment(number));
                        }
                        else
                        {
                            AssertSecondaryNumber(number, window);
                        }
                    }
                    var header = FindVisualChildren<System.Windows.Controls.Primitives.DataGridColumnHeader>(grid)
                        .Single(header => header.Column == column);
                    foreach (var text in FindVisualChildren<TextBlock>(header).Where(text => text.IsVisible))
                    {
                        AssertTextFits(text, header);
                    }
                }
                Assert.Same(play, window.HistoryDetailGrid.DataContext);
                Assert.Equal(width <= 1100 ? 1 : 0, Grid.GetRow(window.HistoryDetailPanel));
                Assert.Equal(width <= 1100 ? 0 : 1, Grid.GetColumn(window.HistoryDetailPanel));
                Assert.Same(window.FindResource("ScorebookEmphasisNumberStyle"), window.HistoryScoreText.Style);
                Assert.Same(window.FindResource("TextPrimaryBrush"), window.HistoryScoreText.Foreground);
                Assert.Same(window.FindResource("ScorebookNumberStyle"), window.HistoryExScoreText.Style);
                var swatches = FindVisualChildren<System.Windows.Shapes.Rectangle>(window.HistoryJudgementBar).ToArray();
                Assert.Equal(new[] { "MARVELOUS", "PERFECT", "GREAT", "GOOD", "O.K.", "MISS" }, swatches.Select(swatch => swatch.Tag));
                Assert.Same(window.FindResource("JudgementMarvelousBrush"), swatches[0].Fill);
                Assert.InRange(swatches[0].ActualWidth / window.HistoryJudgementBar.ActualWidth, 0.79, 0.81);
                Assert.Equal(0, swatches[4].ActualWidth);
                var legend = FindVisualChildren<TextBlock>(window.HistoryJudgments).ToArray();
                Assert.Contains(legend, text => text.Text == "—");
                Assert.DoesNotContain(legend, text => text.Text is "MAX COMBO" or "N.G.");
                var (detailLabel, backLabel) = language switch
                {
                    "en" => ("Chart details & progress\u00A0→", "← Back to Play History"),
                    "ko" => ("이 채보 상세·추이 보기\u00A0→", "← 플레이 기록으로 돌아가기"),
                    _ => ("この譜面の詳細・推移を見る →", "← プレー履歴に戻る"),
                };
                Assert.Equal(detailLabel, window.HistoryChartDetailButton.Content);
                window.HistoryChartDetailButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(2, window.ContentTabs.SelectedIndex);
                Assert.Equal(play.ChartId, window.ViewModel.ChartDetailChart?.ChartId);
                Assert.Equal(backLabel, window.PageBackButton.Content);
                window.PageBackButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(3, window.ContentTabs.SelectedIndex);
                Assert.Same(play, window.RecentPlayGrid.SelectedItem);
                Assert.Equal(Visibility.Collapsed, window.PageBackButton.Visibility);
                Assert.Equal(width, window.ActualWidth);
            }
            finally
            {
                window?.PrepareForApplicationExit();
                window?.Close();
                ThemeManager.Apply(UserSettings.LightTheme);
                Localization.Configure(UserSettings.JapaneseLanguage);
            }
        });
    }

    private static TextBlock FindBoundText(FrameworkElement area, string bindingPath) =>
        Assert.Single(FindVisualChildren<TextBlock>(area),
            text => BindingOperations.GetBinding(text, TextBlock.TextProperty)?.Path.Path == bindingPath);

    private static void AssertSecondaryNumber(TextBlock text, FrameworkElement area)
    {
        Assert.Equal(12, text.FontSize);
        Assert.Equal(FontNumeralAlignment.Tabular, Typography.GetNumeralAlignment(text));
        Assert.Same(area.FindResource("TextSecondaryBrush"), text.Foreground);
    }

    private static void AssertTextFits(TextBlock text, FrameworkElement container)
    {
        var formatted = new FormattedText(text.Text, System.Globalization.CultureInfo.CurrentUICulture,
            text.FlowDirection, new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch),
            text.FontSize, text.Foreground, VisualTreeHelper.GetDpi(text).PixelsPerDip);
        Assert.True(formatted.Width <= text.ActualWidth + 1,
            $"'{text.Text}' needs {formatted.Width} but has {text.ActualWidth}");
        var position = text.TranslatePoint(new Point(), container);
        Assert.True(position.X >= -1 && position.X + text.ActualWidth <= container.ActualWidth + 1,
            $"'{text.Text}' exceeds its column: {position.X} + {text.ActualWidth} > {container.ActualWidth}");
        Assert.True(position.Y >= -1 && position.Y + text.ActualHeight <= container.ActualHeight + 1,
            $"'{text.Text}' exceeds its row");
    }

    [Fact]
    public void Best_and_history_align_different_scores_levels_and_badges()
    {
        using var fixture = new DatabaseFixture();
        var results = new (string Difficulty, int Level, int Score, string Rank, string Clear, string? Flare)[]
        {
            ("BEGINNER", 7, 1_000_000, "AAA", "MFC", "EX"),
            ("BASIC", 7, 985_420, "AA+", "PFC", "IX"),
            ("DIFFICULT", 12, 915_000, "AA", "GFC", "VIII"),
            ("EXPERT", 17, 850_000, "A", "FC", "V"),
            ("CHALLENGE", 18, 800_000, "A", "LIFE4", "III"),
            ("EXPERT", 16, 700_000, "B", "CLEAR", "I"),
            ("CHALLENGE", 18, 400_000, "E", "FAILED", null),
            ("DIFFICULT", 9, 600_000, "", "", null),
        };
        var playedAt = DateTimeOffset.Parse("2026-10-18T14:26:12+09:00");
        for (var index = 0; index < results.Length; index++)
        {
            var (difficulty, level, score, rank, clear, flare) = results[index];
            var id = $"alignment-{index}";
            fixture.AddMasterSongAndChart(id, id, "Artist", id, "SINGLE", difficulty, level);
            fixture.AddPlay(id, playedAt.AddMinutes(-index).ToString("O"), score, 1_200, id, id, flare);
            fixture.ExecuteScoreSql($"UPDATE plays SET rank = '{rank}', clear_type = '{clear}' WHERE play_id = '{id}'");
        }
        fixture.AddMasterSongAndChart("unplayed", "Unplayed", "Artist", "unplayed", "SINGLE", "BASIC", 8);
        fixture.AddMasterSongAndChart("double", "Double", "Artist", "double", "DOUBLE", "CHALLENGE", 18);
        fixture.AddPlay("double", playedAt.AddMinutes(1).ToString("O"), 1_000_000, 9_999, "double", "double", "VIII");
        fixture.AddPlay("missing-master", playedAt.AddMinutes(-10).ToString("O"), 700_000, 1_200, "missing-song", "missing-chart");

        applicationFixture.Run(() =>
        {
            PrepareStartupResources();
            var window = new MainWindow(StartupPaths(fixture)) { MinWidth = 1280, Width = 1280, Height = 760 };
            try
            {
                window.ViewModel.Load(fixture.ScorePath, fixture.MasterPath, fixture.CatalogPath, persist: false);
                window.Show();
                window.BestNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.BestTitleModeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                var best = window.BestChartGrid;
                var bestLevelStarts = new HashSet<double>();
                var bestRankStarts = new HashSet<double>();
                var bestClearStarts = new HashSet<(double Lamp, double Label)>();
                foreach (var item in best.Items.Cast<ChartBestItem>())
                {
                    best.ScrollIntoView(item);
                    DrainDispatcher(window.Dispatcher);
                    var row = Assert.IsType<DataGridRow>(best.ItemContainerGenerator.ContainerFromItem(item));
                    bestLevelStarts.Add(AssertChartCellFits(ChartTableCell(row, 1), item.DifficultyShortDisplay));
                    var scoreCell = ChartTableCell(row, 2);
                    var score = FindTextBinding(scoreCell, "BestScoreDisplay");
                    Assert.Equal(item.BestScoreDisplay, score.Text);
                    AssertTextFits(score, scoreCell);
                    if (item.HasRank)
                    {
                        var rank = FindTextBinding(scoreCell, "RankDisplay");
                        AssertTextFits(rank, scoreCell);
                        bestRankStarts.Add(rank.TranslatePoint(new Point(), scoreCell).X);
                    }
                    AssertClearLampFits(ChartTableCell(row, 5), item.ClearDisplay, bestClearStarts);
                    AssertChartBadgeFits(ChartTableCell(row, 6), item.FlareRankDisplay, 42);
                }
                Assert.Single(bestLevelStarts);
                Assert.Single(bestRankStarts);
                Assert.Single(bestClearStarts);

                window.HistoryNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                var history = window.RecentPlayGrid;
                foreach (var index in new[] { 2, 5, 6, 7 })
                {
                    Assert.True(history.Columns[index].Width.IsAbsolute);
                    Assert.Equal(history.Columns[index].Width.Value, history.Columns[index].ActualWidth);
                }
                var historyLevelStarts = new HashSet<double>();
                var historyClearStarts = new HashSet<(double Lamp, double Label)>();
                foreach (var item in history.Items.Cast<PlayHistoryItem>())
                {
                    history.ScrollIntoView(item);
                    DrainDispatcher(window.Dispatcher);
                    var row = Assert.IsType<DataGridRow>(history.ItemContainerGenerator.ContainerFromItem(item));
                    var chartCell = ChartTableCell(row, 2);
                    var playStyle = FindTextBinding(chartCell, "PlayStyleDisplay");
                    Assert.Equal(19, playStyle.ActualWidth);
                    Assert.Equal(TextAlignment.Center, playStyle.TextAlignment);
                    AssertTextFits(playStyle, chartCell);
                    historyLevelStarts.Add(AssertChartCellFits(chartCell, item.DifficultyShortDisplay, item.MasterReferenceMissing));
                    if (item.MasterReferenceMissing)
                    {
                        var chart = Assert.IsType<StackPanel>(playStyle.Parent);
                        Assert.Equal(item.ChartDisplay, chart.ToolTip);
                    }
                    AssertClearLampFits(ChartTableCell(row, 6), item.ClearDisplay, historyClearStarts);
                    AssertChartBadgeFits(ChartTableCell(row, 7), item.FlareRank ?? "—", 42);
                }
                Assert.Single(historyLevelStarts);
                Assert.Single(historyClearStarts);
            }
            finally
            {
                window.PrepareForApplicationExit();
                window.Close();
            }
        });
    }

    private static DataGridCell ChartTableCell(DataGridRow row, int column) =>
        Assert.Single(FindVisualChildren<DataGridCell>(row), cell => cell.Column.DisplayIndex == column);

    private static double AssertChartCellFits(DataGridCell cell, string label, bool allowTrimming = false)
    {
        var difficulty = FindTextBinding(cell, "DifficultyShortDisplay");
        Assert.Equal(label, difficulty.Text);
        Assert.Equal(TextAlignment.Center, difficulty.TextAlignment);
        var badge = Assert.IsType<Border>(difficulty.Parent);
        Assert.Equal(40, badge.ActualWidth);
        if (allowTrimming)
        {
            Assert.Equal(TextTrimming.CharacterEllipsis, difficulty.TextTrimming);
        }
        else
        {
            AssertTextFits(difficulty, badge);
        }
        var level = FindTextBinding(cell, "LevelDisplay");
        AssertTextFits(level, cell);
        return level.TranslatePoint(new Point(), cell).X;
    }

    private static void AssertClearLampFits(
        DataGridCell cell, string label, HashSet<(double Lamp, double Label)> starts)
    {
        var text = AssertChartBadgeFits(cell, label, 68);
        if (label == "—")
        {
            return;
        }

        var content = Assert.IsType<StackPanel>(text.Parent);
        var lamp = Assert.IsType<Border>(content.Parent);
        var dot = Assert.Single(FindVisualChildren<System.Windows.Shapes.Ellipse>(content));
        AssertTextFits(text, lamp);
        starts.Add((dot.TranslatePoint(new Point(), cell).X, text.TranslatePoint(new Point(), cell).X));
    }

    private static TextBlock AssertChartBadgeFits(DataGridCell cell, string label, double width)
    {
        var slot = Assert.Single(FindVisualChildren<Grid>(cell));
        Assert.Equal(width, slot.ActualWidth);
        Assert.True(slot.TranslatePoint(new Point(), cell).X + slot.ActualWidth <= cell.ActualWidth - cell.Padding.Right + 0.5);
        var text = Assert.Single(FindVisualChildren<TextBlock>(slot), block => block.IsVisible);
        Assert.Equal(label, text.Text);
        AssertTextFits(text, slot);
        if (label == "—")
        {
            Assert.InRange(text.TranslatePoint(new Point(), slot).X - (width - text.ActualWidth) / 2, -0.5, 0.5);
        }
        else
        {
            var badge = Assert.Single(FindVisualChildren<Border>(slot), border => border.IsVisible);
            Assert.Equal(width, badge.ActualWidth);
        }
        return text;
    }

    [Theory]
    [InlineData(true, "ja", "light", 1280, 760)]
    [InlineData(false, "en", "dark", 960, 640)]
    [InlineData(true, "ko", "light", 960, 640)]
    public void History_keeps_calendar_groups_paging_selection_and_pinned_header_reachable(
        bool dateChangesAtPage, string language, string theme, double width, double height)
    {
        using var fixture = new DatabaseFixture();
        var local = new DateTime(2026, 10, 18, 0, dateChangesAtPage ? 49 : 55, 0);
        var start = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
        fixture.AddMasterSongAndChart("long-song", "アルストロメリア (walk with you remix) — A long title for wrapping",
            "Artist", "double-chart", "DOUBLE", "CHALLENGE", 16);
        for (var index = 0; index < 101; index++)
        {
            fixture.AddPlay($"history-{index:000}", start.AddMinutes(-index).ToString("O"),
                980_000 - index * 10, 1_500 - index,
                index % 2 == 0 ? "song-1" : "long-song", index % 2 == 0 ? "chart-1" : "double-chart");
        }

        applicationFixture.Run(() =>
        {
            MainWindow? window = null;
            try
            {
                PrepareStartupResources();
                Localization.Configure(language);
                ThemeManager.Apply(theme);
                window = new MainWindow(StartupPaths(fixture)) { Width = width, Height = height };
                window.ViewModel.Load(fixture.ScorePath, fixture.MasterPath, fixture.CatalogPath, persist: false);
                window.Show();
                window.HistoryNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                var grid = window.RecentPlayGrid;
                var scroll = FindVisualChildren<ScrollViewer>(grid).Single();
                var view = (System.ComponentModel.ICollectionView)grid.ItemsSource;
                Assert.Equal(50, window.ViewModel.Plays.Count);
                Assert.Single(view.Groups!);

                var selected = window.ViewModel.Plays[47];
                grid.SelectedItem = selected;
                DrainDispatcher(window.Dispatcher);
                var firstOffset = scroll.ScrollableHeight;
                scroll.ScrollToEnd();
                DrainDispatcher(window.Dispatcher);
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(100, window.ViewModel.Plays.Count);
                Assert.Equal(firstOffset, scroll.VerticalOffset, precision: 3);
                Assert.Same(selected, window.ViewModel.SelectedPlay);
                Assert.Same(selected, window.HistoryDetailGrid.DataContext);
                var groups = view.Groups!.Cast<CollectionViewGroup>().ToArray();
                Assert.Equal(2, groups.Length);
                Assert.Equal(dateChangesAtPage ? 50 : 56, groups[0].ItemCount);
                Assert.Equal(window.ViewModel.Plays, groups.SelectMany(group => group.Items.Cast<PlayHistoryItem>()));
                Assert.NotEqual(window.ViewModel.Plays[49].HistoryDateDisplay == window.ViewModel.Plays[50].HistoryDateDisplay,
                    dateChangesAtPage);

                var secondOffset = scroll.ScrollableHeight;
                scroll.ScrollToEnd();
                DrainDispatcher(window.Dispatcher);
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(101, window.ViewModel.Plays.Count);
                Assert.Equal(secondOffset, scroll.VerticalOffset, precision: 3);
                Assert.Equal(101, grid.Items.Count);

                grid.SelectedIndex = 100;
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(window.ViewModel.Plays[100].HistoryDateDisplay, window.HistoryStickyDateText.Text);
                var source = PresentationSource.FromVisual(window)!;
                var viewport = FindVisualChildren<ScrollContentPresenter>(grid).Single();
                for (var index = 100; index >= 0; index--)
                {
                    var play = window.ViewModel.Plays[index];
                    Assert.Same(play, window.ViewModel.SelectedPlay);
                    Assert.Same(play, window.HistoryDetailGrid.DataContext);
                    var detailTexts = FindVisualChildren<TextBlock>(window.HistoryDetailGrid).Select(text => text.Text).ToArray();
                    Assert.Contains(play.SongTitle, detailTexts);
                    Assert.Contains(play.ScoreDisplay, detailTexts);
                    Assert.Contains(play.PlayedAtDisplay, detailTexts);
                    Assert.Contains(FindVisualChildren<TextBlock>(window.HistoryDetailGrid)
                            .SelectMany(text => text.Inlines.OfType<System.Windows.Documents.Run>()),
                        run => run.Text == play.ExScoreDisplay);
                    var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(play);
                    Assert.NotNull(row);
                    var top = row.TranslatePoint(new Point(), grid).Y;
                    var pinnedBottom = window.HistoryStickyDate.Margin.Top + window.HistoryStickyDate.ActualHeight;
                    Assert.True(top >= pinnedBottom - 1, $"{index}: row {top} hidden by date {pinnedBottom}");
                    var visibleBottom = viewport.TranslatePoint(new Point(), grid).Y + Math.Min(viewport.ActualHeight, scroll.ViewportHeight);
                    var horizontalBar = FindVisualChildren<System.Windows.Controls.Primitives.ScrollBar>(grid)
                        .Single(bar => bar.Orientation == Orientation.Horizontal);
                    if (horizontalBar.IsVisible)
                    {
                        visibleBottom = Math.Min(visibleBottom, horizontalBar.TranslatePoint(new Point(), grid).Y);
                    }
                    Assert.True(top + row.ActualHeight <= visibleBottom + 1,
                        $"{index}: row bottom {top + row.ActualHeight} exceeds viewport {visibleBottom}");
                    if (index > 0)
                    {
                        grid.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Up)
                        {
                            RoutedEvent = Keyboard.PreviewKeyDownEvent,
                        });
                        DrainDispatcher(window.Dispatcher);
                    }
                }
                Assert.Equal(window.ViewModel.Plays[0].HistoryDateDisplay, window.HistoryStickyDateText.Text);
                window.HistoryDetailScrollViewer.ScrollToEnd();
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(window.HistoryDetailScrollViewer.ScrollableHeight, window.HistoryDetailScrollViewer.VerticalOffset);
                Assert.Equal(0, window.HistoryDetailScrollViewer.ScrollableWidth);
                Assert.Contains(Localization.Get("判定"), FindVisualChildren<TextBlock>(window.HistoryDetailGrid).Select(text => text.Text));
                Assert.Equal(Localization.Format("{0}件を表示", 101), window.ViewModel.RecentPlayLoadMoreHintDisplay);
            }
            finally
            {
                window?.PrepareForApplicationExit();
                window?.Close();
                ThemeManager.Apply(UserSettings.LightTheme);
                Localization.Configure(UserSettings.JapaneseLanguage);
            }
        });
    }

    [Fact]
    public void History_keeps_the_selected_last_row_visible_after_a_page_changes_the_scrollbars()
    {
        using var fixture = new DatabaseFixture();
        var start = DateTimeOffset.Now;
        for (var index = 0; index < 101; index++)
        {
            fixture.AddPlay($"last-row-{index:000}", start.AddMinutes(-index).ToString("O"), 980_000, 1_500);
        }
        applicationFixture.Run(() =>
        {
            MainWindow? window = null;
            try
            {
                PrepareStartupResources();
                window = new MainWindow(StartupPaths(fixture));
                window.ViewModel.Load(fixture.ScorePath, fixture.MasterPath, fixture.CatalogPath, persist: false);
                window.Show();
                window.HistoryNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                var grid = window.RecentPlayGrid;
                // Force overflow independently of the display size and the other columns' widths.
                grid.Columns[1].Width = grid.ActualWidth;
                DrainDispatcher(window.Dispatcher);
                foreach (var lastIndex in new[] { 49, 99, 100 })
                {
                    grid.SelectedIndex = lastIndex;
                    grid.CurrentCell = new DataGridCellInfo(grid.SelectedItem, grid.Columns.Last());
                    grid.ScrollIntoView(grid.SelectedItem, grid.Columns.Last());
                    DrainDispatcher(window.Dispatcher);
                    DrainDispatcher(window.Dispatcher);
                    var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(grid.SelectedItem);
                    var viewport = FindVisualChildren<ScrollContentPresenter>(grid).Single();
                    var scroll = FindVisualChildren<ScrollViewer>(grid).Single();
                    var bottom = row.TranslatePoint(new Point(), viewport).Y + row.ActualHeight;
                    Assert.True(bottom <= Math.Min(viewport.ActualHeight, scroll.ViewportHeight) + 1,
                        $"{lastIndex}: {bottom} > {scroll.ViewportHeight}");
                    var horizontalBar = FindVisualChildren<System.Windows.Controls.Primitives.ScrollBar>(grid)
                        .Single(bar => bar.Orientation == Orientation.Horizontal);
                    Assert.True(horizontalBar.IsVisible);
                    Assert.True(row.TranslatePoint(new Point(), grid).Y + row.ActualHeight <=
                        horizontalBar.TranslatePoint(new Point(), grid).Y + 1);
                    Assert.Same(window.ViewModel.Plays[lastIndex], window.HistoryDetailGrid.DataContext);
                    Assert.Equal(lastIndex == 49 ? 100 : 101, window.ViewModel.Plays.Count);
                }
            }
            finally
            {
                window?.PrepareForApplicationExit();
                window?.Close();
            }
        });
    }

    [Theory]
    [InlineData("ja", "light", 1280, 760, false, "今日の記録をコピー")]
    [InlineData("ja", "dark", 1280, 760, true, "今日の記録をコピー")]
    [InlineData("ja", "light", 960, 640, true, "今日の記録をコピー")]
    [InlineData("ja", "dark", 960, 640, true, "今日の記録をコピー")]
    [InlineData("en", "dark", 1280, 760, true, "Copy today’s records")]
    [InlineData("en", "dark", 1108, 760, true, "Copy today’s records")]
    [InlineData("en", "light", 960, 640, true, "Copy today’s records")]
    [InlineData("ko", "dark", 1280, 760, true, "오늘 기록 복사")]
    [InlineData("ko", "light", 960, 640, true, "오늘 기록 복사")]
    public void Home_keeps_both_lists_copy_and_navigation_reachable(
        string language, string theme, double width, double height, bool longTitle, string copyButtonText)
    {
        using var fixture = new DatabaseFixture();
        var now = HomeDisplayPeriod.From(DateTimeOffset.Now).Start.AddHours(5);
        var latestScore = width == 1108 ? 1_000_000 : 991_420;
        var previousScore = width == 1108 ? 0 : 900_000;
        for (var index = 0; index < 6; index++)
        {
            var songId = $"home-song-{index}";
            var chartId = $"home-chart-{index}";
            fixture.AddMasterSongAndChart(songId,
                longTitle
                    ? (index + (language == "ko" ? 1 : 0)) % 2 == 0
                        ? "50th Memorial Songs -二人の時 ～under the cherry blossoms～-"
                        : "お米の美味しい炊き方、そしてお米を食べることによるその効果。"
                    : "POSSESSION",
                "Artist", chartId);
            fixture.AddPlay($"before-{index}", now.AddDays(-1).AddMinutes(-index).ToString("O"),
                index == 4 ? latestScore - index * 10 : previousScore, 1_000, songId, chartId);
            fixture.AddPlay($"latest-{index}", now.AddMinutes(-index).ToString("O"),
                latestScore - index * 10, 1_500, songId, chartId, flareRank: "IX", ok: 4, calories: 247.1);
        }

        fixture.ExecuteScoreSql("UPDATE plays SET marvelous = 20000 WHERE play_id LIKE 'latest-%'; " +
                                "UPDATE plays SET marvelous = 24268 WHERE play_id = 'latest-0';");

        applicationFixture.Run(() =>
        {
            MainWindow? window = null;
            try
            {
                PrepareStartupResources();
                Localization.Configure(language);
                ThemeManager.Apply(theme);
                window = new MainWindow(StartupPaths(fixture)) { MinWidth = width, MinHeight = height, Width = width, Height = height };
                window.ViewModel.Load(fixture.ScorePath, fixture.MasterPath, fixture.CatalogPath, persist: false);
                if (width == 1108)
                {
                    window.HomeLatestScoreAndDelta.MaxWidth = 420;
                }
                window.Show();
                DrainDispatcher(window.Dispatcher);

                Assert.Equal(copyButtonText, window.HomeSummaryCopyButton.Content);
                Assert.Equal(52, window.PageTopBar.MinHeight);
                Assert.Equal(17, window.PageTitle.FontSize);
                Assert.Same(window.FindResource("PrimaryButtonStyle"), window.HomeSummaryCopyButton.Style);
                Assert.Same(window.FindResource("AccentSolidBrush"), window.HomeSummaryCopyButton.Background);
                Assert.Equal(34, window.HomeSummaryCopyButton.MinHeight);
                var copyFrame = Assert.IsType<Border>(window.HomeSummaryCopyButton.Template.FindName("ButtonBorder", window.HomeSummaryCopyButton));
                Assert.Equal(new CornerRadius(8), copyFrame.CornerRadius);
                Assert.Equal("Segoe UI Variable Text, Segoe UI, Yu Gothic UI", window.FontFamily.Source);
                var numberStyle = Assert.IsType<Style>(window.FindResource("ScorebookNumberStyle"));
                Assert.Contains(numberStyle.Setters.OfType<Setter>(), setter =>
                    setter.Property == TextBlock.FontFamilyProperty &&
                    Equals(((FontFamily)setter.Value).Source, "Segoe UI Variable Text, Segoe UI, Yu Gothic UI"));
                Assert.Contains(numberStyle.Setters.OfType<Setter>(), setter =>
                    setter.Property == Typography.NumeralAlignmentProperty &&
                    Equals(setter.Value, FontNumeralAlignment.Tabular));
                var displayNumberStyle = Assert.IsType<Style>(window.FindResource("ScorebookDisplayNumberStyle"));
                Assert.Same(numberStyle, displayNumberStyle.BasedOn);
                Assert.Same(window.FindResource("TextPrimaryBrush"), window.HomeLatestScore.Foreground);
                Assert.Equal("Arial Black, Segoe UI", window.HomeLatestScore.FontFamily.Source);
                Assert.Equal(FontWeights.Black, window.HomeLatestScore.FontWeight);
                Assert.Equal(FontNumeralAlignment.Tabular, Typography.GetNumeralAlignment(window.HomeLatestScore));
                var heroExValue = Assert.Single(FindVisualChildren<TextBlock>(window.HomeLatestScorePanel), item =>
                    ReferenceEquals(item.Style, numberStyle));
                Assert.Equal("Segoe UI Variable Text, Segoe UI, Yu Gothic UI", heroExValue.FontFamily.Source);
                Assert.Equal(FontNumeralAlignment.Tabular, Typography.GetNumeralAlignment(heroExValue));
                Assert.Same(window.FindResource("HomeHeroExpertBrush"), window.HomeLatestPlayCard.Background);
                Assert.Same(window.FindResource("SurfaceSecondaryBrush"), window.HomeClearLamp.Background);
                Assert.Equal(new CornerRadius(11), window.HomeClearLamp.CornerRadius);
                Assert.Same(window.FindResource("ScoreGaugeFillBrush"), window.HomeScoreGauge.Foreground);
                var rankColors = theme == UserSettings.LightTheme
                    ? new[] { "#BE188D", "#D93826", "#768200", "#2563EB", "#64748B" }
                    : new[] { "#F472D0", "#FF7A66", "#D4E157", "#60A5FA", "#94A3B8" };
                Assert.Same(window.FindResource("RankAAATextBrush"), window.HomeLatestRank.Foreground);
                var rankOutline = Assert.IsType<System.Windows.Media.Effects.DropShadowEffect>(window.HomeLatestRank.Effect);
                Assert.Equal(theme == UserSettings.LightTheme ? 0.18 : 0d, rankOutline.Opacity);
                foreach (var (rank, expected) in "ABCDE".Zip(rankColors))
                {
                    var brush = Assert.IsType<SolidColorBrush>(window.FindResource($"Rank{rank}TextBrush"));
                    Assert.Equal(ColorConverter.ConvertFromString(expected), brush.Color);
                }
                Assert.Equal(3, window.HomeTodayMetrics.Children.Count);
                Assert.All(window.HomeTodayMetrics.Children.Cast<Border>(), metric =>
                {
                    Assert.Equal(new CornerRadius(8), metric.CornerRadius);
                    Assert.Equal(new Thickness(12, 8, 12, 8), metric.Padding);
                    Assert.Equal(38, metric.MinHeight);
                    Assert.Same(window.FindResource("SurfaceSecondaryBrush"), metric.Background);
                    var label = Assert.Single(FindVisualChildren<TextBlock>(metric), item => item.FontWeight == FontWeights.SemiBold &&
                        ReferenceEquals(item.Foreground, window.FindResource("TextSecondaryBrush")));
                    AssertTextFits(label, metric);
                });
                Assert.Equal("124,850", window.HomeTodayNotesValue.Text);
                Assert.Equal("1,482.6 kcal", window.HomeTodayCaloriesValue.Text);
                Assert.Equal("Segoe UI Variable Display, Segoe UI, Yu Gothic UI", window.HomeTodayNotesValue.FontFamily.Source);
                Assert.Equal(FontNumeralAlignment.Tabular, Typography.GetNumeralAlignment(window.HomeTodayNotesValue));
                Assert.Equal("Segoe UI Variable Display, Segoe UI, Yu Gothic UI", window.HomeTodayCaloriesValue.FontFamily.Source);
                Assert.Equal(FontNumeralAlignment.Tabular, Typography.GetNumeralAlignment(window.HomeTodayCaloriesValue));
                AssertTextFits(window.HomeTodayNotesValue, window.HomeTodayCard);
                AssertTextFits(window.HomeTodayCaloriesValue, window.HomeTodayCard);
                Assert.Equal(width <= 1100 ? 1 : 0, Grid.GetRow(window.HomeTodayCard));
                var deltaPosition = window.HomeLatestDeltaPanel.TranslatePoint(new Point(), window.HomeLatestScorePanel);
                if (width == 1280)
                {
                    Assert.True(deltaPosition.X >= window.HomeLatestScorePanel.ActualWidth);
                    Assert.Equal(window.HomeLatestScorePanel.ActualHeight, deltaPosition.Y + window.HomeLatestDeltaPanel.ActualHeight, precision: 2);
                }
                else
                {
                    Assert.True(deltaPosition.Y + 0.5 >= window.HomeLatestScorePanel.ActualHeight,
                        $"Deltas start at {deltaPosition} relative to the {window.HomeLatestScorePanel.ActualHeight}-DIP score panel.");
                }
                Assert.Equal(TextWrapping.Wrap, window.HomeLatestSongTitle.TextWrapping);
                Assert.Equal(window.ViewModel.HomeLatestPlay!.SongTitle, window.HomeLatestSongTitle.Text);
                if (window.HomeLatestSongTitle.ActualHeight <= window.HomeLatestSongTitle.LineHeight)
                {
                    AssertTextFits(window.HomeLatestSongTitle, window.HomeLatestPlayCard);
                }
                Assert.Equal(latestScore, window.HomeScoreGauge.Value);
                Assert.Equal(1_000_000, window.HomeScoreGauge.Maximum);
                Assert.Equal(Localization.Get("AAA到達"), window.ViewModel.HomeLatestPlay.ScoreGoalDisplay);
                Assert.False(window.ViewModel.HomeLatestPlay.HasScoreGoal);
                Assert.Equal(5, window.ViewModel.HomeRecentPlays.Count);
                Assert.Equal(5, window.ViewModel.HomeBestUpdates.Count);
                var lists = FindVisualChildren<ItemsControl>(window.HomeListsGrid).ToArray();
                Assert.Contains(lists, list => ReferenceEquals(list.ItemsSource, window.ViewModel.HomeRecentPlays));
                Assert.Contains(lists, list => ReferenceEquals(list.ItemsSource, window.ViewModel.HomeBestUpdates));
                Assert.Equal(0, window.HomeScrollViewer.ScrollableWidth);
                var deltaPill = FindVisualChildren<Border>(window.HomeLatestDeltaPanel).First();
                Assert.Equal(new CornerRadius(12), deltaPill.CornerRadius);
                Assert.Equal(new Thickness(0), deltaPill.BorderThickness);
                Assert.Same(window.FindResource("DeltaUpBackgroundBrush"), deltaPill.Background);
                Assert.All(FindVisualChildren<TextBlock>(deltaPill), label =>
                {
                    Assert.Same(window.FindResource("PositiveDeltaBrush"), label.Foreground);
                    Assert.Equal(12, label.FontSize);
                });
                var updateRows = FindVisualChildren<Button>(window.HomeUpdatesPanel)
                    .Where(button => button.DataContext is HomePlayItem).ToArray();
                var firstUpdate = updateRows.First();
                var exOnly = updateRows.Single(button => button.DataContext is HomePlayItem { IsScoreBestUpdate: false, IsExScoreBestUpdate: true });
                Assert.Same(window.FindResource("PositiveDeltaBrush"),
                    Assert.IsType<TextBlock>(firstUpdate.Template.FindName("FeedScore", firstUpdate)).Foreground);
                Assert.Same(window.FindResource("TextSecondaryBrush"),
                    Assert.IsType<TextBlock>(firstUpdate.Template.FindName("FeedEx", firstUpdate)).Foreground);
                Assert.Same(window.FindResource("PositiveDeltaBrush"),
                    Assert.IsType<TextBlock>(exOnly.Template.FindName("FeedEx", exOnly)).Foreground);
                if (width == 1280 && height == 760 &&
                    Math.Abs(window.ActualWidth - width) < 1 && Math.Abs(window.ActualHeight - height) < 1)
                {
                    Assert.InRange(window.HomeScrollViewer.ScrollableHeight, 0, 1);
                }
                window.HomeScrollViewer.ScrollToEnd();
                DrainDispatcher(window.Dispatcher);
                if (width <= 1100)
                {
                    Assert.True(window.HomeScrollViewer.VerticalOffset > 0);
                }
                Assert.Equal(window.HomeScrollViewer.ScrollableHeight, window.HomeScrollViewer.VerticalOffset);

                window.HomeSummaryCopyButton.BringIntoView();
                DrainDispatcher(window.Dispatcher);
                var copyBottom = window.HomeSummaryCopyButton.TranslatePoint(
                    new Point(0, window.HomeSummaryCopyButton.ActualHeight), window.HomeScrollViewer);
                Assert.InRange(copyBottom.Y, 0, window.HomeScrollViewer.ViewportHeight + 1);
                window.HomeSummaryCopyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(window.ViewModel.HomeTodaySummaryCopyText, Clipboard.GetText());
                Assert.Equal(Localization.Get("コピーしました"), window.HomeSummaryCopyButton.Content);
                Assert.Contains(FindVisualChildren<TextBlock>(window.HomeSummaryCopyButton),
                    text => text.IsVisible && text.Text == Localization.Get("コピーしました"));

                var historyLink = FindVisualChildren<Button>(window.HomeHistoryPanel)
                    .Single(button => Equals(button.Content, Localization.Get("履歴を見る")));
                historyLink.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                Assert.Equal("Selected", window.HistoryNavigation.Tag);
                window.HomeNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                var bestLink = FindVisualChildren<Button>(window.HomeUpdatesPanel)
                    .Single(button => Equals(button.Content, Localization.Get("自己ベストを見る")));
                bestLink.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                Assert.Equal("Selected", window.BestNavigation.Tag);
                window.HomeNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                Assert.Equal("Selected", window.HomeNavigation.Tag);
                Assert.NotNull(window.HomeLatestPlayCard.DataContext);
            }
            finally
            {
                window?.PrepareForApplicationExit();
                window?.Close();
                ThemeManager.Apply(UserSettings.LightTheme);
                Localization.Configure(UserSettings.JapaneseLanguage);
            }
        });
    }

    [Fact]
    public void Home_feed_rows_open_their_records_and_keep_their_back_target()
    {
        using var fixture = new DatabaseFixture();
        fixture.AddMasterSongAndChart("double", "Double chart", "Artist", "double-chart",
            playStyle: "DOUBLE", difficulty: "CHALLENGE", level: 18);
        fixture.AddPlay("earlier-double", "2026-07-10T02:00:00Z", 950_000, 1000, "double", "double-chart");
        fixture.AddPlay("home-target", "2026-07-11T02:00:00Z", 980_000, 1200, "double", "double-chart");
        fixture.AddPlay("latest-single", "2026-07-12T02:00:00Z", 990_000, 1300);
        applicationFixture.Run(() =>
        {
            PrepareStartupResources();
            using var scope = new Issue293WindowScope(new MainWindow(StartupPaths(fixture)));
            var window = scope.Window;
            var vm = window.ViewModel;
            vm.Load(fixture.ScorePath, fixture.MasterPath, fixture.CatalogPath, persist: false);
            vm.BestPlayStyleFilter = "SINGLE";
            vm.BestLevelFilter = "level_17";
            window.Show();
            DrainDispatcher(window.Dispatcher);
            var bestRows = vm.ChartBests.ToArray();

            static Button FindHomeRow(FrameworkElement panel, string playId) =>
                FindVisualChildren<Button>(panel).Single(button =>
                    button.DataContext is HomePlayItem { Play.PlayId: var id } && id == playId);

            FindHomeRow(window.HomeUpdatesPanel, "home-target").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            DrainDispatcher(window.Dispatcher);
            Assert.Equal(2, window.ContentTabs.SelectedIndex);
            Assert.Equal(Localization.Get("楽曲・譜面詳細"), window.PageTitle.Text);
            Assert.Equal("Double chart", window.ChartDetailTitleText.Text);
            Assert.Equal("double-chart", vm.ChartDetailChart?.ChartId);
            Assert.Equal("← ホームに戻る", window.PageBackButton.Content);
            Assert.Same(window.FindResource("SecondaryButtonStyle"), window.PageBackButton.Style);
            Assert.Equal(32, window.PageBackButton.MinHeight);
            Assert.Equal(new Thickness(12, 5, 12, 5), window.PageBackButton.Padding);
            Assert.Equal(12.5, window.PageBackButton.FontSize);
            Assert.Contains(FindVisualChildren<TextBlock>(window.PageBackButton),
                text => text.IsVisible && text.Text == "← ホームに戻る");
            Assert.Equal("Selected", window.HomeNavigation.Tag);
            Assert.Equal("SINGLE", vm.BestPlayStyleFilter);
            Assert.Equal("level_17", vm.BestLevelFilter);
            Assert.Equal(bestRows, vm.ChartBests);
            Assert.Null(vm.SelectedChartBest);
            window.PageBackButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            DrainDispatcher(window.Dispatcher);
            Assert.Equal(0, window.ContentTabs.SelectedIndex);
            Assert.Equal(Visibility.Collapsed, window.PageBackButton.Visibility);

            FindHomeRow(window.HomeHistoryPanel, "home-target").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            DrainDispatcher(window.Dispatcher);
            Assert.Equal(3, window.ContentTabs.SelectedIndex);
            Assert.Equal("← ホームに戻る", window.PageBackButton.Content);
            Assert.Equal("home-target", vm.SelectedPlay?.PlayId);
            Assert.Same(vm.SelectedPlay, window.RecentPlayGrid.SelectedItem);
            Assert.Same(vm.SelectedPlay, window.HistoryDetailGrid.DataContext);
            Assert.NotNull(window.RecentPlayGrid.ItemContainerGenerator.ContainerFromItem(vm.SelectedPlay));
            window.HistoryChartDetailButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            DrainDispatcher(window.Dispatcher);
            Assert.Equal(2, window.ContentTabs.SelectedIndex);
            Assert.Equal("double-chart", vm.ChartDetailChart?.ChartId);
            Assert.Equal("Selected", window.HistoryNavigation.Tag);
            window.PageBackButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            DrainDispatcher(window.Dispatcher);
            Assert.Equal(3, window.ContentTabs.SelectedIndex);
            Assert.Equal("← ホームに戻る", window.PageBackButton.Content);
            Assert.Equal("home-target", vm.SelectedPlay?.PlayId);
            window.PageBackButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            DrainDispatcher(window.Dispatcher);
            Assert.Equal(0, window.ContentTabs.SelectedIndex);

            FindHomeRow(window.HomeHistoryPanel, "home-target").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.HistoryNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(3, window.ContentTabs.SelectedIndex);
            Assert.Equal(Visibility.Collapsed, window.PageBackButton.Visibility);
            window.HomeNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            DrainDispatcher(window.Dispatcher);
            FindHomeRow(window.HomeUpdatesPanel, "home-target").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.SettingsNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(5, window.ContentTabs.SelectedIndex);
            Assert.Equal(MainViewModel.NavigationOrigin.None, vm.BackOrigin);
            Assert.Equal(Visibility.Collapsed, window.PageBackButton.Visibility);
        });
    }

    [Theory]
    [InlineData("ja", "dark", 1280, 760)]
    [InlineData("en", "light", 1280, 760)]
    [InlineData("ko", "dark", 960, 640)]
    public void Empty_home_shows_guidance_without_a_difficulty_stripe(
        string language, string theme, double width, double height)
    {
        using var fixture = new DatabaseFixture();
        applicationFixture.Run(() =>
        {
            PrepareStartupResources();
            Localization.Configure(language);
            ThemeManager.Apply(theme);
            try
            {
                using var scope = new Issue293WindowScope(new MainWindow(StartupPaths(fixture))
                {
                    MinWidth = width,
                    MinHeight = height,
                    Width = width,
                    Height = height,
                });
                var window = scope.Window;
                window.ViewModel.Load(fixture.ScorePath, fixture.MasterPath, fixture.CatalogPath, persist: false);
                window.Show();
                DrainDispatcher(window.Dispatcher);
                Assert.All(new[]
                {
                    "まだプレーの記録がありません。ゲームのリザルト画面から自動で記録します。",
                    "自己ベスト更新はまだありません",
                }, message => Assert.Contains(FindVisualChildren<TextBlock>(window.HomeScrollViewer),
                    text => text.IsVisible && text.Text == Localization.Get(message)));
                Assert.Equal(Visibility.Collapsed, window.HomeLatestDifficultyStripe.Visibility);
                Assert.Same(window.FindResource("SurfacePrimaryBrush"), window.HomeLatestPlayCard.Background);
                Assert.Equal(0, window.HomeScrollViewer.ScrollableWidth);
            }
            finally
            {
                ThemeManager.Apply(UserSettings.LightTheme);
                Localization.Configure(UserSettings.JapaneseLanguage);
            }
        });
    }

    [Fact]
    public void Rail_has_six_product_screens_and_a_debug_only_developer_entry()
    {
        using var fixture = new DatabaseFixture();
        applicationFixture.Run(() =>
        {
            PrepareStartupResources();
            using var scope = new Issue293WindowScope(new MainWindow(StartupPaths(fixture)));
            var window = scope.Window;
            var railButtons = window.RailMenu.Children.OfType<Button>().ToArray();
            var productScreens = new[]
            {
                window.HomeNavigation, window.BestNavigation, window.HistoryNavigation,
                window.FlareSkillNavigation, window.SettingsNavigation, window.DataManagementNavigation,
            };
#if DEBUG
            Assert.Equal(productScreens, railButtons.Take(6));
            Assert.Equal(7, railButtons.Length);
            var developerEntry = railButtons[6];
            Assert.Equal("DeveloperOperationsNavigation", developerEntry.Name);
            var menu = Assert.IsType<ContextMenu>(Assert.IsType<Button>(developerEntry).ContextMenu);
            var actions = menu.Items.Cast<MenuItem>().ToArray();
            Assert.Equal(new[] { "1フレーム取得", "連続取得を開始", "単発保存" }, actions.Select(action => action.Header));
            Assert.All(actions, action => Assert.True(action.IsEnabled));
            window.ViewModel.SetMonitoringStartPending(true);
            Assert.All(actions, action => Assert.False(action.IsEnabled));
#else
            Assert.Equal(productScreens, railButtons);
            Assert.Null(typeof(MainWindow).GetMethod("AddDeveloperActions",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic));
#endif
        });
    }

    private sealed class Issue293WindowScope(MainWindow window) : IDisposable
    {
        public MainWindow Window { get; } = window;

        public void Dispose()
        {
            Window.PrepareForApplicationExit();
            Window.Close();
        }
    }

#if DEBUG
    [Theory]
    [InlineData("not-sqlite")]
    [InlineData("invalid-timestamp")]
    [InlineData("missing-table")]
    [InlineData("locked")]
    [InlineData("blocked-parent")]
    [InlineData("read-only")]
    [InlineData("read-only-pending")]
    public async Task Sync_state_failure_preserves_local_startup_history_and_formal_save(string failure)
    {
        using var fixture = new DatabaseFixture();
        fixture.AddPlay("existing", "2026-10-01T10:00:00+09:00", 900_000, 1_000);
        var paths = StartupPaths(fixture);
        paths.EnsureDefaultDirectories();
        new FileWebPlayerIdentityStore(paths.WebPlayerIdentityPath, paths.WebPlayerCredentialPath)
            .SaveRegistered("p_XXXXXXXXXXXXXXXXXXXXXX", "fixture-credential", "Existing player");
        File.WriteAllText(paths.WebPlayerCredentialPath + ".authorization", "preserved authorization fixture");
        if (failure == "read-only-pending")
        {
            new FileAppAuthorizationStore(paths.WebPlayerCredentialPath + ".authorization").Save(new(
                "fixture-authorization", "fixture-secret", "login", "p_XXXXXXXXXXXXXXXXXXXXXX",
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(10),
                State: AppAuthorizationState.CredentialActivationPending,
                Credential: "fixture-pending-credential"));
        }
        var protectedStatePath = paths.WebBestSyncStatePath;
        FileAttributes? originalStateAttributes = null;
        if (failure == "blocked-parent")
        {
            protectedStatePath = Path.Combine(paths.DataDirectory, "web-sync");
            File.WriteAllText(protectedStatePath, "preserved blocking file");
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(protectedStatePath)!);
            if (failure == "not-sqlite")
            {
                File.WriteAllText(protectedStatePath, "preserved non-SQLite fixture");
            }
            else
            {
                var stateStore = new SqliteWebBestSyncStateStore(protectedStatePath);
                stateStore.SetEnabled(true);
                if (failure is "read-only" or "read-only-pending")
                {
                    originalStateAttributes = File.GetAttributes(protectedStatePath);
                    File.SetAttributes(protectedStatePath, originalStateAttributes.Value | FileAttributes.ReadOnly);
                    // Reproduce a store whose read succeeds but whose write must be rejected.
                    Assert.True(stateStore.Load().Enabled);
                }
                if (failure is "invalid-timestamp" or "missing-table")
                {
                    using var connection = new SqliteConnection($"Data Source={protectedStatePath};Pooling=False");
                    connection.Open();
                    using var command = connection.CreateCommand();
                    command.CommandText = failure == "missing-table"
                        ? "DROP TABLE web_best_sync_entries;"
                        : "UPDATE web_best_sync_metadata SET last_success_at = 'invalid timestamp';";
                    command.ExecuteNonQuery();
                }
            }
        }
        var protectedFiles = new[] { fixture.ScorePath, fixture.MasterPath, fixture.CatalogPath,
            protectedStatePath, paths.WebPlayerIdentityPath, paths.WebPlayerCredentialPath,
            paths.WebPlayerCredentialPath + ".authorization" }
            .ToDictionary(path => path, File.ReadAllBytes);
        using var locked = failure == "locked"
            ? new FileStream(protectedStatePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)
            : null;
        using var handler = new StartupWebHandler();

        await applicationFixture.RunAsync(async () =>
        {
            MainWindow? window = null;
            try
            {
                PrepareStartupResources();
                window = new MainWindow(paths, handler);
                await window.RestoreSavedPathsAsync();
                window.Show();
                window.HistoryNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                Assert.Equal("existing", Assert.Single(window.ViewModel.Plays).PlayId);
                Assert.Single(window.RecentPlayGrid.Items.Cast<object>());
                Assert.True(window.ViewModel.CanRunDeveloperOperations);
                // Startup and browsing must leave the formal DB byte-for-byte unchanged.
                Assert.Equal(protectedFiles[fixture.ScorePath], File.ReadAllBytes(fixture.ScorePath));
                Assert.False(window.ViewModel.IsWebBestSyncAvailable);
                Assert.False(window.ViewModel.CanBeginWebAuthorization);
                Assert.False(window.ViewModel.CanSyncWebBestsNow);
                Assert.False(window.ViewModel.CanToggleWebSync);
                Assert.False(window.ViewModel.CanDeletePublicBests);
                Assert.False(window.ViewModel.CanReplaceWebBests);
                window.SettingsNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                Assert.Equal("Web同期状態を読み込めません", window.WebBestSyncStatusText.Text);
                Assert.Contains("Web送信を停止", window.WebBestSyncStatusMessageText.Text);
                Assert.Contains("再起動", window.WebBestSyncStatusMessageText.Text);
                Assert.Contains(paths.WebBestSyncStatePath, window.ViewModel.WebBestSyncDetails);
                if (failure is "read-only" or "read-only-pending")
                {
                    Assert.Contains("SQLite Error 8", window.ViewModel.WebBestSyncDetails);
                }
                Assert.False(string.IsNullOrWhiteSpace(window.ViewModel.WebBestSyncDetails));
                Assert.Equal("不明", window.ViewModel.WebBestSyncLastSuccessDisplay);
                Assert.False(window.ConnectWebAccountButton.IsEnabled);

                await window.ViewModel.ResumeWebBestSyncAsync();
                await window.ViewModel.ToggleWebBestSyncAsync();
                await window.ViewModel.SyncWebBestsNowAsync();
                await window.ViewModel.DeletePublicBestsAsync();
                await window.ViewModel.RefreshWebPlayerAsync();
                await window.ViewModel.BeginWebAuthorizationAsync(false, CancellationToken.None);
                await window.ViewModel.CompleteWebAuthorizationAsync();
                await window.ViewModel.CancelWebAuthorizationAsync();
                await window.ViewModel.ForgetInvalidWebIdentityAsync();
                Assert.Null(await window.ViewModel.PrepareWebBestReplacementAsync(CancellationToken.None));
                Assert.False(await window.ViewModel.ConfirmWebBestReplacementAsync(CancellationToken.None));
                await window.ViewModel.CancelWebBestReplacementAsync(CancellationToken.None);
                Assert.Equal(0, handler.RequestCount);
                // Exercise the real app-owned writer through the existing UI save entry.
                await window.ViewModel.SaveAndReloadConfiguredAsync(WriteStartupSaveWorkflow(fixture.DirectoryPath));
                Assert.Equal("プレーを保存しました", window.ViewModel.SaveStatusTitle);
                Assert.Equal(2, window.ViewModel.Plays.Count);
                Assert.Contains(window.ViewModel.Plays, play => play.PlayId == "existing");
                Assert.Contains(window.ViewModel.Plays, play => play.PlayId == "new-local-play");
                Assert.False(protectedFiles[fixture.ScorePath].SequenceEqual(File.ReadAllBytes(fixture.ScorePath)));
                Assert.Equal(0, handler.RequestCount);
                Assert.Equal("Web同期状態を読み込めません", window.ViewModel.WebBestSyncStatusTitle);
            }
            finally
            {
                window?.PrepareForApplicationExit();
                window?.Close();
                if (originalStateAttributes is { } attributes)
                {
                    File.SetAttributes(protectedStatePath, attributes);
                }
            }
        });
        locked?.Dispose();
        foreach (var (path, bytes) in protectedFiles.Where(item => item.Key != fixture.ScorePath))
        {
            Assert.Equal(bytes, File.ReadAllBytes(path));
        }
    }
#endif

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Healthy_sync_startup_preserves_unregistered_off_and_enabled_states(bool registered, bool enabled)
    {
        using var fixture = new DatabaseFixture();
        var paths = StartupPaths(fixture);
        paths.EnsureDefaultDirectories();
        if (registered)
        {
            new FileWebPlayerIdentityStore(paths.WebPlayerIdentityPath, paths.WebPlayerCredentialPath)
                .SaveRegistered("p_XXXXXXXXXXXXXXXXXXXXXX", "fixture-credential", "Existing player");
            new SqliteWebBestSyncStateStore(paths.WebBestSyncStatePath).SetEnabled(enabled);
        }
        var initialSyncBytes = registered ? File.ReadAllBytes(paths.WebBestSyncStatePath) : null;
        using var handler = new StartupWebHandler();
        await applicationFixture.RunAsync(async () =>
        {
            MainWindow? window = null;
            try
            {
                PrepareStartupResources();
                window = new MainWindow(paths, handler);
                await window.RestoreSavedPathsAsync();
                if (initialSyncBytes is not null)
                {
                    Assert.Equal(initialSyncBytes, File.ReadAllBytes(paths.WebBestSyncStatePath));
                }
                Assert.True(window.ViewModel.HasData);
                Assert.True(window.ViewModel.IsWebBestSyncAvailable);
                Assert.Equal(enabled, window.ViewModel.WebBestSyncEnabled);
                Assert.Equal(registered, window.ViewModel.CanToggleWebSync);
                Assert.Equal(enabled, window.ViewModel.CanSyncWebBestsNow);
                await window.ViewModel.ResumeWebBestSyncAsync();
                Assert.Equal(enabled ? 1 : 0, handler.RequestCount);
                Assert.Equal(Localization.Get(enabled ? "同期済み" : registered ? "送信停止中（公開は継続）" : "連携停止中"), window.ViewModel.WebBestSyncStatusTitle);
            }
            finally
            {
                window?.PrepareForApplicationExit();
                window?.Close();
            }
        });
    }

    private static ViewerDatabasePaths StartupPaths(DatabaseFixture fixture) => new(
        ViewerDatabaseEnvironment.Development, fixture.DirectoryPath, fixture.MasterPath,
        fixture.CatalogPath, fixture.ScorePath, null, Path.Combine(fixture.DirectoryPath, "data"),
        Path.Combine(fixture.DirectoryPath, "logs"), Path.Combine(fixture.DirectoryPath, "viewer-settings.json"));

    private static void PrepareStartupResources()
    {
        foreach (var resourceName in new[] { "Theme.xaml", "Components.xaml", "Strings.xaml" })
        {
            Application.Current.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"/DDRGpScoreViewer;component/Resources/{resourceName}", UriKind.Relative),
            });
        }
        Localization.Configure(UserSettings.JapaneseLanguage);
    }

    private sealed class StartupWebHandler : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            Assert.Equal("/api/v1/me", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"public_player_id":"p_XXXXXXXXXXXXXXXXXXXXXX","display_name":"Existing player"}
                    """, Encoding.UTF8, "application/json"),
            });
        }
    }

#if DEBUG
    private static string WriteStartupSaveWorkflow(string root)
    {
        var path = Path.Combine(root, "workflow.json");
        File.WriteAllText(path, """
            {"workflow_schema_version":1,"analysis_detail":null,"save_input":{
              "input_schema_version":1,"candidate_material":{},
              "capture_id":"new-capture","capture_hash":"sha256:new-capture",
              "captured_at":"2026-10-17T10:00:00+09:00","source_kind":"manual","source_path":"fixture",
              "analysis_id":"new-analysis","event_type":"confirmed","confirmed_result":true,"duplicate":false,
              "confirmation_mode":"manual","identity_signal_status":"reviewed","digit_review_status":"reviewed",
              "analysis_confidence":0.99,"analysis_summary_json":"{}","app_version":"test",
              "formal_play":{"play_id":"new-local-play","played_at":"2026-10-17T10:00:00+09:00",
                "master_version":"master-v1","song_id":"song-1","chart_id":"chart-1","score":950000,
                "max_combo":456,"marvelous":400,"perfect":40,"great":10,"good":4,"miss":2,"ex_score":1750,
                "rank":"AAA","clear_type":"CLEAR","flare_rank":null,"ok":null,"calories":null,
                "duplicate_key":"play:v1:new-local-play"},
              "exclusion":null,"manifest_image_path":"","frame_index":null,"timestamp_ms":null,
              "candidate_duration_ms":null,"log_path":""}}
            """, new UTF8Encoding(false));
        return path;
    }
#endif

    [Fact]
    public void Applying_localization_keeps_recycled_data_grid_row_display_bound()
    {
        applicationFixture.Run(() =>
        {
            Window? window = null;
            try
            {
                var items = Enumerable.Range(0, 20)
                    .Select(index => new GridItem($"song-{index:D2}"))
                    .ToArray();
                var dataGrid = new DataGrid
                {
                    AutoGenerateColumns = false,
                    CanUserAddRows = false,
                    EnableRowVirtualization = true,
                    Height = 80,
                    ItemsSource = items,
                    RowHeight = 40,
                };
                VirtualizingPanel.SetIsVirtualizing(dataGrid, true);
                VirtualizingPanel.SetVirtualizationMode(dataGrid, VirtualizationMode.Recycling);
                dataGrid.Columns.Add(new DataGridTextColumn
                {
                    Binding = new Binding(nameof(GridItem.Display)),
                });
                window = new Window
                {
                    Content = dataGrid,
                    Height = 120,
                    Width = 240,
                };
                window.Show();
                window.UpdateLayout();

                var realizedRows = FindVisualChildren<DataGridRow>(dataGrid).ToHashSet();
                var realizedDisplays = realizedRows
                    .Select(row => FindVisualChildren<TextBlock>(row).Single())
                    .ToHashSet();
                Assert.Contains(
                    realizedDisplays,
                    display => display.Text == items[0].Display);

                Localization.ApplyToWindow(window);
                var scrollViewer = FindVisualChildren<ScrollViewer>(dataGrid).Single();
                scrollViewer.ScrollToEnd();
                window.UpdateLayout();

                var recycledRow = (DataGridRow)dataGrid.ItemContainerGenerator.ContainerFromItem(items[^1]);
                var recycledDisplay = FindVisualChildren<TextBlock>(recycledRow).Single();
                Assert.Contains(recycledRow, realizedRows);
                Assert.Contains(recycledDisplay, realizedDisplays);
                Assert.Same(items[^1], recycledRow.DataContext);
                Assert.Equal(items[^1].Display, recycledDisplay.Text);
            }
            finally
            {
                window?.Close();
            }
        });
    }

    [Fact]
    public void Applying_localization_keeps_combo_box_selection_display_bound()
    {
        applicationFixture.Run(() =>
        {
            Window? window = null;
            try
            {
                window = new Window
                {
                    Width = 240,
                    Height = 120,
                };
                var comboBox = new ComboBox
                {
                    ItemsSource = new[]
                    {
                        new LocalizedOption(UserSettings.HomeStartupPage, "ホーム"),
                        new LocalizedOption(UserSettings.BestStartupPage, "自己ベスト"),
                    },
                    DisplayMemberPath = nameof(LocalizedOption.Display),
                };
                window.Content = comboBox;
                window.Show();
                comboBox.SelectedIndex = 0;
                window.UpdateLayout();

                Localization.ApplyToWindow(window);
                comboBox.SelectedIndex = 1;
                window.UpdateLayout();

                var display = FindVisualChildren<TextBlock>(comboBox)
                    .Single(textBlock => !string.IsNullOrWhiteSpace(textBlock.Text));
                Assert.Equal("自己ベスト", display.Text);
            }
            finally
            {
                window?.Close();
            }
        });
    }

    [Fact]
    public void Common_control_styles_keep_keyboard_focus_visible_without_resizing()
    {
        using var databaseFixture = new DatabaseFixture();
        applicationFixture.Run(() =>
        {
            MainWindow? resourceWindow = null;
            Window? host = null;
            try
            {
                Localization.Configure(UserSettings.JapaneseLanguage);
                foreach (var resourceName in new[] { "Theme.xaml", "Components.xaml", "Strings.xaml" })
                {
                    Application.Current.Resources.MergedDictionaries.Add(
                        new ResourceDictionary
                        {
                            Source = new Uri(
                                $"/DDRGpScoreViewer;component/Resources/{resourceName}",
                                UriKind.Relative),
                        });
                }

                resourceWindow = new MainWindow(
                    new ViewerDatabasePaths(
                        ViewerDatabaseEnvironment.Development,
                        databaseFixture.DirectoryPath,
                        databaseFixture.MasterPath,
                        databaseFixture.CatalogPath,
                        databaseFixture.ScorePath,
                        Path.Combine(databaseFixture.DirectoryPath, "evaluation.db"),
                        Path.Combine(databaseFixture.DirectoryPath, "data"),
                        Path.Combine(databaseFixture.DirectoryPath, "logs"),
                        Path.Combine(databaseFixture.DirectoryPath, "viewer-settings.json")));

                var primaryButton = new Button
                {
                    Content = "Primary",
                    Style = (Style)resourceWindow.FindResource("PrimaryButtonStyle"),
                };
                var selectedSegment = new Button
                {
                    Content = "SP",
                    Tag = "Selected",
                    Style = (Style)resourceWindow.FindResource("BestSegmentButtonStyle"),
                };
                var disabledLink = new Button
                {
                    Content = "Disabled link",
                    IsEnabled = false,
                    Style = (Style)resourceWindow.FindResource("HomeSectionLinkStyle"),
                };
                var titleSearch = new TextBox
                {
                    Text = "Search",
                    Style = (Style)resourceWindow.FindResource("BestTitleSearchTextBoxStyle"),
                };
                var options = new ListBox
                {
                    Height = 48,
                    ItemContainerStyle = (Style)resourceWindow.FindResource("BestAxisOptionStyle"),
                    ItemsSource = new[] { "Option" },
                    SelectedIndex = 0,
                };
                host = new Window
                {
                    Width = 480,
                    Height = 220,
                    Content = new StackPanel
                    {
                        Children =
                        {
                            primaryButton,
                            selectedSegment,
                            disabledLink,
                            titleSearch,
                            options,
                        },
                    },
                };
                host.Show();
                host.Activate();
                host.UpdateLayout();

                var focusVisualStyle = Application.Current.FindResource("ControlFocusVisualStyle");
                foreach (var styleKey in new[]
                         {
                             "PrimaryButtonStyle",
                             "SidebarButtonStyle",
                             "HomeSectionLinkStyle",
                             "SecondaryButtonStyle",
                             "BestStyleButtonStyle",
                             "BestSegmentButtonStyle",
                             "BestBrowseTabButtonStyle",
                             "BestAxisChangeButtonStyle",
                             "BestTitleSearchTextBoxStyle",
                             "BestAxisOptionStyle",
                             "SettingsSinglePlayStyleButtonStyle",
                             "SettingsDoublePlayStyleButtonStyle",
                         })
                {
                    var style = Assert.IsType<Style>(resourceWindow.FindResource(styleKey));
                    Assert.Same(
                        focusVisualStyle,
                        FindStyleSetterValue(style, Control.FocusVisualStyleProperty));
                }

                Assert.Same(focusVisualStyle, primaryButton.FocusVisualStyle);
                Assert.Same(focusVisualStyle, titleSearch.FocusVisualStyle);

                var selectedSegmentBorder = Assert.IsType<Border>(
                    selectedSegment.Template.FindName("SegmentButtonBorder", selectedSegment));
                Assert.Equal(new Thickness(2), selectedSegmentBorder.BorderThickness);
                Assert.Equal(
                    ((SolidColorBrush)resourceWindow.FindResource("AccentPrimaryBrush")).Color,
                    Assert.IsType<SolidColorBrush>(selectedSegmentBorder.BorderBrush).Color);
                Assert.Equal(0.6, disabledLink.Opacity, precision: 3);

                var listItem = Assert.IsType<ListBoxItem>(
                    options.ItemContainerGenerator.ContainerFromIndex(0));
                Assert.Same(focusVisualStyle, listItem.FocusVisualStyle);
                Assert.True(listItem.IsSelected);
                Assert.Same(resourceWindow.FindResource("AccentSolidBrush"), listItem.Background);
                Assert.Same(resourceWindow.FindResource("PrimaryButtonTextBrush"), listItem.Foreground);

                var primaryWidth = primaryButton.ActualWidth;
                var primaryHeight = primaryButton.ActualHeight;
                Assert.True(primaryButton.Focus());
                host.UpdateLayout();
                Assert.Equal(primaryWidth, primaryButton.ActualWidth, precision: 3);
                Assert.Equal(primaryHeight, primaryButton.ActualHeight, precision: 3);

                var searchWidth = titleSearch.ActualWidth;
                var searchHeight = titleSearch.ActualHeight;
                Assert.True(titleSearch.Focus());
                host.UpdateLayout();
                Assert.Equal(searchWidth, titleSearch.ActualWidth, precision: 3);
                Assert.Equal(searchHeight, titleSearch.ActualHeight, precision: 3);

                Assert.True(listItem.Focus());
                host.UpdateLayout();
                Assert.True(listItem.IsSelected);

                primaryButton.IsEnabled = false;
                host.UpdateLayout();
                var primaryBorder = Assert.IsType<Border>(
                    primaryButton.Template.FindName("ButtonBorder", primaryButton));
                var disabledBackground = Assert.IsType<SolidColorBrush>(
                    resourceWindow.FindResource("SurfaceSecondaryBrush"));
                var renderedBackground = Assert.IsType<SolidColorBrush>(primaryBorder.Background);
                Assert.Equal(disabledBackground.Color, renderedBackground.Color);
                Assert.Equal(
                    ((SolidColorBrush)resourceWindow.FindResource("TextMutedBrush")).Color,
                    ((SolidColorBrush)primaryButton.Foreground).Color);

                Assert.True(titleSearch.Focus());
                host.UpdateLayout();
                selectedSegmentBorder = Assert.IsType<Border>(
                    selectedSegment.Template.FindName("SegmentButtonBorder", selectedSegment));
                Assert.Equal(
                    ((SolidColorBrush)resourceWindow.FindResource("AccentPrimaryBrush")).Color,
                    Assert.IsType<SolidColorBrush>(selectedSegmentBorder.BorderBrush).Color);
            }
            finally
            {
                host?.Close();
                resourceWindow?.PrepareForApplicationExit();
                resourceWindow?.Close();
            }
        });
    }

    [Fact]
    public void Monitoring_status_card_tracks_state_reason_and_available_actions()
    {
        using var databaseFixture = new DatabaseFixture();
        applicationFixture.Run(() =>
        {
            MainWindow? window = null;
            try
            {
                Localization.Configure(UserSettings.JapaneseLanguage);
                foreach (var resourceName in new[] { "Theme.xaml", "Components.xaml", "Strings.xaml" })
                {
                    Application.Current.Resources.MergedDictionaries.Add(
                        new ResourceDictionary
                        {
                            Source = new Uri(
                                $"/DDRGpScoreViewer;component/Resources/{resourceName}",
                                UriKind.Relative),
                        });
                }

                window = new MainWindow(
                    new ViewerDatabasePaths(
                        ViewerDatabaseEnvironment.Development,
                        databaseFixture.DirectoryPath,
                        databaseFixture.MasterPath,
                        databaseFixture.CatalogPath,
                        databaseFixture.ScorePath,
                        Path.Combine(databaseFixture.DirectoryPath, "evaluation.db"),
                        Path.Combine(databaseFixture.DirectoryPath, "data"),
                        Path.Combine(databaseFixture.DirectoryPath, "logs"),
                        Path.Combine(databaseFixture.DirectoryPath, "viewer-settings.json")))
                {
                    Width = 960,
                    Height = 640,
                };
                window.Show();
                window.UpdateLayout();

                Assert.Equal(960, window.MinWidth);
                Assert.Equal(640, window.MinHeight);
                Assert.Equal("待機中", window.MonitoringStateText.Text);
                Assert.Equal("—", window.MonitoringReasonText.Text);
                Assert.Contains(window.MonitoringStatusCard,
                    FindVisualChildren<Border>(window.NavigationRail));
                Assert.DoesNotContain(window.MonitoringStatusCard,
                    FindVisualChildren<Border>(window.MainContentGrid));
                Assert.Equal("待機中 — —", AutomationProperties.GetName(window.MonitoringStatusSummary));
                Assert.IsType<ToolTip>(window.MonitoringStatusSummary.ToolTip);
                Assert.True(window.MonitoringStatusSummary.Focusable);
                Assert.True(ToolTipService.GetShowsToolTipOnKeyboardFocus(window.MonitoringStatusSummary));
                window.Activate();
                var lastRailButton = window.RailMenu.Children.OfType<Button>().Last();
                Assert.True(lastRailButton.Focus());
                Assert.True(lastRailButton.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)));
                Assert.Same(window.MonitoringStatusSummary, Keyboard.FocusedElement);
                Assert.False(window.MonitoringStatusFullText.IsVisible);
                Assert.False(window.MonitoringStateText.IsVisible);
                Assert.False(window.MonitoringReasonText.IsVisible);
                Assert.Equal(10, window.MonitoringStateIndicator.ActualWidth);
                Assert.Equal(10, window.MonitoringStateIndicator.ActualHeight);
                var dot = window.MonitoringStateIndicator.TranslatePoint(new Point(5, 5), window.MonitoringStatusSummary);
                Assert.Equal(window.MonitoringStatusSummary.ActualWidth / 2, dot.X, precision: 2);
                Assert.Equal(window.MonitoringStatusSummary.ActualHeight / 2, dot.Y, precision: 2);
                Assert.Equal(TextWrapping.Wrap, window.MonitoringReasonText.TextWrapping);
                Assert.Equal(Visibility.Collapsed, window.StartMonitoringButton.Visibility);
                Assert.Equal("自動記録を始める", window.StartMonitoringButton.Content);
                Assert.True(window.StartMonitoringButton.IsEnabled);
                Assert.Equal(Visibility.Collapsed, window.StopMonitoringButton.Visibility);
                Assert.False(window.StopMonitoringButton.IsEnabled);
                Assert.Equal(
                    Color.FromRgb(3, 105, 161),
                    Assert.IsType<SolidColorBrush>(window.MonitoringStateIndicator.Fill).Color);
                Assert.Same(window.FindResource("TextPrimaryBrush"), window.MonitoringStateText.Foreground);

                window.ViewModel.StartMonitoringOnLaunch = false;
                Assert.True(window.ViewModel.SaveUserSettings());
                DrainDispatcher(window.Dispatcher);
                Assert.True(window.StartMonitoringButton.IsVisible && window.StartMonitoringButton.IsEnabled);
                Assert.Equal("自動記録を始める", window.StartMonitoringButton.Content);
                Assert.True(window.StartMonitoringButton.ActualWidth <= window.MonitoringStatusCard.ActualWidth);

                window.ViewModel.StopContinuousCaptureAsync().GetAwaiter().GetResult();
                DrainDispatcher(window.Dispatcher);

                Assert.Equal("自動記録を一時停止中", window.MonitoringStateText.Text);
                Assert.Equal(Visibility.Visible, window.StartMonitoringButton.Visibility);
                Assert.Equal("自動記録を再開", window.StartMonitoringButton.Content);
                Assert.True(window.StartMonitoringButton.IsEnabled);
                Assert.Equal(Visibility.Collapsed, window.StopMonitoringButton.Visibility);
                Assert.False(window.StopMonitoringButton.IsEnabled);

                Assert.True(window.StartMonitoringButton.ActualWidth <= window.MonitoringStatusCard.ActualWidth);
                Assert.Equal(window.StartMonitoringButton.Content, AutomationProperties.GetName(window.StartMonitoringButton));

                var viewModelType = typeof(MainViewModel);
                var setMonitoringState = viewModelType.GetMethod("SetMonitoringState",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                var capturing = viewModelType.GetProperty(nameof(MainViewModel.IsContinuousCapturing))!;
                capturing.SetValue(window.ViewModel, true);
                setMonitoringState.Invoke(window.ViewModel, [MonitoringState.Monitoring, "リザルト画面を待っています。"]);
                DrainDispatcher(window.Dispatcher);
                Assert.True(window.StopMonitoringButton.IsVisible && window.StopMonitoringButton.IsEnabled);
                Assert.True(window.StopMonitoringButton.ActualWidth <= window.MonitoringStatusCard.ActualWidth);
                Assert.Equal(window.StopMonitoringButton.Content, AutomationProperties.GetName(window.StopMonitoringButton));
                Assert.False(window.StartMonitoringButton.IsVisible);
                capturing.SetValue(window.ViewModel, false);

                // WPF can constrain Width to the desktop work area unless the test sets MinWidth.
                window.MinWidth = 1280;
                window.Width = 1280;
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(1280, window.ActualWidth);
                const string failureReason = "ゲーム画面のサイズが変わったため、自動記録を止めました。ゲーム画面を1280×720に戻してください。";
                foreach (var state in new[]
                         {
                             MonitoringState.Blocked, MonitoringState.CaptureFailed, MonitoringState.WorkflowFailed,
                             MonitoringState.TargetClosed, MonitoringState.DeviceLost, MonitoringState.Resized,
                         })
                {
                    setMonitoringState.Invoke(window.ViewModel, [state, failureReason]);
                    DrainDispatcher(window.Dispatcher);
                    Assert.Same(window.FindResource("NotificationWarningBackgroundBrush"), window.MonitoringStatusCard.Background);
                    Assert.Same(window.FindResource("NotificationWarningBorderBrush"), window.MonitoringStatusCard.BorderBrush);
                }
                Assert.Equal(failureReason, window.MonitoringReasonText.Text);
                Assert.True(window.MonitoringReasonText.IsVisible);
                Assert.Equal(TextTrimming.None, window.MonitoringReasonText.TextTrimming);
                Assert.True(window.MonitoringReasonText.ActualHeight > window.MonitoringReasonText.FontSize * 2);
                Assert.DoesNotContain(FindVisualChildren<TextBlock>(window.MainContentGrid),
                    text => text.IsVisible && text.Text == failureReason);

                window.ViewModel.RequestApplicationExit();
                DrainDispatcher(window.Dispatcher);

                Assert.Equal("アプリを終了しています", window.MonitoringStateText.Text);
                Assert.Same(window.FindResource("SurfacePrimaryBrush"), window.MonitoringStatusCard.Background);
                Assert.Same(window.FindResource("BorderDefaultBrush"), window.MonitoringStatusCard.BorderBrush);
                Assert.Contains("アプリを終了", window.MonitoringReasonText.Text, StringComparison.Ordinal);
                Assert.Equal(Visibility.Collapsed, window.StartMonitoringButton.Visibility);
                Assert.False(window.StartMonitoringButton.IsEnabled);
                Assert.Equal(Visibility.Collapsed, window.StopMonitoringButton.Visibility);
                Assert.False(window.StopMonitoringButton.IsEnabled);
                Assert.Equal(
                    Color.FromRgb(71, 85, 105),
                    Assert.IsType<SolidColorBrush>(window.MonitoringStateIndicator.Fill).Color);
                Assert.Same(window.FindResource("TextPrimaryBrush"), window.MonitoringStateText.Foreground);
            }
            finally
            {
                if (window is not null)
                {
                    window.PrepareForApplicationExit();
                    window.Close();
                }
            }
        });
    }

    [Theory]
    [InlineData("ja", "light", 1280, 760)]
    [InlineData("en", "dark", 960, 640)]
    [InlineData("ko", "light", 960, 640)]
    public void Best_candidates_share_codes_across_sizes_and_keep_modes_and_focus_reachable(
        string language, string theme, double width, double height)
    {
        using var fixture = new DatabaseFixture();
        fixture.AddPlay("goal-label", "2026-10-01T12:00:00Z", 980_000, 1_000);
        applicationFixture.Run(() =>
        {
            MainWindow? window = null;
            try
            {
                PrepareStartupResources();
                Localization.Configure(language);
                ThemeManager.Apply(theme);
                window = new MainWindow(StartupPaths(fixture)) { Width = width, Height = height };
                window.ViewModel.Load(fixture.ScorePath, fixture.MasterPath, fixture.CatalogPath, persist: false);
                window.Show();
                window.BestNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                var vm = window.ViewModel;
                Assert.Equal(0, Grid.GetRow(window.BestRibbonCard));
                Assert.True(window.BestChartGrid.ActualHeight > 180);
                window.BestVersionModeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(UserSettings.SupportedBestVersions, vm.BestVersionOptions.Select(option => option.Code));
                foreach (var option in vm.BestVersionOptions)
                {
                    window.BestVersionOptionsGrid.SelectedValue = option.Code;
                    DrainDispatcher(window.Dispatcher);
                    Assert.Equal(option.Code, vm.BestVersionFilter);
                    Assert.Equal(option.Code, window.BestVersionComboBox.SelectedValue);
                    Assert.Same(vm.BestVersionOptions, window.BestVersionOptionsGrid.ItemsSource);
                    Assert.Same(vm.BestVersionOptions, window.BestVersionComboBox.ItemsSource);
                    Localization.ApplyToWindow(window);
                    Assert.Equal(option.Display, ((LocalizedOption)window.BestVersionComboBox.SelectedItem).Display);
                }
                // CI desktops may be narrower than 1280; keep this WPF window at the tested logical width.
                window.MinWidth = 1280;
                window.Width = 1280;
                DrainDispatcher(window.Dispatcher);
                Assert.True(window.BestVersionOptionsGrid.IsVisible);
                var candidate = (ListBoxItem)window.BestVersionOptionsGrid.ItemContainerGenerator.ContainerFromIndex(0);
                candidate.Focus();
                window.BestVersionOptionsGrid.SelectedIndex = 0;
                DrainDispatcher(window.Dispatcher);
                Assert.True(window.BestVersionOptionsGrid.IsKeyboardFocusWithin);
                Assert.True(candidate.IsVisible);
                window.MinWidth = 960;
                window.Width = 960;
                DrainDispatcher(window.Dispatcher);
                Assert.True(window.BestVersionComboBox.IsVisible);
                window.BestVersionComboBox.SelectedIndex = vm.BestVersionOptions.Count - 1;
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(((LocalizedOption)window.BestVersionComboBox.SelectedItem).Code, vm.BestVersionFilter);
                Assert.Equal(vm.BestVersionFilter, window.BestVersionOptionsGrid.SelectedValue);
                window.BestLevelModeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                foreach (var option in vm.BestLevelOptions)
                {
                    window.BestLevelOptionsGrid.SelectedValue = option.Code;
                    DrainDispatcher(window.Dispatcher);
                    Assert.Equal(option.Code, window.BestLevelOptionsGrid.SelectedValue);
                    Assert.Equal(option.Code, vm.BestLevelFilter);
                }
                window.BestGoalModeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                Assert.True(window.BestGoalOptionsGrid.IsVisible);
                Assert.Equal(Localization.Get("目標"), System.Windows.Automation.AutomationProperties.GetName(window.BestGoalOptionsGrid));
                var goalChart = Assert.Single(vm.ChartBests);
                var goalText = FindVisualChildren<TextBlock>(window.BestChartGrid)
                    .Single(text => text.Text == goalChart.GoalRemainingScoreDisplay);
                var goalRow = (DataGridRow)window.BestChartGrid.ItemContainerGenerator.ContainerFromItem(goalChart);
                var textTop = goalText.TranslatePoint(new Point(), goalRow).Y;
                Assert.True(textTop >= 0 && textTop + goalText.ActualHeight <= goalRow.ActualHeight);
                Assert.Equal(TextTrimming.None, goalText.TextTrimming);
                Assert.Equal(Visibility.Collapsed, window.BestAttainmentBar.Visibility);
                Assert.False(window.BestSortComboBox.IsVisible);
                Assert.Equal(Visibility.Visible, window.BestChartGrid.Columns[3].Visibility);
                window.BestGoalOptionsGrid.SelectedValue = "AA+";
                Assert.Equal("AA+", vm.BestGoalFilter);
                window.BestTitleModeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.BestTitleSearchTextBox.Text = "not-a-song";
                DrainDispatcher(window.Dispatcher);
                Assert.True(window.BestTitleSearchTextBox.IsVisible);
                Assert.Empty(vm.ChartBests);
                Assert.Equal(Visibility.Visible, window.BestEmptyStatePanel.Visibility);
                Assert.Equal(Visibility.Collapsed, window.BestAttainmentBar.Visibility);
                Assert.True(window.BestSortComboBox.IsVisible);
            }
            finally
            {
                window?.PrepareForApplicationExit();
                window?.Close();
                Localization.Configure("ja");
                ThemeManager.Apply("light");
            }
        });
    }

    [Theory]
    [InlineData("ja", "light", 1280, 760)]
    [InlineData("en", "dark", 960, 640)]
    [InlineData("ko", "light", 960, 640)]
    public void Best_header_and_selected_row_accept_mouse_events_from_inline_text(
        string language, string theme, double width, double height)
    {
        using var fixture = new DatabaseFixture();
        fixture.AddPlay("inline-click", "2026-10-18T14:26:12+09:00", 980_000, 1_500);
        applicationFixture.Run(() =>
        {
            MainWindow? window = null;
            try
            {
                PrepareStartupResources();
                Localization.Configure(language);
                ThemeManager.Apply(theme);
                window = new MainWindow(StartupPaths(fixture)) { MinWidth = width, Width = width, Height = height };
                window.ViewModel.Load(fixture.ScorePath, fixture.MasterPath, fixture.CatalogPath, persist: false);
                window.Show();
                window.BestNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.ViewModel.BestLevelFilter = "level_17";
                DrainDispatcher(window.Dispatcher);
                var grid = window.BestChartGrid;
                var inlineClicks = 0;
                grid.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent,
                    new MouseButtonEventHandler((_, e) =>
                    {
                        Assert.IsType<System.Windows.Documents.Run>(e.OriginalSource);
                        inlineClicks++;
                    }), handledEventsToo: true);
                var headers = FindVisualChildren<System.Windows.Controls.Primitives.DataGridColumnHeader>(grid)
                    .Where(header => header.Column is not null).ToArray();
                Assert.NotEmpty(headers);
                foreach (var header in headers)
                {
                    var text = FindVisualChildren<TextBlock>(header).Single(text => text.Text == header.Content.ToString());
                    var run = text.Inlines.OfType<System.Windows.Documents.Run>().First();
                    // Native text clicks originate at Run and tunnel through PreviewMouseDown before OnClick.
                    run.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    {
                        RoutedEvent = Mouse.PreviewMouseDownEvent,
                    });
                }
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(headers.Length, inlineClicks);
                Assert.Equal(1, window.ContentTabs.SelectedIndex);
                var selected = window.ViewModel.ChartBests.First();
                grid.SelectedItem = selected;
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(2, window.ContentTabs.SelectedIndex);
                window.BestNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(selected);
                var title = FindVisualChildren<TextBlock>(row).Single(text => text.Text == selected.SongTitle);
                title.Inlines.OfType<System.Windows.Documents.Run>().First().RaiseEvent(
                    new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    {
                        RoutedEvent = Mouse.PreviewMouseDownEvent,
                    });
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(headers.Length + 1, inlineClicks);
                Assert.Equal(2, window.ContentTabs.SelectedIndex);
                Assert.Same(selected, window.ViewModel.SelectedChartBest);
            }
            finally
            {
                window?.PrepareForApplicationExit();
                window?.Close();
                ThemeManager.Apply(UserSettings.LightTheme);
                Localization.Configure(UserSettings.JapaneseLanguage);
            }
        });
    }

    [Fact]
    public void Loading_the_next_best_page_keeps_the_previous_scroll_offset()
    {
        using var databaseFixture = new DatabaseFixture();
        for (var index = 2; index <= 101; index++)
        {
            databaseFixture.AddMasterSongAndChart(
                $"song-{index}",
                $"SONG {index:00}",
                "Artist",
                $"chart-{index}");
        }

        applicationFixture.Run(() =>
        {
            MainWindow? window = null;
            try
            {
                foreach (var resourceName in new[] { "Theme.xaml", "Components.xaml", "Strings.xaml" })
                {
                    Application.Current.Resources.MergedDictionaries.Add(
                        new ResourceDictionary
                        {
                            Source = new Uri(
                                $"/DDRGpScoreViewer;component/Resources/{resourceName}",
                                UriKind.Relative),
                        });
                }
                window = new MainWindow(
                    new ViewerDatabasePaths(
                        ViewerDatabaseEnvironment.Development,
                        databaseFixture.DirectoryPath,
                        databaseFixture.MasterPath,
                        databaseFixture.CatalogPath,
                        databaseFixture.ScorePath,
                        Path.Combine(databaseFixture.DirectoryPath, "evaluation.db"),
                        Path.Combine(databaseFixture.DirectoryPath, "data"),
                        Path.Combine(databaseFixture.DirectoryPath, "logs"),
                        Path.Combine(databaseFixture.DirectoryPath, "viewer-paths.json")))
                {
                    Width = 960,
                    Height = 640,
                };
                window.ViewModel.BestBrowseMode = UserSettings.TitleBrowseMode;
                window.ViewModel.Load(
                    databaseFixture.ScorePath,
                    databaseFixture.MasterPath,
                    databaseFixture.CatalogPath,
                    persist: false);
                window.Show();
                var emptyButtonWasVisible = false;
                window.BestChartGrid.LayoutUpdated += (_, _) =>
                {
                    if (FindVisualChildren<Button>(window.BestChartGrid)
                        .Any(button =>
                            button.Content is null &&
                            button.Visibility == Visibility.Visible &&
                            button.Opacity > 0))
                    {
                        emptyButtonWasVisible = true;
                    }
                };
                window.BestNavigation.RaiseEvent(
                    new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                window.UpdateLayout();
                DrainDispatcher(window.Dispatcher);
                var chevron = Assert.IsType<System.Windows.Shapes.Path>(
                    window.BestDetailFilterButton.Template.FindName("Chevron", window.BestDetailFilterButton));
                var collapsedChevron = Geometry.Parse("M 0 0 L 4 4 L 8 0").ToString();
                var expandedChevron = Geometry.Parse("M 0 4 L 4 0 L 8 4").ToString();
                Assert.Equal(collapsedChevron, chevron.Data.ToString());
                var filterPeer = new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(window.BestDetailFilterButton);
                var filterToggle = (System.Windows.Automation.Provider.IToggleProvider)filterPeer;
                filterToggle.Toggle();
                window.BestDifficultyComboBox.SelectedValue = "EXPERT";
                window.BestPlayStatusComboBox.SelectedValue = "unplayed";
                DrainDispatcher(window.Dispatcher);
                Localization.ApplyToWindow(window);
                Assert.True(window.BestDetailFilterPanel.IsVisible);
                Assert.Equal(Localization.Format("詳細フィルター ({0})", 2), window.BestDetailFilterButton.Content);
                Assert.Equal(expandedChevron, chevron.Data.ToString());

                var scrollViewer = FindVisualChildren<ScrollViewer>(window.BestChartGrid).Single();
                var firstBottomOffset = scrollViewer.ScrollableHeight;
                scrollViewer.ScrollToVerticalOffset(firstBottomOffset);
                DrainDispatcher(window.Dispatcher);
                DrainDispatcher(window.Dispatcher);

                Assert.Equal(100, window.ViewModel.ChartBests.Count);
                Assert.Equal(firstBottomOffset, scrollViewer.VerticalOffset, precision: 3);

                var secondBottomOffset = scrollViewer.ScrollableHeight;
                scrollViewer.ScrollToVerticalOffset(secondBottomOffset);
                DrainDispatcher(window.Dispatcher);
                DrainDispatcher(window.Dispatcher);

                Assert.Equal(101, window.ViewModel.ChartBests.Count);
                Assert.Equal(secondBottomOffset, scrollViewer.VerticalOffset, precision: 3);
                Assert.False(emptyButtonWasVisible);
                var loaded = window.ViewModel.ChartBests;
                var selectedRow = FindVisualChildren<DataGridRow>(window.BestChartGrid)
                    .First(row => row.TranslatePoint(new Point(), window.BestChartGrid).Y >= window.BestChartGrid.ColumnHeaderHeight &&
                        row.TranslatePoint(new Point(), window.BestChartGrid).Y + row.ActualHeight < window.BestChartGrid.ActualHeight - 20);
                var selected = (ChartBestItem)selectedRow.Item;
                var offset = scrollViewer.VerticalOffset;
                var mode = window.ViewModel.BestBrowseMode;
                var sort = window.ViewModel.BestSortFilter;
                window.BestChartGrid.SelectedItem = selected;
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(2, window.ContentTabs.SelectedIndex);
                Assert.Equal("← 自己ベストに戻る", window.PageBackButton.Content);
                Assert.Contains(FindVisualChildren<TextBlock>(window.PageBackButton),
                    text => text.IsVisible && text.Text == "← 自己ベストに戻る");
                Assert.Equal("Selected", window.BestNavigation.Tag);
                window.PageBackButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                // Reattaching the page can reset the viewer before the queued restoration.
                scrollViewer.ScrollToTop();
                DrainDispatcher(window.Dispatcher);
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(1, window.ContentTabs.SelectedIndex);
                Assert.Same(loaded, window.ViewModel.ChartBests);
                Assert.Same(selected, window.BestChartGrid.SelectedItem);
                Assert.Equal(offset, scrollViewer.VerticalOffset, precision: 3);
                Assert.Equal(mode, window.ViewModel.BestBrowseMode);
                Assert.Equal(sort, window.ViewModel.BestSortFilter);
                Assert.Equal("EXPERT", window.ViewModel.BestDifficultyFilter);
                Assert.Equal("unplayed", window.ViewModel.BestPlayStatusFilter);
                Assert.True(window.BestDetailFilterPanel.IsVisible);
                selectedRow = (DataGridRow)window.BestChartGrid.ItemContainerGenerator.ContainerFromItem(selected);
                Assert.NotNull(selectedRow);
                var rowTop = selectedRow.TranslatePoint(new Point(), window.BestChartGrid).Y;
                Assert.True(rowTop >= window.BestChartGrid.ColumnHeaderHeight - 1);
                var horizontalBar = FindVisualChildren<System.Windows.Controls.Primitives.ScrollBar>(window.BestChartGrid)
                    .Single(bar => bar.Orientation == Orientation.Horizontal);
                var bottom = horizontalBar.IsVisible
                    ? horizontalBar.TranslatePoint(new Point(), window.BestChartGrid).Y : window.BestChartGrid.ActualHeight;
                Assert.True(rowTop + selectedRow.ActualHeight <= bottom + 1);
                var sortingEvents = 0;
                window.BestChartGrid.Sorting += (_, _) => sortingEvents++;
                var beforeHeaderClicks = window.BestChartGrid.Items.Cast<ChartBestItem>().ToArray();
                foreach (var header in FindVisualChildren<System.Windows.Controls.Primitives.DataGridColumnHeader>(window.BestChartGrid)
                    .Where(header => header.Column is not null))
                {
                    Assert.False(header.Column.CanUserSort);
                    // Check the header's sort action independently of the preview mouse route.
                    var click = typeof(System.Windows.Controls.Primitives.DataGridColumnHeader).GetMethod("OnClick",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                    click.Invoke(header, null);
                    click.Invoke(header, null);
                    DrainDispatcher(window.Dispatcher);
                }
                Assert.Equal(0, sortingEvents);
                Assert.Equal(beforeHeaderClicks, window.BestChartGrid.Items.Cast<ChartBestItem>());
                Assert.Equal(1, window.ContentTabs.SelectedIndex);
                Assert.Same(selected, window.BestChartGrid.SelectedItem);
                Assert.Equal(offset, scrollViewer.VerticalOffset, precision: 3);
                window.BestSortComboBox.SelectedIndex = 2;
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(0, scrollViewer.VerticalOffset);
                Assert.Equal(50, window.ViewModel.ChartBests.Count);
                scrollViewer.ScrollToBottom();
                DrainDispatcher(window.Dispatcher);
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(100, window.ViewModel.ChartBests.Count);
                var chip = FindVisualChildren<Button>(window.BestActiveFilters)
                    .Single(button => button.DataContext is BestConditionChip { Display: "EXPERT" });
                Assert.Equal(Localization.Format("{0}を解除", "EXPERT"), AutomationProperties.GetName(chip));
                chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                Assert.Equal("", window.ViewModel.BestDifficultyFilter);
                Assert.Equal(1, window.ViewModel.BestDetailFilterCount);
                Assert.Equal(0, scrollViewer.VerticalOffset);
                Assert.Equal(50, window.ViewModel.ChartBests.Count);
                window.BestGoalModeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                Assert.False(window.BestDetailFilterButton.IsVisible);
                Assert.False(window.BestDetailFilterPanel.IsVisible);
                Assert.False(window.BestActiveFilters.IsVisible);
                window.BestTitleModeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                Assert.True(window.BestActiveFilters.IsVisible);
                window.BestClearAllFiltersButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                Assert.False(window.BestActiveFilters.IsVisible);
                Assert.Equal(0, window.ViewModel.BestDetailFilterCount);
            }
            finally
            {
                if (window is not null)
                {
                    window.PrepareForApplicationExit();
                    window.Close();
                }
            }
        });
    }

    [Theory]
    [InlineData("ja", "light", 1280, 760)]
    [InlineData("ja", "dark", 1280, 760)]
    [InlineData("ja", "light", 1024, 640)]
    [InlineData("ja", "light", 960, 640)]
    [InlineData("ja", "dark", 960, 640)]
    [InlineData("en", "light", 1280, 760)]
    [InlineData("en", "dark", 1280, 760)]
    [InlineData("en", "light", 960, 640)]
    [InlineData("en", "dark", 960, 640)]
    [InlineData("ko", "light", 1280, 760)]
    [InlineData("ko", "dark", 1280, 760)]
    [InlineData("ko", "light", 960, 640)]
    [InlineData("ko", "dark", 960, 640)]
    public void Best_and_detail_preserve_long_official_titles_and_score_axes(
        string language, string theme, double width, double height)
    {
        const string anniversary = "50th Memorial Songs -二人の時 ～under the cherry blossoms～-";
        const string rice = "お米の美味しい炊き方、そしてお米を食べることによるその効果。";
        using var fixture = new DatabaseFixture();
        fixture.AddMasterSongAndChart("anniversary", anniversary, "Artist", "anniversary");
        fixture.AddMasterSongAndChart("rice", rice, "Artist", "rice");
        fixture.AddPlay("anniversary-first", "2026-10-18T14:26:12+09:00", 910_000, 1_500, "anniversary", "anniversary", "VIII");
        fixture.AddPlay("anniversary-best", "2026-10-19T14:26:12+09:00", 985_000, 1_650, "anniversary", "anniversary", "EX");
        fixture.AddPlay("anniversary-latest", "2026-10-20T14:26:12+09:00", 940_000, 1_660, "anniversary", "anniversary", "IX");
        fixture.AddPlay("rice-best", "2026-10-18T14:26:12+09:00", 975_000, 1_450, "rice", "rice", "IX");
        fixture.ExecuteScoreSql("UPDATE plays SET rank = 'AA+', clear_type = 'PFC';");
        fixture.ExecuteScoreSql("UPDATE plays SET clear_type = 'FAILED' WHERE play_id IN ('anniversary-latest', 'rice-best');");

        applicationFixture.Run(() =>
        {
            MainWindow? window = null;
            try
            {
                PrepareStartupResources();
                Localization.Configure(language);
                ThemeManager.Apply(theme);
                window = new MainWindow(StartupPaths(fixture)) { MinWidth = width, Width = width, Height = height };
                var vm = window.ViewModel;
                vm.Load(fixture.ScorePath, fixture.MasterPath, fixture.CatalogPath, persist: false);
                vm.BestLevelFilter = "level_17";
                window.Show();
                window.BestNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                Assert.True(window.BestSingleButton.IsVisible);
                Assert.True(window.BestDoubleButton.Focusable);
                Assert.Equal(width == 1280 ? 19 : 10, window.BestLevelOptionsGrid.Tag);
                Assert.Equal(vm.BestProgressBreakdown, window.BestAttainmentBar.ToolTip);
                var grid = window.BestChartGrid;
                var scroller = FindVisualChildren<ScrollViewer>(grid).Single();
                Assert.Equal(0, scroller.ScrollableWidth);
                Assert.True(grid.Columns[0].Width.IsStar);
                Assert.All(grid.Columns.Skip(1), column => Assert.True(column.Width.IsAbsolute));
                window.BestGoalModeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(Visibility.Visible, grid.Columns[3].Visibility);
                Assert.Equal(0, scroller.ScrollableWidth);
                Assert.Equal(44, grid.RowHeight);
                AssertRightAlignedHeaders(grid, 3, 4, 7, 8);
                var failedGoalChart = vm.ChartBests.Single(item => item.SongTitle == rice);
                AssertFailedLampFits(grid, failedGoalChart);
                var secondaryBrush = Assert.IsAssignableFrom<Brush>(window.FindResource("TextSecondaryBrush"));
                var primaryBrush = Assert.IsAssignableFrom<Brush>(window.FindResource("TextPrimaryBrush"));
                var accentBrush = Assert.IsAssignableFrom<Brush>(window.FindResource("AccentPrimaryBrush"));
                var goalRow = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem(failedGoalChart));
                AssertNumberTypography(goalRow, "GoalRemainingScoreDisplay", 13, FontWeights.Bold, accentBrush, TextAlignment.Right);
                window.BestLevelModeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);

                var rankStyle = window.FindResource("InlineRankStyle");
                var clearStyle = window.FindResource("ClearLampPillStyle");
                var flareStyle = window.FindResource("FlareBadgeStyle");
                foreach (var title in new[] { anniversary, rice })
                {
                    var chart = vm.ChartBests.Single(item => item.SongTitle == title);
                    var row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem(chart));
                    var text = FindVisualChildren<TextBlock>(row).Single(block => block.Text == title);
                    Assert.Equal(TextTrimming.CharacterEllipsis, text.TextTrimming);
                    Assert.Equal(title, Assert.IsType<Grid>(text.Parent).ToolTip);
                    var cells = FindVisualChildren<DataGridCell>(row).Where(cell => cell.IsVisible).ToArray();
                    Assert.Equal(8, cells.Length);
                    Assert.All(cells, cell =>
                    {
                        var left = cell.TranslatePoint(new Point(), grid).X;
                        Assert.InRange(left + cell.ActualWidth, 1, grid.ActualWidth);
                    });
                    AssertNumberTypography(row, "BestScoreDisplay", 15, FontWeights.Bold, primaryBrush);
                    AssertNumberTypography(row, "LevelDisplay", 12, FontWeights.SemiBold, secondaryBrush);
                    AssertNumberTypography(row, "BestExScoreDisplay", 12, FontWeights.SemiBold, secondaryBrush, TextAlignment.Right);
                    AssertNumberTypography(row, "PlayCount", 12, FontWeights.Normal, secondaryBrush, TextAlignment.Right);
                    AssertNumberTypography(row, "LastPlayedAtDisplay", 12, FontWeights.Normal, secondaryBrush, TextAlignment.Right);
                    Assert.Contains(FindVisualChildren<TextBlock>(row),
                        block => block.Text == chart.RankDisplay && ReferenceEquals(rankStyle, block.Style));
                    Assert.Contains(FindVisualChildren<Border>(row),
                        badge => ReferenceEquals(clearStyle, badge.Style) && badge.IsVisible);
                    Assert.Contains(FindVisualChildren<Border>(row),
                        badge => ReferenceEquals(flareStyle, badge.Style) && badge.IsVisible);
                    Assert.Contains(FindVisualChildren<TextBlock>(row), block => block.Text == chart.FlareBadgeGroup);
                    if (chart.ClearDisplay == "FAILED")
                    {
                        AssertFailedLampFits(grid, chart);
                    }

                    vm.SelectChartBest(chart);
                    DrainDispatcher(window.Dispatcher);
                    Assert.Equal(Localization.Get("楽曲・譜面詳細"), window.PageTitle.Text);
                    Assert.Equal(Localization.Get("← 自己ベストに戻る"), window.PageBackButton.Content);
                    Assert.Equal(title, window.ChartDetailTitleText.Text);
                    Assert.Equal(TextWrapping.Wrap, window.ChartDetailTitleText.TextWrapping);
                    Assert.Equal(TextTrimming.None, window.ChartDetailTitleText.TextTrimming);
                    Assert.Equal(0, window.ChartDetailScrollViewer.ScrollableWidth);
                    Assert.Equal(width == 1280 ? 0 : 1, Grid.GetRow(window.ChartDetailLatestCard));
                    Assert.Equal(36, window.ChartDetailScoreValue.FontSize);
                    Assert.Equal(30, window.ChartDetailExValue.FontSize);
                    foreach (var value in new[] { window.ChartDetailScoreValue, window.ChartDetailExValue })
                    {
                        Assert.Equal("Arial Black, Segoe UI", value.FontFamily.Source);
                        Assert.Equal(FontWeights.Black, value.FontWeight);
                        Assert.Equal(FontNumeralAlignment.Tabular, Typography.GetNumeralAlignment(value));
                        Assert.Same(primaryBrush, value.Foreground);
                    }
                    AssertNumberTypography(window.ChartDetailScrollViewer, "ChartDetailChartMetadata", 13, FontWeights.SemiBold, secondaryBrush);
                    AssertNumberTypography(window.ChartDetailScoreCard, "ChartDetailScoreBestAtDisplay", 12, FontWeights.Normal, secondaryBrush);
                    AssertNumberTypography(window.ChartDetailExCard, "ChartDetailExScoreBestAtDisplay", 12, FontWeights.Normal, secondaryBrush);
                    AssertNumberTypography(window.ChartDetailLatestCard, "ChartDetailLatestPlay.Play.PlayedAtDisplay", 12, FontWeights.Normal, secondaryBrush);
                    foreach (var deltaPath in new[] { "ChartDetailLatestPlay.ScoreBestDeltaDisplay", "ChartDetailLatestPlay.ExScoreBestDeltaDisplay" })
                    {
                        var delta = FindTextBinding(window.ChartDetailLatestCard, deltaPath);
                        var chipContent = Assert.IsType<StackPanel>(delta.Parent);
                        var chip = Assert.IsType<Border>(chipContent.Parent);
                        Assert.Same(window.FindResource("HomeDeltaChipStyle"), chip.Style);
                        AssertNumberTypography(chipContent, deltaPath, 12, FontWeights.Bold, TextElement.GetForeground(chip));
                        var label = Assert.Single(chipContent.Children.OfType<TextBlock>(), block => block != delta);
                        Assert.Equal(delta.FontWeight, label.FontWeight);
                        Assert.Same(delta.Foreground, label.Foreground);
                    }
                    var clearLamp = Assert.Single(FindVisualChildren<Border>(window.ChartDetailExCard),
                        badge => ReferenceEquals(clearStyle, badge.Style) && badge.IsVisible);
                    Assert.Contains(FindVisualChildren<TextBlock>(clearLamp), block => block.Text == chart.ClearDisplay);
                    var summaryFlare = Assert.Single(FindVisualChildren<Border>(window.ChartDetailExCard),
                        badge => ReferenceEquals(flareStyle, badge.Style) && badge.IsVisible);
                    Assert.Equal(chart.FlareBadgeGroup, summaryFlare.Tag);
                    Assert.Contains(FindVisualChildren<TextBlock>(summaryFlare), block => block.Text == $"FLARE {chart.FlareBadgeGroup}");
                    Assert.Contains(FindVisualChildren<TextBlock>(window.ChartDetailLatestCard),
                        block => block.Text == $"FLARE {vm.ChartDetailLatestPlay?.FlareBadgeGroup}");
                    Assert.Contains(FindVisualChildren<TextBlock>(window.ChartDetailScrollViewer),
                        block => block.Text == Localization.Get("● 自己ベスト更新"));
                    AssertRightAlignedHeaders(window.ChartDetailHistoryGrid, 2, 5, 6);
                    var historyGrid = window.ChartDetailHistoryGrid;
                    var historyRow = Assert.IsType<DataGridRow>(historyGrid.ItemContainerGenerator.ContainerFromIndex(0));
                    var latest = Assert.IsType<HomePlayItem>(historyRow.Item);
                    AssertChartBadgeFits(ChartTableCell(historyRow, 3), latest.ClearDisplay, 68);
                    AssertChartBadgeFits(ChartTableCell(historyRow, 4), latest.Play.FlareRank ?? "—", 42);
                    var date = AssertNumberTypography(historyRow, "Play.PlayedAtDisplay", 12, FontWeights.Normal, secondaryBrush);
                    Assert.Equal(TextWrapping.Wrap, date.TextWrapping);
                    Assert.Equal(date.Text, date.ToolTip);
                    AssertNumberTypography(historyRow, "ScoreDisplay", 14, FontWeights.Bold, primaryBrush);
                    AssertNumberTypography(historyRow, "ExScoreDisplay", 13, FontWeights.Normal, secondaryBrush, TextAlignment.Right);

                    var graphLabels = window.ChartDetailGraphCanvas.Children.OfType<TextBlock>().ToArray();
                    Assert.All(graphLabels, label => Assert.Equal(FontNumeralAlignment.Tabular, Typography.GetNumeralAlignment(label)));
                    var ticks = graphLabels.Where(label => Canvas.GetLeft(label) == 5)
                        .Select(label => int.Parse(label.Text, System.Globalization.NumberStyles.AllowThousands)).ToArray();
                    Assert.Equal(5, ticks.Length);
                    Assert.All(ticks, tick => Assert.Equal(0, tick % 1_000));
                    var tickStep = ticks[0] - ticks[1];
                    Assert.True(tickStep > 0);
                    Assert.All(ticks.Zip(ticks.Skip(1)), pair => Assert.Equal(tickStep, pair.First - pair.Second));
                    if (title == anniversary)
                    {
                        var aaaBrush = window.FindResource("AaaTargetBrush");
                        Assert.Contains(window.ChartDetailGraphCanvas.Children.OfType<System.Windows.Shapes.Line>(),
                            line => line.StrokeDashArray is { Count: > 0 } && ReferenceEquals(aaaBrush, line.Stroke));
                        Assert.Same(aaaBrush, Assert.Single(graphLabels, label => label.Text == "AAA").Foreground);
                        AssertFailedLampFits(window.ChartDetailHistoryGrid, vm.ChartDetailLatestPlay!);
                        var negativeDelta = FindVisualChildren<TextBlock>(window.ChartDetailHistoryGrid)
                            .First(block => Equals(block.Tag, "Down"));
                        Assert.Same(window.FindResource("DangerBrush"), negativeDelta.Foreground);
                        Assert.Equal(12, negativeDelta.FontSize);
                        Assert.Equal("Segoe UI Variable Text, Segoe UI, Yu Gothic UI", negativeDelta.FontFamily.Source);
                        Assert.Equal(FontNumeralAlignment.Tabular, Typography.GetNumeralAlignment(negativeDelta));
                    }

                    window.PageBackButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    DrainDispatcher(window.Dispatcher);
                    Assert.Equal(1, window.ContentTabs.SelectedIndex);
                }
            }
            finally
            {
                window?.PrepareForApplicationExit();
                window?.Close();
                Localization.Configure(UserSettings.JapaneseLanguage);
                ThemeManager.Apply(UserSettings.LightTheme);
            }
        });
    }

    private static TextBlock FindTextBinding(DependencyObject root, string path) =>
        Assert.Single(FindVisualChildren<TextBlock>(root),
            block => BindingOperations.GetBinding(block, TextBlock.TextProperty)?.Path.Path == path);

    private static TextBlock AssertNumberTypography(
        DependencyObject root, string path, double fontSize, FontWeight weight, Brush foreground, TextAlignment? alignment = null)
    {
        var text = FindTextBinding(root, path);
        Assert.Equal("Segoe UI Variable Text, Segoe UI, Yu Gothic UI", text.FontFamily.Source);
        Assert.Equal(FontNumeralAlignment.Tabular, Typography.GetNumeralAlignment(text));
        Assert.Equal(fontSize, text.FontSize);
        Assert.Equal(weight, text.FontWeight);
        Assert.Same(foreground, text.Foreground);
        if (alignment is { } expectedAlignment)
        {
            Assert.Equal(expectedAlignment, text.TextAlignment);
        }
        return text;
    }

    private static void AssertRightAlignedHeaders(DataGrid grid, params int[] columns)
    {
        foreach (var column in columns)
        {
            Assert.Equal(HorizontalAlignment.Right,
                FindStyleSetterValue(grid.Columns[column].HeaderStyle, Control.HorizontalContentAlignmentProperty));
        }
    }

    private static void AssertFailedLampFits(DataGrid grid, object item)
    {
        var row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem(item));
        var cell = Assert.Single(FindVisualChildren<DataGridCell>(row), candidate => Equals(candidate.Column.Header, "CLEAR"));
        var text = Assert.Single(FindVisualChildren<TextBlock>(cell), block => block.IsVisible && block.Text == "FAILED");
        var content = Assert.IsType<StackPanel>(text.Parent);
        var lamp = Assert.IsType<Border>(content.Parent);
        var lampLeft = lamp.TranslatePoint(new Point(), cell).X;
        Assert.InRange(lampLeft + lamp.ActualWidth, 1, cell.ActualWidth - cell.Padding.Right + 0.5);
        var minimumLampWidth = content.DesiredSize.Width + lamp.Padding.Left + lamp.Padding.Right +
                               lamp.BorderThickness.Left + lamp.BorderThickness.Right;
        Assert.True(lamp.ActualWidth + 0.5 >= minimumLampWidth);
        Assert.Equal(11, text.FontSize);
    }

    [Theory]
    [InlineData("ja", "light", 1280, 760)]
    [InlineData("en", "dark", 960, 640)]
    [InlineData("ko", "light", 960, 640)]
    public void Chart_detail_keeps_dates_history_and_load_more_reachable(
        string language, string theme, double width, double height)
    {
        using var fixture = new DatabaseFixture();
        fixture.ExecuteMasterSql("UPDATE songs SET title = 'アルストロメリア (walk with you remix) — A very long song title for wrapping and checking chart detail';");
        for (var index = 0; index < 101; index++)
            fixture.AddPlay($"detail-{index}", new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.Zero).AddMinutes(index).ToString("O"),
                980_000 - index * 10, 1_000 + index);
        applicationFixture.Run(() =>
        {
            MainWindow? window = null;
            try
            {
                PrepareStartupResources();
                Localization.Configure(language);
                ThemeManager.Apply(theme);
                window = new MainWindow(StartupPaths(fixture)) { Width = width, Height = height };
                window.ViewModel.Load(fixture.ScorePath, fixture.MasterPath, fixture.CatalogPath, persist: false);
                window.ViewModel.BestBrowseMode = UserSettings.TitleBrowseMode;
                window.Show();
                window.BestNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.ViewModel.SelectChartBest(window.ViewModel.ChartBests.First());
                DrainDispatcher(window.Dispatcher);
                var vm = window.ViewModel;
                Assert.Equal(Localization.Get("楽曲・譜面詳細"), window.PageTitle.Text);
                Assert.Equal(TextWrapping.Wrap, window.ChartDetailTitleText.TextWrapping);
                Assert.Equal(10, vm.ChartDetailDisplayedCount);
                Assert.Equal(100, vm.ChartDetailAllPlayPoints.Count);
                Assert.NotEqual(vm.ChartDetailScoreBestAtDisplay, vm.ChartDetailExScoreBestAtDisplay);
                var texts = FindVisualChildren<TextBlock>(window.ChartDetailScrollViewer).ToArray();
                Assert.Contains(texts, text => text.Text == vm.ChartDetailScoreBestAtDisplay);
                Assert.Contains(texts, text => text.Text == vm.ChartDetailExScoreBestAtDisplay);
                Assert.Contains(texts, text => text.Text == Localization.Get("スコアの自己ベスト"));
                Assert.Contains(texts, text => text.Text == Localization.Get("EX SCOREの自己ベスト"));
                var latest = vm.ChartDetailLatestPlay;
                window.ChartDetailBestProgressionButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                Assert.Same(latest, vm.ChartDetailLatestPlay);
                Assert.Equal(10, vm.ChartDetailHistory.Count);
                var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120)
                {
                    RoutedEvent = Mouse.PreviewMouseWheelEvent,
                };
                window.ChartDetailHistoryGrid.RaiseEvent(wheel);
                DrainDispatcher(window.Dispatcher);
                Assert.True(wheel.Handled);
                Assert.True(window.ChartDetailScrollViewer.VerticalOffset > 0);
                window.ChartDetailScrollViewer.ScrollToBottom();
                DrainDispatcher(window.Dispatcher);
                var button = FindVisualChildren<Button>(window.ChartDetailScrollViewer)
                    .Single(item => Equals(item.Content, Localization.Get("続きを見る")));
                Assert.Equal(language switch { "en" => "Load more", "ko" => "더 보기", _ => "続きを見る" }, button.Content);
                var point = button.TranslatePoint(new Point(), window.ChartDetailScrollViewer);
                Assert.True(point.Y >= 0 && point.Y + button.ActualHeight <= window.ChartDetailScrollViewer.ActualHeight);
                var date = (DataGridTextColumn)FindVisualChildren<DataGrid>(window.ChartDetailScrollViewer).Single().Columns[0];
                Assert.Equal(TextWrapping.Wrap, FindStyleSetterValue(date.ElementStyle, TextBlock.TextWrappingProperty));
                var offset = window.ChartDetailScrollViewer.VerticalOffset;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(20, vm.ChartDetailHistory.Count);
                Assert.Equal(offset, window.ChartDetailScrollViewer.VerticalOffset, precision: 3);
                Assert.Equal(Localization.Format("{0} / {1}プレー", 20, 101), vm.ChartDetailHistoryLoadMoreHintDisplay);
                window.ChartDetailScrollViewer.ScrollToBottom();
                DrainDispatcher(window.Dispatcher);
                point = button.TranslatePoint(new Point(), window.ChartDetailScrollViewer);
                Assert.True(point.Y + button.ActualHeight <= window.ChartDetailScrollViewer.ActualHeight);
                Assert.Equal(0, window.ChartDetailScrollViewer.ScrollableWidth);
            }
            finally
            {
                window?.PrepareForApplicationExit();
                window?.Close();
                Localization.Configure("ja");
                ThemeManager.Apply("light");
            }
        });
    }

    private static void DrainDispatcher(Dispatcher dispatcher)
    {
        var frame = new DispatcherFrame();
        dispatcher.BeginInvoke(
            DispatcherPriority.ApplicationIdle,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T typedChild)
            {
                yield return typedChild;
            }

            foreach (var descendant in FindVisualChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private static object? FindStyleSetterValue(Style style, DependencyProperty property)
    {
        for (var current = style; current is not null; current = current.BasedOn)
        {
            foreach (var setter in current.Setters.OfType<Setter>())
            {
                if (setter.Property == property)
                {
                    return setter.Value;
                }
            }
        }

        return null;
    }

    [Fact]
    public void Dark_theme_resource_dictionary_keeps_the_primary_window_loadable()
    {
        using var databaseFixture = new DatabaseFixture();
        applicationFixture.Run(() =>
        {
            var light = new ResourceDictionary
            {
                Source = new Uri(
                    "/DDRGpScoreViewer;component/Resources/Theme.xaml",
                    UriKind.Relative),
            };
            var dark = new ResourceDictionary
            {
                Source = new Uri(
                    "/DDRGpScoreViewer;component/Resources/DarkTheme.xaml",
                    UriKind.Relative),
            };
            Assert.Equal(light.Keys.Cast<string>().Order(), dark.Keys.Cast<string>().Order());
            foreach (var (key, lightHex, darkHex) in new[]
                     {
                         ("BackgroundPrimary", "#F5F7FA", "#0B0F17"),
                         ("BackgroundSidebar", "#FFFFFF", "#0F1520"),
                         ("SurfacePrimary", "#FFFFFF", "#141C2A"),
                         ("SurfaceSecondary", "#EEF2F6", "#1B2537"),
                         ("RowHover", "#E8EEF5", "#212E45"),
                         ("AccentPrimary", "#2563EB", "#60A5FA"),
                         ("AccentSolid", "#2563EB", "#3B82F6"),
                         ("FocusRing", "#2563EB", "#60A5FA"),
                         ("TextPrimary", "#0F172A", "#F1F5F9"),
                         ("TextSecondary", "#475569", "#94A3B8"),
                         ("PositiveDelta", "#15803D", "#4ADE80"),
                         ("DeltaUpBackground", "#1A15803D", "#1F4ADE80"),
                         ("DeltaDownBackground", "#17BE123C", "#1FFB7185"),
                         ("AaaTarget", "#B45309", "#F59E0B"),
                         ("Danger", "#BE123C", "#FB7185"),
                         ("Beginner", "#5FB8E8", "#23749C"),
                         ("BeginnerText", "#0B2330", "#FFFFFF"),
                         ("Basic", "#F3A621", "#B97708"),
                         ("BasicText", "#2B1A00", "#FFFFFF"),
                         ("Difficult", "#E64949", "#B8333A"),
                         ("DifficultText", "#FFFFFF", "#FFFFFF"),
                         ("Expert", "#27A85A", "#1F7D49"),
                         ("ExpertText", "#FFFFFF", "#FFFFFF"),
                         ("Challenge", "#8C55C9", "#6F42A6"),
                         ("ChallengeText", "#FFFFFF", "#FFFFFF"),
                         ("JudgementMarvelous", "#0284C7", "#E0F2FE"),
                         ("JudgementPerfect", "#EAB308", "#FACC15"),
                         ("JudgementGreat", "#16A34A", "#4ADE80"),
                         ("JudgementGood", "#06B6D4", "#38BDF8"),
                         ("JudgementOk", "#475569", "#94A3B8"),
                         ("JudgementMiss", "#E11D48", "#FB7185"),
                         ("FlareClassicCategory", "#C97C4E", "#D29067"),
                         ("FlareWhiteCategory", "#96B3C4", "#B9C9D1"),
                         ("FlareGoldCategory", "#D9A31E", "#ECBF2F"),
                         ("BadgeYellowBackground", "#F6FBC2", "#2E3810"),
                         ("BadgeYellowBorder", "#94A30F", "#C6DC28"),
                         ("BadgeOrangeBackground", "#FFEDD5", "#5E2405"),
                         ("BadgeOrangeBorder", "#F97316", "#FF8C24"),
                         ("BadgeOrangeText", "#9A3412", "#FFE0B2"),
                         ("BadgeBronzeBackground", "#F7EBE3", "#36241E"),
                         ("BadgeBronzeBorder", "#C27849", "#C98A68"),
                         ("BadgeBronzeText", "#6B3719", "#EED0BE"),

                         ("BadgeSilverBorder", "#6482A3", "#DDE7F2"),

                         ("BadgeGoldBorder", "#D97706", "#F5B82E"),
                         ("BadgeGoldText", "#854108", "#FFEBB3"),
                         ("BadgeCyanText", "#075985", "#B8ECFF"),
                         ("BadgePinkText", "#9D1777", "#FFD6F5"),
                         ("BadgeRedText", "#9E2415", "#FFD5CF"),
                         ("BadgeNeutralText", "#334155", "#D5DEE9"),
                         ("RankEBadgeBackground", "#EEF0F3", "#1E2736"),
                         ("RankEBadgeBorder", "#CBD5E1", "#55657A"),
                         ("RankEBadgeText", "#556275", "#A3B1C2"),
                         ("BadgeRainbowBorder", "#A855F7", "#C084FC"),
                     })
            {
                Assert.Equal((Color)ColorConverter.ConvertFromString(lightHex), Assert.IsType<SolidColorBrush>(light[$"{key}Brush"]).Color);
                Assert.Equal((Color)ColorConverter.ConvertFromString(darkHex), Assert.IsType<SolidColorBrush>(dark[$"{key}Brush"]).Color);
            }

            var lightBackground = Assert.IsType<SolidColorBrush>(light["BackgroundPrimaryBrush"]);
            var darkBackground = Assert.IsType<SolidColorBrush>(dark["BackgroundPrimaryBrush"]);
            Assert.NotEqual(lightBackground.Color, darkBackground.Color);
            Application.Current.Resources.MergedDictionaries.Add(light);
            Application.Current.Resources.MergedDictionaries.Add(
                new ResourceDictionary
                {
                    Source = new Uri(
                        "/DDRGpScoreViewer;component/Resources/Components.xaml",
                        UriKind.Relative),
                });
            Application.Current.Resources.MergedDictionaries.Add(
                new ResourceDictionary
                {
                    Source = new Uri(
                        "/DDRGpScoreViewer;component/Resources/Strings.xaml",
                        UriKind.Relative),
                });
            ThemeManager.Apply(UserSettings.DarkTheme);
            Assert.Equal(
                darkBackground.Color,
                ((SolidColorBrush)Application.Current.FindResource("BackgroundPrimaryBrush")).Color);

            MainWindow? window = null;
            try
            {
                window = new MainWindow(
                    new ViewerDatabasePaths(
                        ViewerDatabaseEnvironment.Development,
                        databaseFixture.DirectoryPath,
                        databaseFixture.MasterPath,
                        databaseFixture.CatalogPath,
                        databaseFixture.ScorePath,
                        Path.Combine(databaseFixture.DirectoryPath, "evaluation.db"),
                        Path.Combine(databaseFixture.DirectoryPath, "data"),
                        Path.Combine(databaseFixture.DirectoryPath, "logs"),
                        Path.Combine(databaseFixture.DirectoryPath, "viewer-settings.json")));
                window.Show();
                window.UpdateLayout();
                Assert.NotNull(window.Content);
            }
            finally
            {
                window?.PrepareForApplicationExit();
                window?.Close();
            }

            ThemeManager.Apply(UserSettings.LightTheme);
        });
    }

    [Fact]
    public void Difficulty_badges_and_primary_button_follow_runtime_theme_changes()
    {
        using var fixture = new DatabaseFixture();
        applicationFixture.Run(() =>
        {
            MainWindow? resources = null;
            Window? host = null;
            try
            {
                PrepareStartupResources();
                resources = new MainWindow(StartupPaths(fixture));
                var content = new StackPanel();
                var badges = new List<Border>();
                foreach (var difficulty in new[] { "DIFFICULT", "EXPERT", "CHALLENGE" })
                {
                    var badge = new Border
                    {
                        DataContext = new { Difficulty = difficulty },
                        Style = (Style)resources.FindResource("DifficultyBadgeStyle"),
                        Child = new TextBlock
                        {
                            Text = difficulty,
                            Style = (Style)resources.FindResource("DifficultyBadgeTextStyle"),
                        },
                    };
                    badges.Add(badge);
                    content.Children.Add(badge);
                }
                var button = new Button { Content = "Action", Style = (Style)resources.FindResource("PrimaryButtonStyle") };
                content.Children.Add(button);
                host = new Window { Content = content, Width = 320, Height = 240 };
                host.Show();
                foreach (var theme in new[] { UserSettings.DarkTheme, UserSettings.LightTheme, UserSettings.DarkTheme })
                {
                    ThemeManager.Apply(theme);
                    DrainDispatcher(host.Dispatcher);
                    Assert.Same(resources.FindResource("PrimaryButtonTextBrush"), button.Foreground);
                    if (theme != UserSettings.DarkTheme) continue;
                    foreach (var badge in badges)
                    {
                        var foreground = Assert.IsType<SolidColorBrush>(((TextBlock)badge.Child).Foreground).Color;
                        var background = Assert.IsType<SolidColorBrush>(badge.Background).Color;
                        Assert.True(Contrast(foreground, background) >= 4.5, $"Unreadable {((TextBlock)badge.Child).Text}");
                        Assert.Equal(Colors.White, foreground);
                    }
                    Assert.Equal(Colors.White, Assert.IsType<SolidColorBrush>(button.Foreground).Color);
                    Assert.Equal((Color)ColorConverter.ConvertFromString("#3B82F6"), Assert.IsType<SolidColorBrush>(button.Background).Color);
                    foreach (var stateBrush in new[] { "AccentSolidHoverBrush", "AccentSolidPressedBrush" })
                    {
                        Assert.True(Contrast(Colors.White, Assert.IsType<SolidColorBrush>(resources.FindResource(stateBrush)).Color) >= 4.5);
                    }
                }
            }
            finally
            {
                resources?.PrepareForApplicationExit();
                resources?.Close();
                host?.Close();
                ThemeManager.Apply(UserSettings.LightTheme);
            }
        });

        static double Contrast(Color first, Color second)
        {
            static double Linear(byte component) => component / 255d <= 0.04045
                ? component / 255d / 12.92 : Math.Pow((component / 255d + 0.055) / 1.055, 2.4);
            static double Luminance(Color color) => 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
            var a = Luminance(first);
            var b = Luminance(second);
            return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
        }
    }

    private static void AssertVerticalGradient(object resource, params (double Offset, string Hex)[] stops)
    {
        var brush = Assert.IsType<LinearGradientBrush>(resource);
        Assert.Equal(new Point(0, 0), brush.StartPoint);
        Assert.Equal(new Point(0, 1), brush.EndPoint);
        Assert.Equal(stops.Select(stop => (stop.Offset, (Color)ColorConverter.ConvertFromString(stop.Hex))),
            brush.GradientStops.Select(stop => (stop.Offset, stop.Color)));
    }

    [Theory]
    [InlineData("ja", "色の見方", "フレアスキルカテゴリ")]
    [InlineData("en", "Color guide", "Flare Skill categories")]
    [InlineData("ko", "색상 안내", "플레어 스킬 카테고리")]
    public void Color_guide_uses_translated_headings_and_shared_theme_resources(string language, string title, string categories)
    {
        applicationFixture.Run(() =>
        {
            PrepareStartupResources();
            Localization.Configure(language);
            var legend = new ContentControl { Style = Assert.IsType<Style>(Application.Current.FindResource("ColorLegendStyle")) };
            var host = new Window { Content = legend, Width = 960, Height = 430 };
            try
            {
                host.Show();
                foreach (var theme in new[] { UserSettings.LightTheme, UserSettings.DarkTheme })
                {
                    ThemeManager.Apply(theme);
                    DrainDispatcher(host.Dispatcher);
                    var labels = FindVisualChildren<TextBlock>(legend).Select(text => text.Text);
                    Assert.Contains(title, labels);
                    Assert.Contains(categories, labels);
                    Assert.Contains("CLASSIC (1st〜X3 VS 2ndMIX)", labels);
                    Assert.Contains("WHITE (2013〜A)", labels);
                    Assert.Contains("GOLD (A20〜WORLD)", labels);
                    var rankBadges = FindVisualChildren<Border>(legend)
                        .Where(badge => Equals(badge.Style, Application.Current.FindResource("RankBadgeStyle"))).ToArray();
                    Assert.Equal(new[] { "AAA", "AA+–AA-", "A+–A-", "B+–B-", "C+–C-", "D+–D", "E" },
                        rankBadges.Select(badge => Assert.IsType<TextBlock>(badge.Child).Text));
                    var rankBrushPrefixes = new[] { "BadgeGold", "BadgeSilver", "BadgePink", "BadgeRed", "BadgeYellow", "BadgeBlue", "RankEBadge" };
                    for (var i = 0; i < rankBadges.Length; i++)
                    {
                        var prefix = rankBrushPrefixes[i];
                        Assert.Same(Application.Current.FindResource($"{prefix}BackgroundBrush"), rankBadges[i].Background);
                        Assert.Same(Application.Current.FindResource($"{prefix}BorderBrush"), rankBadges[i].BorderBrush);
                        Assert.Same(Application.Current.FindResource($"{prefix}TextBrush"), Assert.IsType<TextBlock>(rankBadges[i].Child).Foreground);
                    }
                    var light = theme == UserSettings.LightTheme;
                    AssertVerticalGradient(
                        Application.Current.FindResource("RankAAATextBrush"),
                        light ? new[] { (0d, "#F59E0B"), (0.55, "#D97706"), (1d, "#B45309") }
                              : new[] { (0d, "#FFF3B0"), (0.48, "#FBBF24"), (1d, "#D97706") });
                    AssertVerticalGradient(
                        Application.Current.FindResource("RankAATextBrush"),
                        light ? new[] { (0d, "#9BB4CF"), (0.4, "#637F9E"), (0.74, "#39516D"), (1d, "#5D7896") }
                              : new[] { (0d, "#FFFFFF"), (0.45, "#E2EBF5"), (0.8, "#94A9C2"), (1d, "#CBD9E8") });
                    var stages = new[] { "I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "EX" };
                    var flareBadges = FindVisualChildren<Border>(legend)
                        .Where(badge => Equals(badge.Style, Application.Current.FindResource("FlareBadgeStyle"))).ToArray();
                    Assert.Equal(stages, flareBadges.Select(badge => Assert.IsType<string>(badge.Tag)));
                    Assert.Equal(9, flareBadges.Take(9).Select(badge => badge.Background).Distinct().Count());
                    Assert.Equal(10, flareBadges.Select(badge => Assert.IsType<SolidColorBrush>(badge.BorderBrush).Color).Distinct().Count());
                    var groups = new[] { "Blue", "Cyan", "Green", "Yellow", "Orange", "Purple", "Bronze", "Silver", "Gold", "Rainbow" };
                    for (var i = 0; i < stages.Length; i++)
                    {
                        Assert.Same(Application.Current.FindResource($"Badge{groups[i]}BackgroundBrush"), flareBadges[i].Background);
                        Assert.Same(Application.Current.FindResource($"Badge{groups[i]}BorderBrush"), flareBadges[i].BorderBrush);
                    }
                    Assert.Equal(5, Assert.IsType<LinearGradientBrush>(flareBadges[^1].Background).GradientStops.Count);
                    Assert.Equal(6, FindVisualChildren<System.Windows.Shapes.Ellipse>(legend).Count(lamp => lamp.Fill is not null));
                    Assert.Equal(3, FindVisualChildren<System.Windows.Shapes.Rectangle>(legend).Count(swatch => swatch.Fill is not null));
                }
            }
            finally
            {
                host.Close();
                ThemeManager.Apply(UserSettings.LightTheme);
                Localization.Configure(UserSettings.JapaneseLanguage);
            }
        });
    }

    [Fact]
    public void State_panel_text_colors_follow_runtime_theme_changes()
    {
        applicationFixture.Run(() =>
        {
            var light = new ResourceDictionary
            {
                Source = new Uri(
                    "/DDRGpScoreViewer;component/Resources/Theme.xaml",
                    UriKind.Relative),
            };
            Application.Current.Resources.MergedDictionaries.Add(light);
            Application.Current.Resources.MergedDictionaries.Add(
                new ResourceDictionary
                {
                    Source = new Uri(
                        "/DDRGpScoreViewer;component/Resources/Components.xaml",
                        UriKind.Relative),
                });

            ThemeManager.Apply(UserSettings.LightTheme);
            var lightPrimary = Assert.IsType<SolidColorBrush>(
                Application.Current.FindResource("TextPrimaryBrush"));
            var lightSecondary = Assert.IsType<SolidColorBrush>(
                Application.Current.FindResource("TextSecondaryBrush"));
            var panel = new StatePanel
            {
                Title = "Title",
                Message = "Message",
            };
            Window? window = null;
            try
            {
                window = new Window
                {
                    Content = panel,
                    Height = 160,
                    Width = 320,
                };
                window.Show();
                window.UpdateLayout();

                var textBlocks = FindVisualChildren<TextBlock>(panel).ToArray();
                Assert.Equal(2, textBlocks.Length);
                Assert.Equal(lightPrimary.Color, Assert.IsType<SolidColorBrush>(textBlocks[0].Foreground).Color);
                Assert.Equal(lightSecondary.Color, Assert.IsType<SolidColorBrush>(textBlocks[1].Foreground).Color);

                ThemeManager.Apply(UserSettings.DarkTheme);
                window.UpdateLayout();

                var darkPrimary = Assert.IsType<SolidColorBrush>(
                    Application.Current.FindResource("TextPrimaryBrush"));
                var darkSecondary = Assert.IsType<SolidColorBrush>(
                    Application.Current.FindResource("TextSecondaryBrush"));
                Assert.NotEqual(lightPrimary.Color, darkPrimary.Color);
                Assert.NotEqual(lightSecondary.Color, darkSecondary.Color);
                Assert.Equal(darkPrimary.Color, Assert.IsType<SolidColorBrush>(textBlocks[0].Foreground).Color);
                Assert.Equal(darkSecondary.Color, Assert.IsType<SolidColorBrush>(textBlocks[1].Foreground).Color);
            }
            finally
            {
                window?.Close();
                ThemeManager.Apply(UserSettings.LightTheme);
            }
        });
    }

    [Theory]
    [InlineData(UserSettings.JapaneseLanguage, UserSettings.LightTheme, "公開ページを開く")]
    [InlineData(UserSettings.EnglishLanguage, UserSettings.DarkTheme, "Open public page")]
    [InlineData(UserSettings.KoreanLanguage, UserSettings.LightTheme, "공개 페이지 열기")]
    public void Scorebook_navigation_and_result_text_remain_usable_at_minimum_size(
        string language,
        string theme,
        string publicPageButtonText)
    {
        using var databaseFixture = new DatabaseFixture();
        databaseFixture.AddPlay("scorebook-play", "2026-08-24T20:29:00+09:00", 930430, 1514);
        applicationFixture.Run(() =>
        {
            MainWindow? window = null;
            try
            {
                foreach (var resourceName in new[] { "Theme.xaml", "Components.xaml", "Strings.xaml" })
                {
                    Application.Current.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri($"/DDRGpScoreViewer;component/Resources/{resourceName}", UriKind.Relative),
                    });
                }

                Localization.Configure(language);
                ThemeManager.Apply(theme);
                window = new MainWindow(new ViewerDatabasePaths(
                    ViewerDatabaseEnvironment.Development, databaseFixture.DirectoryPath,
                    databaseFixture.MasterPath, databaseFixture.CatalogPath, databaseFixture.ScorePath,
                    Path.Combine(databaseFixture.DirectoryPath, "evaluation.db"),
                    Path.Combine(databaseFixture.DirectoryPath, "data"),
                    Path.Combine(databaseFixture.DirectoryPath, "logs"),
                    Path.Combine(databaseFixture.DirectoryPath, "viewer-settings.json")))
                {
                    Width = 960,
                    Height = 640,
                };
                window.ViewModel.Load(databaseFixture.ScorePath, databaseFixture.MasterPath, databaseFixture.CatalogPath, persist: false);
                window.ViewModel.BestLevelFilter = "level_17";
                window.Show();
                DrainDispatcher(window.Dispatcher);

                var navigation = new[] { window.HomeNavigation, window.BestNavigation, window.HistoryNavigation, window.FlareSkillNavigation, window.SettingsNavigation, window.DataManagementNavigation };
                Assert.Equal(72, window.RailColumn.ActualWidth);
                Assert.Equal(Localization.Get("プレー履歴"), window.HistoryNavigation.Content);
                Assert.Equal(Localization.Get("記録の管理"), window.DataManagementNavigation.Content);
                var previousBottom = 0.0;
                foreach (var button in navigation)
                {
                    var position = button.TranslatePoint(new Point(), window.NavigationRail);
                    Assert.True(position.Y >= previousBottom);
                    Assert.True(position.X + button.ActualWidth <= window.NavigationRail.ActualWidth);
                    Assert.Equal(button.Content, button.ToolTip);
                    Assert.Equal(button.Content, AutomationProperties.GetName(button));
                    previousBottom = position.Y + button.ActualHeight;
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    DrainDispatcher(window.Dispatcher);
                    Assert.Equal("Selected", button.Tag);
                    Assert.Single(navigation, candidate => Equals(candidate.Tag, "Selected"));
                    if (button == window.SettingsNavigation)
                    {
                        Assert.Equal(publicPageButtonText, window.OpenPublicPlayerPageButton.Content);
                    }
                }

                window.BestNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.ViewModel.SelectChartBest(window.ViewModel.ChartBests.First());
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(Localization.Get("楽曲・譜面詳細"), window.PageTitle.Text);
                Assert.Equal(window.ViewModel.ChartDetailSongTitle, window.ChartDetailTitleText.Text);
                Assert.False(BindingOperations.IsDataBound(window.PageTitle, TextBlock.TextProperty));
                window.HomeNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(Localization.Get("ホーム"), window.PageTitle.Text);
                Assert.False(BindingOperations.IsDataBound(window.PageTitle, TextBlock.TextProperty));

                var title = Assert.Single(FindVisualChildren<TextBlock>(window.HomeLatestPlayCard),
                    text => text.Text == window.ViewModel.HomeLatestPlay!.SongTitle);
                Assert.Equal(
                    Assert.IsType<SolidColorBrush>(window.FindResource("TextPrimaryBrush")).Color,
                    Assert.IsType<SolidColorBrush>(title.Foreground).Color);
                window.HistoryNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                Assert.All(window.ViewModel.Plays, play => Assert.False(string.IsNullOrWhiteSpace(play.CompactPlayedAtDisplay)));
            }
            finally
            {
                window?.PrepareForApplicationExit();
                window?.Close();
                ThemeManager.Apply(UserSettings.LightTheme);
                Localization.Configure(UserSettings.JapaneseLanguage);
            }
        });
    }

    [Fact]
    public void Flare_skill_page_exposes_available_style_zero_and_unavailable_states()
    {
        using var databaseFixture = new DatabaseFixture();
        databaseFixture.AddMasterSongAndChart(
            "flare-song", "FLARE SONG", "Artist", "flare-chart",
            version: "DanceDanceRevolution WORLD");
        databaseFixture.AddPlay(
            "flare-play", "2026-09-17T20:29:00+09:00", 930_000, 1_514,
            "flare-song", "flare-chart", "EX");
        applicationFixture.Run(() =>
        {
            MainWindow? window = null;
            try
            {
                foreach (var resourceName in new[] { "Theme.xaml", "Components.xaml", "Strings.xaml" })
                {
                    Application.Current.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri($"/DDRGpScoreViewer;component/Resources/{resourceName}", UriKind.Relative),
                    });
                }

                Localization.Configure(UserSettings.JapaneseLanguage);
                window = new MainWindow(new ViewerDatabasePaths(
                    ViewerDatabaseEnvironment.Development, databaseFixture.DirectoryPath,
                    databaseFixture.MasterPath, databaseFixture.CatalogPath, databaseFixture.ScorePath,
                    Path.Combine(databaseFixture.DirectoryPath, "evaluation.db"),
                    Path.Combine(databaseFixture.DirectoryPath, "data"),
                    Path.Combine(databaseFixture.DirectoryPath, "logs"),
                    Path.Combine(databaseFixture.DirectoryPath, "viewer-settings.json")));
                window.ViewModel.Load(databaseFixture.ScorePath, databaseFixture.MasterPath, databaseFixture.CatalogPath, persist: false);
                window.Show();
                window.FlareSkillNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);

                Assert.Equal(4, window.ContentTabs.SelectedIndex);
                Assert.Equal("Selected", window.FlareSkillNavigation.Tag);
                Assert.True(window.ViewModel.IsFlareSkillAvailable);
                Assert.Equal("1,016", window.ViewModel.FlareTotalDisplay);
                Assert.Equal(Visibility.Visible, window.ViewModel.FlareSkillContentVisibility);
                Assert.Equal("なし", window.ViewModel.FlareRankJapaneseDisplay);
                Assert.Equal("NONE +++ / 1,500", window.ViewModel.FlareNextRankThresholdDisplay);
                Assert.Equal(3.2d, window.ViewModel.FlareRankProgress, precision: 5);
                Assert.IsType<FlareSkillCategoryResult>(window.FlareClassicColumn.Content);
                Assert.IsType<FlareSkillCategoryResult>(window.FlareWhiteColumn.Content);
                Assert.IsType<FlareSkillCategoryResult>(window.FlareGoldColumn.Content);
                Assert.Contains(
                    "ゲーム内の数値と異なる場合があります。",
                    window.FlareSkillDisclaimer.Text,
                    StringComparison.Ordinal);

                var titleTop = window.PageTitle.TranslatePoint(new Point(0, 0), window).Y;
                var selectorTop = window.FlareSingleButton.TranslatePoint(new Point(0, 0), window).Y;
                Assert.True(selectorTop < titleTop + window.PageTitle.ActualHeight);
                Assert.True(selectorTop + window.FlareSingleButton.ActualHeight > titleTop);

                var categoryColors = new[] { "#C97C4E", "#96B3C4", "#D9A31E" };
                var categoryColumns = new[] { window.FlareClassicColumn, window.FlareWhiteColumn, window.FlareGoldColumn };
                for (var index = 0; index < categoryColumns.Length; index++)
                {
                    var swatch = Assert.Single(
                        FindVisualChildren<Border>(categoryColumns[index]),
                        border => border.Height == 4d);
                    Assert.Equal((Color)ColorConverter.ConvertFromString(categoryColors[index]),
                        Assert.IsType<SolidColorBrush>(swatch.Background).Color);
                }

                var difficultyText = Assert.Single(
                    FindVisualChildren<TextBlock>(window.FlareGoldColumn),
                    text => text.Text == "EXP");
                var difficultyBadge = Assert.IsType<Border>(VisualTreeHelper.GetParent(difficultyText));
                Assert.Equal((Color)ColorConverter.ConvertFromString("#27A85A"),
                    Assert.IsType<SolidColorBrush>(difficultyBadge.Background).Color);
                var flareText = Assert.Single(
                    FindVisualChildren<TextBlock>(window.FlareGoldColumn),
                    text => text.Text == "FLARE EX");
                var flareBadge = Assert.IsType<Border>(VisualTreeHelper.GetParent(flareText));
                var flareBrush = Assert.IsType<LinearGradientBrush>(flareBadge.Background);
                var canonicalFlareBadge = new Border
                {
                    Style = Assert.IsType<Style>(Application.Current.FindResource("FlareBadgeStyle")),
                    Tag = "EX",
                };
                var canonicalFlareBrush = Assert.IsType<LinearGradientBrush>(canonicalFlareBadge.Background);
                Assert.Equal(
                    canonicalFlareBrush.GradientStops.Select(stop => stop.Color).ToArray(),
                    flareBrush.GradientStops.Select(stop => stop.Color).ToArray());

                var jupiterBrush = Assert.IsType<LinearGradientBrush>(
                    Application.Current.FindResource("FlareRankJupiterBrush"));
                Assert.Equal(
                    new[] { "#FFC27834", "#FF9E5314", "#FF783A08" },
                    jupiterBrush.GradientStops.Select(stop => stop.Color.ToString()).ToArray());

                window.FlareDoubleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                Assert.Equal("DOUBLE", window.ViewModel.FlareSkillPlayStyle);
                Assert.Equal("0", window.ViewModel.FlareTotalDisplay);
                Assert.Equal("NONE", window.ViewModel.FlareRankMainDisplay);
                Assert.Equal("0 / 30", window.ViewModel.FlareGold.CountDisplay);
                Assert.Empty(window.ViewModel.FlareGold.TopCharts);
                Assert.Null(window.ViewModel.FlareGold.RunnerUp);

                window.ViewModel.Load(
                    Path.Combine(databaseFixture.DirectoryPath, "missing.sqlite"),
                    databaseFixture.MasterPath,
                    persist: false);
                Assert.Equal(Visibility.Visible, window.ViewModel.DataVisibility);
                Assert.Equal(Visibility.Visible, window.ViewModel.FlareSkillUnavailableVisibility);
                Assert.Equal(Visibility.Collapsed, window.ViewModel.FlareSkillContentVisibility);
            }
            finally
            {
                window?.PrepareForApplicationExit();
                window?.Close();
            }
        });
    }

    [Theory]
    [InlineData(UserSettings.JapaneseLanguage, UserSettings.LightTheme, 1280, 760)]
    [InlineData(UserSettings.JapaneseLanguage, UserSettings.DarkTheme, 960, 640)]
    [InlineData(UserSettings.EnglishLanguage, UserSettings.DarkTheme, 1280, 760)]
    [InlineData(UserSettings.EnglishLanguage, UserSettings.DarkTheme, 960, 640)]
    [InlineData(UserSettings.KoreanLanguage, UserSettings.DarkTheme, 1280, 760)]
    [InlineData(UserSettings.KoreanLanguage, UserSettings.LightTheme, 960, 640)]
    public void Flare_columns_keep_runner_up_fixed_and_preserve_theme_and_result_states(
        string language, string theme, double width, double height)
    {
        using var database = new DatabaseFixture();
        foreach (var (version, category) in new[]
        {
            ("DDR X2", "classic"), ("DanceDanceRevolution A", "white"),
            ("DanceDanceRevolution WORLD", "gold"),
        })
        {
            for (var index = 0; index < 31; index++)
            {
                var id = $"{category}-{index:00}";
                database.AddMasterSongAndChart(id, $"50th Memorial Songs -二人の時 ～under the cherry blossoms～- {index:00}",
                    "Artist", id, level: 19, version: version);
                database.AddPlay(id, "2026-10-20T12:00:00+09:00", 990_000, 1500, id, id, "EX");
            }
        }
        database.AddPlay("unknown", "2026-10-20T12:00:00+09:00", 990_000, 1500, "missing", "missing", "EX");
        applicationFixture.Run(() =>
        {
            MainWindow? window = null;
            try
            {
                foreach (var resource in new[] { "Theme.xaml", "Components.xaml", "Strings.xaml" })
                {
                    Application.Current.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri($"/DDRGpScoreViewer;component/Resources/{resource}", UriKind.Relative),
                    });
                }
                Localization.Configure(language);
                ThemeManager.Apply(theme);
                window = new MainWindow(new ViewerDatabasePaths(
                    ViewerDatabaseEnvironment.Development, database.DirectoryPath,
                    database.MasterPath, database.CatalogPath, database.ScorePath, null,
                    Path.Combine(database.DirectoryPath, "data"), Path.Combine(database.DirectoryPath, "logs"),
                    Path.Combine(database.DirectoryPath, "settings.json")))
                { MinWidth = width, MinHeight = height, Width = width, Height = height };
                window.ViewModel.Load(database.ScorePath, database.MasterPath, database.CatalogPath, persist: false);
                window.Show();
                window.FlareSkillNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);

                Assert.Equal("WORLD", window.ViewModel.FlareRankMainDisplay);
                Assert.Equal("95,760", window.ViewModel.FlareTotalDisplay);
                Assert.Equal(100d, window.ViewModel.FlareRankProgress);
                Assert.Equal(Localization.Get("到達済み"), window.ViewModel.FlarePointsToNextDisplay);
                Assert.Equal(Localization.Get("最高ランク"), window.ViewModel.FlareNextRankThresholdDisplay);
                Assert.Equal(Visibility.Visible, window.FlareExclusionNotice.Visibility);
                Assert.Contains("1", window.ViewModel.FlareAbnormalExclusionDisplay);
                Assert.Same(Application.Current.FindResource("FlareRankWorldBrush"), window.FlareRankMain.Foreground);
                Assert.Same(window.FindResource("FlareWorldBackgroundBrush"), window.FlareSummaryTint.Background);
                Assert.Same(Application.Current.FindResource("FlareRankWorldBrush"), window.FlareRankSub.Foreground);
                Assert.Same(Application.Current.FindResource("TextPrimaryBrush"), window.FlareTotal.Foreground);
                Assert.All(new[] { window.FlareRankMain, window.FlareRankSub, window.FlareTotal },
                    value => Assert.Equal(FontWeights.Black, value.FontWeight));
                Assert.Equal(FontNumeralAlignment.Tabular, Typography.GetNumeralAlignment(window.FlareTotal));
                var pointsToNext = FindBoundText(window.FlareSummary, nameof(window.ViewModel.FlarePointsToNextDisplay));
                Assert.Same(window.FindResource("AccentPrimaryBrush"), pointsToNext.Foreground);
                Assert.Same(window.FindResource("SurfacePrimaryBrush"), window.FlareSummary.Background);
                Assert.Equal(FontNumeralAlignment.Tabular, Typography.GetNumeralAlignment(window.FlareTotal));
                Assert.Same(Application.Current.FindResource("TextSecondaryBrush"), window.FlareCalculationNotes.Foreground);
                Assert.Equal(Localization.Get("次のランクまでの進み具合"),
                    System.Windows.Automation.AutomationProperties.GetName(
                        Assert.Single(FindVisualChildren<ProgressBar>(window.FlareSummary))));

                var columns = new[] { window.FlareClassicColumn, window.FlareWhiteColumn, window.FlareGoldColumn };
                var scrolls = columns.Select(column => Assert.Single(FindVisualChildren<ScrollViewer>(column))).ToArray();
                var (runnerLabel, emptyLabel) = language switch
                {
                    "en" => ("Next candidate #31", "No eligible records"),
                    "ko" => ("다음 후보 31위", "대상 기록이 없습니다"),
                    _ => ("次の候補 31位", "対象の記録がありません"),
                };
                var runners = columns.Select(column => Assert.Single(FindVisualChildren<TextBlock>(column),
                    text => text.IsVisible && text.Text == runnerLabel)).ToArray();
                var runnerY = runners.Select(text => text.TranslatePoint(new Point(), window).Y).ToArray();
                for (var index = 0; index < columns.Length; index++)
                {
                    Assert.True(scrolls[index].ViewportHeight > 0);
                    Assert.Equal(0d, scrolls[index].ScrollableWidth);
                    scrolls[index].ScrollToBottom();
                    DrainDispatcher(window.Dispatcher);
                    Assert.Equal(scrolls[index].ScrollableHeight, scrolls[index].VerticalOffset);
                    Assert.Equal(runnerY, runners.Select(text => text.TranslatePoint(new Point(), window).Y).ToArray());
                    if (index + 1 < columns.Length) Assert.Equal(0d, scrolls[index + 1].VerticalOffset);
                    var last = Assert.Single(FindVisualChildren<TextBlock>(columns[index]), text => text.Text == "30");
                    Assert.True(last.TranslatePoint(new Point(), scrolls[index]).Y < scrolls[index].ViewportHeight);
                    Assert.True(runnerY[index] + runners[index].ActualHeight < window.ActualHeight);
                    var category = Assert.IsType<FlareSkillCategoryResult>(columns[index].Content);
                    var footer = Assert.IsType<Grid>(VisualTreeHelper.GetParent(runners[index]));
                    if (language == UserSettings.EnglishLanguage)
                    {
                        Assert.True(runners[index].ActualHeight <= 36);
                    }
                    else
                    {
                        AssertTextFits(runners[index], footer);
                        Assert.True(runners[index].ActualHeight <= 20);
                    }
                    var runnerTitle = Assert.Single(FindVisualChildren<TextBlock>(footer),
                        text => Equals(text.ToolTip, category.RunnerUp!.SongTitle));
                    Assert.Equal(TextTrimming.CharacterEllipsis, runnerTitle.TextTrimming);
                    Assert.True(runnerTitle.ActualWidth >= 80);
                    AssertTextFits(Assert.Single(FindVisualChildren<TextBlock>(footer),
                        text => text.Text == category.RunnerUp!.FlareRankDisplay), footer);
                    var title = Assert.Single(FindVisualChildren<TextBlock>(columns[index]),
                        text => ReferenceEquals(text.DataContext, category.TopCharts[29]) && Equals(text.ToolTip, text.Text));
                    Assert.Equal(TextTrimming.CharacterEllipsis, title.TextTrimming);
                    var row = Assert.IsType<Grid>(VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(title)));
                    var skill = Assert.Single(FindVisualChildren<TextBlock>(row), text => text.Text == category.TopCharts[29].FlareSkillDisplay);
                    var badgeText = Assert.Single(FindVisualChildren<TextBlock>(row), text => text.Text == category.TopCharts[29].FlareRankDisplay);
                    AssertTextFits(skill, row);
                    AssertTextFits(badgeText, row);
                }
                window.FlareCalculationNotes.IsExpanded = true;
                DrainDispatcher(window.Dispatcher);
                Localization.ApplyToWindow(window);
                Assert.All(scrolls, scroll => Assert.True(scroll.ViewportHeight > 0));
                Assert.Contains(FindVisualChildren<TextBlock>(window.FlareCalculationNotes),
                    text => text.Text == Localization.Get("保存済みのFLARE I〜EXと現在の曲・譜面の情報を使います。いまGPで遊べる曲は、過去のアーケード曲も含みます。"));
                ThemeManager.Apply(theme == UserSettings.LightTheme ? UserSettings.DarkTheme : UserSettings.LightTheme);
                DrainDispatcher(window.Dispatcher);
                Assert.Same(Application.Current.FindResource("FlareRankWorldBrush"), window.FlareRankMain.Foreground);
                Assert.Same(window.FindResource("FlareWorldBackgroundBrush"), window.FlareSummaryTint.Background);
                Assert.Same(Application.Current.FindResource("TextPrimaryBrush"), window.FlareTotal.Foreground);
                var badge = Assert.IsType<Border>(VisualTreeHelper.GetParent(
                    FindVisualChildren<TextBlock>(columns[0]).First(text => text.Text == "FLARE EX")));
                var canonical = new Border { Style = (Style)Application.Current.FindResource("FlareBadgeStyle"), Tag = "EX" };
                var expectedBrush = Assert.IsType<LinearGradientBrush>(canonical.Background);
                var actualBrush = Assert.IsType<LinearGradientBrush>(badge.Background);
                Assert.Equal(expectedBrush.StartPoint, actualBrush.StartPoint);
                Assert.Equal(expectedBrush.EndPoint, actualBrush.EndPoint);
                Assert.Equal(expectedBrush.GradientStops.Select(stop => (stop.Offset, stop.Color)),
                    actualBrush.GradientStops.Select(stop => (stop.Offset, stop.Color)));
                database.ExecuteMasterSql("UPDATE charts SET level = 15;");
                window.ViewModel.RefreshFlareSkill();
                DrainDispatcher(window.Dispatcher);
                Assert.Equal("SUN", window.ViewModel.FlareRankMainDisplay);
                Assert.Equal("+++", window.ViewModel.FlareRankSubDisplay);
                Assert.Same(Application.Current.FindResource("FlareRankSunBrush"), window.FlareRankMain.Foreground);
                Assert.Same(window.FindResource("FlareSunBackgroundBrush"), window.FlareSummaryTint.Background);
                Assert.Same(Application.Current.FindResource("FlareRankSunBrush"), window.FlareRankSub.Foreground);
                database.ExecuteMasterSql("UPDATE charts SET level = 8;");
                window.ViewModel.RefreshFlareSkill();
                DrainDispatcher(window.Dispatcher);
                Assert.Equal("SATURN", window.FlareRankMain.Text);
                Assert.Equal("++", window.FlareRankSub.Text);
                Assert.Same(window.FlareRankMain.Foreground, window.FlareRankSub.Foreground);
                Assert.Same(window.FindResource("FlareSaturnBackgroundBrush"), window.FlareSummaryTint.Background);
                Assert.Same(window.FindResource("FlareSaturnProgressBrush"), Assert.Single(FindVisualChildren<ProgressBar>(window.FlareSummary)).Foreground);
                AssertVerticalGradient(window.FlareRankMain.Foreground,
                    theme == UserSettings.LightTheme
                        ? new[] { (0d, "#FFB3E2"), (0.52, "#D95796"), (1d, "#7E2D8A") }
                        : new[] { (0d, "#D63384"), (0.52, "#A8286B"), (1d, "#641E6B") });
                window.FlareDoubleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);
                Assert.Equal("0", window.ViewModel.FlareTotalDisplay);
                Assert.Equal("NONE", window.ViewModel.FlareRankMainDisplay);
                Assert.Same(Application.Current.FindResource("FlareRankNoneBrush"), window.FlareRankMain.Foreground);
                Assert.Same(window.FindResource("FlareNoneBackgroundBrush"), window.FlareSummaryTint.Background);
                Assert.All(new[] { window.ViewModel.FlareClassic, window.ViewModel.FlareWhite, window.ViewModel.FlareGold },
                    category => { Assert.Empty(category.TopCharts); Assert.False(category.HasRunnerUp); });
                Assert.All(columns, column => Assert.Single(FindVisualChildren<TextBlock>(column),
                    text => text.IsVisible && text.Text == emptyLabel));
            }
            finally
            {
                window?.PrepareForApplicationExit();
                window?.Close();
                ThemeManager.Apply(UserSettings.LightTheme);
                Localization.Configure(UserSettings.JapaneseLanguage);
            }
        });
    }

    [Theory]
    [InlineData(
        UserSettings.EnglishLanguage,
        "Total",
        "To the next rank",
        "Records used for calculation")]
    [InlineData(
        UserSettings.KoreanLanguage,
        "합계",
        "다음 랭크까지",
        "계산에 쓰는 기록")]
    public void Flare_skill_static_labels_are_localized(
        string language,
        string categoryTotal,
        string nextRank,
        string progress)
    {
        using var databaseFixture = new DatabaseFixture();
        applicationFixture.Run(() =>
        {
            MainWindow? window = null;
            try
            {
                foreach (var resourceName in new[] { "Theme.xaml", "Components.xaml", "Strings.xaml" })
                {
                    Application.Current.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri($"/DDRGpScoreViewer;component/Resources/{resourceName}", UriKind.Relative),
                    });
                }

                Localization.Configure(language);
                window = new MainWindow(new ViewerDatabasePaths(
                    ViewerDatabaseEnvironment.Development, databaseFixture.DirectoryPath,
                    databaseFixture.MasterPath, databaseFixture.CatalogPath, databaseFixture.ScorePath,
                    Path.Combine(databaseFixture.DirectoryPath, "evaluation.db"),
                    Path.Combine(databaseFixture.DirectoryPath, "data"),
                    Path.Combine(databaseFixture.DirectoryPath, "logs"),
                    Path.Combine(databaseFixture.DirectoryPath, "viewer-settings.json")));
                window.ViewModel.Load(
                    databaseFixture.ScorePath,
                    databaseFixture.MasterPath,
                    databaseFixture.CatalogPath,
                    persist: false);
                window.Show();
                window.FlareSkillNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);

                var displayedTexts = FindVisualChildren<TextBlock>(window)
                    .Select(text => text.Text)
                    .ToArray();
                Assert.Contains(categoryTotal, displayedTexts);
                Assert.Contains(nextRank, displayedTexts);
                Assert.Equal(progress, window.FlareCalculationNotes.Header);
                Assert.False(window.FlareCalculationNotes.IsExpanded);
                Assert.Equal(Visibility.Collapsed, window.FlareExclusionNotice.Visibility);
                Assert.Equal(string.Empty, window.ViewModel.FlareRankJapaneseDisplay);
                Assert.DoesNotContain("なし", displayedTexts);
            }
            finally
            {
                window?.PrepareForApplicationExit();
                window?.Close();
                Localization.Configure(UserSettings.JapaneseLanguage);
            }
        });
    }

    [Theory]
    [InlineData(UserSettings.JapaneseLanguage, UserSettings.LightTheme, "Webに自己ベストを送る")]
    [InlineData(UserSettings.EnglishLanguage, UserSettings.DarkTheme, "Share personal bests on the Web")]
    [InlineData(UserSettings.KoreanLanguage, UserSettings.LightTheme, "웹에 개인 최고 기록 보내기")]
    public void Public_data_settings_are_compact_localized_and_use_existing_control_styles(
        string language,
        string theme,
        string heading)
    {
        using var databaseFixture = new DatabaseFixture();
        applicationFixture.Run(() =>
        {
            MainWindow? window = null;
            try
            {
                foreach (var resourceName in new[] { "Theme.xaml", "Components.xaml", "Strings.xaml" })
                {
                    Application.Current.Resources.MergedDictionaries.Add(
                        new ResourceDictionary
                        {
                            Source = new Uri(
                                $"/DDRGpScoreViewer;component/Resources/{resourceName}",
                                UriKind.Relative),
                        });
                }
                Localization.Configure(language);
                ThemeManager.Apply(theme);
                window = new MainWindow(new ViewerDatabasePaths(
                    ViewerDatabaseEnvironment.Development, databaseFixture.DirectoryPath,
                    databaseFixture.MasterPath, databaseFixture.CatalogPath,
                    databaseFixture.ScorePath,
                    Path.Combine(databaseFixture.DirectoryPath, "evaluation.db"),
                    Path.Combine(databaseFixture.DirectoryPath, "data"),
                    Path.Combine(databaseFixture.DirectoryPath, "logs"),
                    Path.Combine(databaseFixture.DirectoryPath, "viewer-settings.json")))
                {
                    Width = 960,
                    Height = 640,
                };
                window.Show();
                window.SettingsNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                DrainDispatcher(window.Dispatcher);

                Assert.Equal(Visibility.Collapsed, window.WebBestSyncToggle.Visibility);
                Assert.False(window.WebBestSyncToggle.IsEnabled);
                Assert.Equal(Localization.Get("連携停止中"), window.WebBestSyncStatusText.Text);
                Assert.False(window.SyncWebBestsNowButton.IsEnabled);
                Assert.Contains(heading, FindVisualChildren<TextBlock>(window).Select(text => text.Text));
                var settingsTexts = FindVisualChildren<TextBlock>(window).Select(text => text.Text).ToArray();
                Assert.DoesNotContain(Localization.Get("起動時の監視と保存できない結果の通知を設定します"), settingsTexts);
                Assert.DoesNotContain(Localization.Get("自己ベストの初期表示と起動時の画面を設定します"), settingsTexts);
                Assert.Equal(string.Empty, window.PageSubtitle.Text);
                Assert.Equal(Visibility.Collapsed, window.WebBestSyncStatusMessageText.Visibility);
                window.ViewModel.ApplyWebBestSyncState(new WebBestSyncSnapshot(
                    true, false, WebBestSyncStatus.Idle, null, 0, null, null, []));
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(Visibility.Collapsed, window.WebBestSyncStatusMessageText.Visibility);
                window.ViewModel.ApplyWebBestSyncState(new WebBestSyncSnapshot(
                    true, false, WebBestSyncStatus.ErrorRetryable, null, 0, null, "NETWORK_ERROR", []));
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(Visibility.Visible, window.WebBestSyncStatusMessageText.Visibility);
                Assert.False(string.IsNullOrWhiteSpace(window.WebBestSyncStatusMessageText.Text));
                Assert.NotNull(BindingOperations.GetBinding(window.WebBestSyncToggle, Button.ContentProperty));

                var webSettingsPanel = Assert.IsType<StackPanel>(window.ConnectWebAccountButton.Parent);
                Assert.Equal(new[] { Localization.Get("アカウントを作成・引き継ぐ") },
                    FindVisualChildren<Button>(webSettingsPanel)
                        .Where(button => button.IsVisible).Select(button => button.Content?.ToString()).ToArray());

                var identityStore = new FileWebPlayerIdentityStore(
                    Path.Combine(databaseFixture.DirectoryPath, "web-player-identity.development.json"),
                    Path.Combine(databaseFixture.DirectoryPath, "web-player-credential.development.bin"));
                identityStore.SaveRegistered("p_XXXXXXXXXXXXXXXXXXXXXX", "test-credential", "Existing player");
                window.ViewModel.ApplyWebBestSyncState(new WebBestSyncSnapshot(
                    false, false, WebBestSyncStatus.Disabled, null, 0, null, null, []));
                DrainDispatcher(window.Dispatcher);
                window.UpdateLayout();
                Assert.False(window.ConnectWebAccountButton.IsVisible);
                Assert.True(window.WebBestSyncToggle.IsVisible);
                Assert.True(window.WebBestSyncToggle.IsEnabled);
                Assert.Equal(Localization.Get("連携を再開する"), window.WebBestSyncToggle.Content);
                Assert.Equal(Localization.Get("連携を再開する"),
                    FindVisualChildren<TextBlock>(window.WebBestSyncToggle).Single().Text);
                window.ViewModel.ApplyWebBestSyncState(new WebBestSyncSnapshot(
                    true, false, WebBestSyncStatus.Idle, null, 0, null, null, []));
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(Localization.Get("連携を停止する"),
                    FindVisualChildren<TextBlock>(window.WebBestSyncToggle).Single().Text);
                window.ViewModel.ApplyWebBestSyncState(new WebBestSyncSnapshot(
                    false, false, WebBestSyncStatus.Disabled, null, 0, null, null, []));
                DrainDispatcher(window.Dispatcher);
                Assert.True(window.OpenWebProfileButton.IsVisible);
                Assert.False(window.SyncWebBestsNowButton.IsEnabled);
                Assert.False(window.WebConnectionExpander.IsExpanded);
                Assert.Equal(4, FindVisualChildren<Button>(webSettingsPanel).Count(button => button.IsVisible));

                window.WebConnectionExpander.IsExpanded = true;
                window.UpdateLayout();
                Assert.Contains(Localization.Get("Google連携の設定をWebで開く"),
                    FindVisualChildren<Button>(webSettingsPanel)
                        .Where(button => button.IsVisible).Select(button => button.Content?.ToString()));
                Assert.False(window.GoogleConnectButton.IsVisible);
                Assert.False(window.GoogleUnlinkButton.IsVisible);
                Assert.DoesNotContain(Localization.Get("プレイヤー情報を更新"),
                    FindVisualChildren<Button>(webSettingsPanel).Select(button => button.Content?.ToString()));
                Assert.DoesNotContain(Localization.Get("公開データを削除"),
                    FindVisualChildren<Button>(webSettingsPanel).Select(button => button.Content?.ToString()));
                Assert.DoesNotContain(Localization.Get("このPCの対象データでWebのBestを置き換える"),
                    FindVisualChildren<Button>(webSettingsPanel).Select(button => button.Content?.ToString()));
                Assert.DoesNotContain(Localization.Get("公開プレイヤー名"),
                    FindVisualChildren<TextBlock>(webSettingsPanel).Select(text => text.Text));

                identityStore.SetAuthenticationInvalid(true);
                window.ViewModel.ApplyWebBestSyncState(new WebBestSyncSnapshot(
                    false, false, WebBestSyncStatus.AuthInvalid, null, 0, null, null, []));
                DrainDispatcher(window.Dispatcher);
                window.UpdateLayout();
                window.WebConnectionExpander.IsExpanded = true;
                window.UpdateLayout();
                Assert.Equal(new[] { Localization.Get("アカウントを作成・引き継ぐ"), Localization.Get("このPCの連携情報を削除") },
                    FindVisualChildren<Button>(webSettingsPanel)
                        .Where(button => button.IsVisible).Select(button => button.Content?.ToString()).ToArray());
                Assert.Equal("p_XXXXXXXXXXXXXXXXXXXXXX", identityStore.Load().PublicPlayerId);
            }
            finally
            {
                window?.PrepareForApplicationExit();
                window?.Close();
                ThemeManager.Apply(UserSettings.LightTheme);
                Localization.Configure(UserSettings.JapaneseLanguage);
            }
        });
    }


    [Theory]
    [InlineData("ja", "light", 1280, 760)]
    [InlineData("ja", "dark", 960, 640)]
    [InlineData("en", "light", 1280, 760)]
    [InlineData("en", "dark", 960, 640)]
    [InlineData("ko", "light", 1280, 760)]
    [InlineData("ko", "dark", 960, 640)]
    public void Web_sending_keeps_scope_actions_and_recovery_visible_with_diagnostics_in_details(
        string language, string theme, double width, double height)
    {
        foreach (var state in new[] { "ready", "stopped", "unlinked", "pending", "auth", "network", "state-file" })
        {
            using var database = new DatabaseFixture();
            using var handler = new StartupWebHandler();
            applicationFixture.Run(() =>
            {
                MainWindow? window = null;
                try
                {
                    PrepareStartupResources();
                    Localization.Configure(language);
                    ThemeManager.Apply(theme);
                    var paths = StartupPaths(database);
                    paths.EnsureDefaultDirectories();
                    var registered = state is "ready" or "stopped" or "network";
                    var identity = new FileWebPlayerIdentityStore(paths.WebPlayerIdentityPath, paths.WebPlayerCredentialPath);
                    if (registered || state == "auth") identity.SaveRegistered("p_XXXXXXXXXXXXXXXXXXXXXX", "fixture-credential", "Player");
                    if (state == "auth") identity.SetAuthenticationInvalid(true);
                    if (state == "pending")
                        new FileAppAuthorizationStore(paths.WebPlayerCredentialPath + ".authorization").Save(new(
                            "fixture", "fixture-secret", "connect", null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(10)));
                    if (state == "state-file")
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(paths.WebBestSyncStatePath)!);
                        File.WriteAllText(paths.WebBestSyncStatePath, "not sqlite");
                    }
                    window = new MainWindow(paths, handler)
                    {
                        Width = width,
                        MinWidth = width,
                        Height = height,
                        MinHeight = height,
                    };
                    window.Show();
                    window.SettingsNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (state != "state-file")
                        window.ViewModel.ApplyWebBestSyncState(new WebBestSyncSnapshot(
                            state is "ready" or "network", false,
                            state == "network" ? WebBestSyncStatus.ErrorRetryable : state == "auth" ? WebBestSyncStatus.AuthInvalid :
                            state == "ready" ? WebBestSyncStatus.Idle : WebBestSyncStatus.Disabled,
                            DateTimeOffset.Parse("2026-11-15T12:34:56+09:00"), 0, null,
                            state == "network" ? "NETWORK_ERROR" : null,
                            state == "network" ? [new WebBestSyncEntry("fixture", "new", null, null)] : []));
                    DrainDispatcher(window.Dispatcher);
                    Assert.Equal(Localization.Get("公開対象：自動記録の自己ベスト"), window.WebPublicSummary.Text);
                    Assert.Equal(registered, window.WebBestSyncToggle.IsVisible);
                    Assert.Equal(!registered, window.WebPublicAudience.IsVisible);
                    Assert.DoesNotContain(FindVisualChildren<TextBlock>(window.WebSettingsCard),
                        text => text.Text == Localization.Get("送信を止めても、公開した記録は残ります。"));
                    if (state == "stopped") Assert.Equal(Localization.Get("送信停止中（公開は継続）"), window.WebBestSyncStatusText.Text);
                    Assert.Equal(registered, window.WebBestSyncToggle.IsEnabled);
                    Assert.Equal(state is "ready" or "network", window.SyncWebBestsNowButton.IsEnabled);
                    Assert.Equal(!registered && state != "state-file", window.ConnectWebAccountButton.IsVisible && window.ConnectWebAccountButton.IsEnabled);
                    Assert.Equal(state == "pending" ? Visibility.Visible : Visibility.Collapsed, window.ViewModel.WebAuthorizationPendingVisibility);
                    Assert.Equal(Localization.Get("公開する記録について"), window.WebPublicRecordsExpander.Header);
                    Assert.False(window.WebPublicRecordsExpander.IsExpanded);
                    var exclusion = ((StackPanel)window.WebPublicRecordsExpander.Content).Children.OfType<TextBlock>()
                        .Single(t => t.Text == Localization.Get("画像から追加・バックアップから復元したプレーは送信しません。"));
                    Assert.False(exclusion.IsVisible);
                    window.WebPublicRecordsExpander.IsExpanded = true;
                    DrainDispatcher(window.Dispatcher);
                    Assert.True(exclusion.IsVisible);
                    Assert.False(window.WebSyncDiagnosticsExpander.IsExpanded);
                    Assert.False(window.WebBestSyncDiagnosticText.IsVisible);
                    Assert.True(window.WebBestSyncPendingText.IsVisible);
                    Assert.Equal(state == "state-file" ? Localization.Get("未送信: 不明") : Localization.Format("未同期: {0:N0}譜面", state == "network" ? 1 : 0), window.WebBestSyncPendingText.Text);
                    if (state is "network" or "state-file")
                    {
                        Assert.True(window.WebBestSyncStatusMessageText.IsVisible);
                        Assert.Equal(Localization.Get(state == "network"
                            ? "ローカルの保存データには影響しません。通信状態を確認し、自動再試行をお待ちください。"
                            : "Web送信を停止しています。履歴閲覧とローカル保存は利用できます。アプリを終了し、同期状態ファイルのアクセス権と保管状態を確認してから再起動してください。ファイルの削除・再作成は行わないでください。"), window.WebBestSyncStatusMessageText.Text);
                        window.WebSyncDiagnosticsExpander.IsExpanded = true;
                        DrainDispatcher(window.Dispatcher);
                        Assert.True(window.WebBestSyncDiagnosticText.IsVisible);
                        Assert.Contains(state == "network" ? "NETWORK_ERROR" : paths.WebBestSyncStatePath, window.WebBestSyncDiagnosticText.Text);
                    }
                    if (state == "auth") Assert.Equal(Localization.Get("確認が完了するまでWeb同期を停止しています。"), window.WebBestSyncStatusMessageText.Text);
                    if (state == "stopped") Assert.Equal(string.Empty, window.WebBestSyncStatusMessageText.Text);
                    window.SettingsBodyScrollViewer.ScrollToEnd();
                    DrainDispatcher(window.Dispatcher);
                    Assert.Equal(0, window.SettingsBodyScrollViewer.ScrollableWidth);
                    Assert.True(window.SaveSettingsButton.IsVisible);
                    Assert.Equal(window.FindResource("TextPrimaryBrush"), window.WebPublicRecordsExpander.Foreground);
                    Assert.Equal(window.FindResource("TextPrimaryBrush"), window.WebSyncDiagnosticsExpander.Foreground);
                    Assert.Equal(0, handler.RequestCount);
                }
                finally
                {
                    window?.PrepareForApplicationExit();
                    window?.Close();
                    ThemeManager.Apply("light");
                    Localization.Configure("ja");
                }
            });
        }
    }

    [Theory]
    [InlineData("ja", "プレー結果は保存されていません", "曲を特定できませんでした。", "理由を特定できませんでした。")]
    [InlineData("en", "The play result was not saved", "The song could not be identified.", "The reason could not be determined.")]
    [InlineData("ko", "플레이 결과가 저장되지 않았습니다", "곡을 확인할 수 없었습니다.", "이유를 확인할 수 없었습니다.")]
    public void Unresolved_notification_localizes_both_channels_and_keeps_raw_diagnostics(
        string language, string title, string knownMessage, string unknownMessage)
    {
        applicationFixture.Run(() =>
        {
            try
            {
                PrepareStartupResources();
                Localization.Configure(language);
                var vm = new DDRGpScoreViewer.ViewModels.MainViewModel(new ScoreViewerRepository());
                using var tray = new NotificationTray();
                using var lifecycle = new DDRGpScoreViewer.Tray.ApplicationLifecycleCoordinator(
                    tray, () => Task.CompletedTask, () => Task.CompletedTask, () => { }, () => { });
                var diagnostics = new List<UnresolvedCaptureNotification>();
                vm.UnresolvedCaptureDiagnosticRecorded += diagnostics.Add;
                vm.UnresolvedCaptureNotificationRequested += lifecycle.NotifyUnresolvedCapture;
                var publish = typeof(DDRGpScoreViewer.ViewModels.MainViewModel).GetMethod(
                    "PublishUnresolvedCaptureNotifications",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                foreach (var (id, reasons, expected) in new (string, string[], string)[]
                {
                    ("known", ["formal_evidence.identity_visual_ambiguous", "formal_evidence.song_id_missing", "future.unknown"], knownMessage),
                    ("unknown", ["future.unknown"], unknownMessage),
                    ("empty", [], unknownMessage),
                })
                {
                    var result = new CaptureSaveWorkflowResult("completed", 1,
                        new Dictionary<string, int> { ["unresolved"] = 1 }, [], reasons, null,
                        [new CaptureSaveEventResult(id, "unresolved", reasons)]);
                    publish.Invoke(vm, [result]);
                    Assert.Equal(title, vm.UnresolvedNotificationTitle);
                    Assert.Equal(expected, vm.UnresolvedNotificationMessage);
                    Assert.Equal((title, expected), tray.Notifications.Last());
                    Assert.Equal(id, diagnostics.Last().EventId);
                    Assert.Equal(reasons, diagnostics.Last().Reasons);
                }
            }
            finally { Localization.Configure("ja"); }
        });
    }

    private sealed class NotificationTray : DDRGpScoreViewer.Tray.ITrayIconService
    {
        public event EventHandler? StartRequested { add { } remove { } }
        public event EventHandler? StopRequested { add { } remove { } }
        public event EventHandler? ShowRequested { add { } remove { } }
        public event EventHandler? ExitRequested { add { } remove { } }
        public List<(string Title, string Message)> Notifications { get; } = [];
        public void UpdateMenu(TrayMenuState state, string statusText) { }
        public void ShowNotification(string title, string message, DDRGpScoreViewer.Tray.TrayNotificationKind kind)
            => Notifications.Add((title, message));
        public void Dispose() { }
    }

    private sealed record GridItem(string Display);
}

public sealed class LocalizationApplicationFixture : IDisposable
{
    private readonly Application application;
    private readonly Thread applicationThread;

    public LocalizationApplicationFixture()
    {
        using var ready = new ManualResetEventSlim();
        Application? createdApplication = null;
        Exception? startupFailure = null;
        applicationThread = new Thread(() =>
        {
            try
            {
                createdApplication = new Application
                {
                    ShutdownMode = ShutdownMode.OnExplicitShutdown,
                };
                ready.Set();
                createdApplication.Run();
            }
            catch (Exception exception)
            {
                startupFailure = exception;
                ready.Set();
            }
        })
        {
            IsBackground = true,
        };
        applicationThread.SetApartmentState(ApartmentState.STA);
        applicationThread.Start();
        ready.Wait();

        if (startupFailure is not null)
        {
            throw new AggregateException(startupFailure);
        }

        application = createdApplication
            ?? throw new InvalidOperationException("WPF Application was not created.");
    }

    public void Run(Action action) => application.Dispatcher.Invoke(action);

    public Task RunAsync(Func<Task> action) => application.Dispatcher.InvokeAsync(action).Task.Unwrap();

    public void Dispose()
    {
        application.Dispatcher.BeginInvoke(() => application.Shutdown());
        applicationThread.Join();
    }
}
