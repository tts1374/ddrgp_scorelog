using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Xml.Linq;

namespace JacketCatalogCollector.Tests;

public sealed class MainWindowXamlTests
{
    [Fact]
    public void RegistryReviewRendersAndUpdatesModeAliasSearchAndConfirmationGuard()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var report = MasterUpdateServiceTests.ReviewReport();
                var model = new MainViewModel(new ReviewMaster(report), new UnusedProjection());
                model.UpdateMasterAsync().GetAwaiter().GetResult();
                XNamespace p = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
                XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
                var card = new XElement(LoadMainWindow().Descendants().Single(e => e.Attribute(x + "Name")?.Value == "UnregisteredReviewCard"));
                foreach (var handler in card.DescendantsAndSelf().Attributes("Click").ToArray()) handler.Remove();
                var theme = XDocument.Load(Path.Combine(Path.GetDirectoryName(GetMainWindowPath())!, "StudioTheme.xaml")).Root!;
                var xml = new XElement(p + "Window", new XAttribute(XNamespace.Xmlns + "x", x),
                    new XElement(p + "Window.Resources", new XElement(p + "ResourceDictionary",
                        new XElement(p + "ResourceDictionary.MergedDictionaries", theme),
                        new XElement(p + "BooleanToVisibilityConverter", new XAttribute(x + "Key", "BooleanToVisibilityConverter")))), card);
                var window = (Window)XamlReader.Parse(xml.ToString());
                window.DataContext = model;
                var surface = (FrameworkElement)window.Content;
                surface.Measure(new Size(1100, 900));
                surface.Arrange(new Rect(0, 0, 1100, 900));
                surface.UpdateLayout();
                var confirm = Descendants<Button>(surface).Single(b => b.Content?.ToString()?.StartsWith("確認済みの") == true);
                Assert.False(confirm.IsEnabled);
                var row = model.UnregisteredSongs[1];
                var similarDetails = Descendants<TextBlock>(surface).Single(t => ReferenceEquals(t.DataContext, row)
                    && BindingOperations.GetBinding(t, TextBlock.TextProperty)?.Path.Path == "SimilarDetails");
                Assert.Equal(row.SimilarDetails, similarDetails.Text);
                var similarNotice = (Border)((StackPanel)similarDetails.Parent).Parent;
                Assert.Equal(Visibility.Visible, similarNotice.Visibility);
                Assert.Equal(1, Grid.GetRow(similarNotice));
                Assert.Equal(3, Grid.GetColumnSpan(similarNotice));
                Assert.Contains("Existing / Artist", similarDetails.Text);
                var mode = Descendants<ComboBox>(surface).Single(c => ReferenceEquals(c.DataContext, row) && c.ItemsSource == row.RegistrationModes);
                mode.SelectedIndex = 2;
                surface.UpdateLayout();
                Assert.Null(row.SelectedTarget);
                Assert.False(confirm.IsEnabled);
                var alias = Descendants<ComboBox>(surface).Single(c => ReferenceEquals(c.DataContext, row) && c.DisplayMemberPath == "Display");
                alias.SelectedItem = row.AliasTargets[1];
                surface.UpdateLayout();
                Assert.Equal("song_0000000000000002", row.SelectedTarget!.SongId);
                Assert.True(confirm.IsEnabled);
                var search = Descendants<TextBox>(surface).Single(t => ReferenceEquals(t.DataContext, row));
                Assert.Same(window.FindResource("SearchBox"), search.Style);
                var placeholder = (TextBlock)search.Template.FindName("Placeholder", search);
                Assert.Equal("曲名・アーティスト・song_id で絞り込み", placeholder.Text);
                Assert.Equal(Visibility.Visible, placeholder.Visibility);
                search.Text = "Existing";
                surface.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, placeholder.Visibility);
                Assert.Equal("Existing", row.AliasSearch);
                Assert.Single(row.AliasTargets);
                mode.SelectedIndex = 0;
                surface.UpdateLayout();
                Assert.False(confirm.IsEnabled);
            }
            catch (Exception exception) { failure = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T value) yield return value;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
    private sealed class ReviewMaster(UnregisteredSongReport report) : IMasterUpdateService
    {
        public Task<MasterSummary> InspectAsync(string path, CancellationToken token) => throw new NotSupportedException();
        public Task<MasterUpdateResult> UpdateAsync(string path, CancellationToken token) => Task.FromResult(new MasterUpdateResult(null, null!, report));
    }
    private sealed class UnusedProjection : IProjectionService
    {
        public Task<ReviewProjection> LoadAsync(string master, string catalog, CancellationToken token) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData("検索結果から曲を選択", false)]
    [InlineData("予定song", true)]
    public void ReviewSongSelectionUpdatesDraftBeforeBindingGroupCommit(
        string columnHeader, bool reviewed)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var projection = new ProjectionJsonLoader().Load(File.ReadAllText(
                    Path.Combine(AppContext.BaseDirectory, "fixtures", "current.json")));
                var reference = projection.ReviewReferences[0];
                var songs = projection.Songs.ToDictionary(song => song.SongId);
                var draft = new ManualReviewDraft
                {
                    ObservationId = reference.CandidateEvaluation.ObservationId,
                    Status = "hold",
                    TruthSongId = null,
                    Notes = "",
                };
                object row = reviewed
                    ? new ReviewedManualReviewRow(reference, draft, songs)
                    : new ManualReviewDraftRow(reference, draft, songs);
                XElement comboXml;
                if (reviewed)
                {
                    var column = Assert.Single(LoadMainWindow().Descendants(), element =>
                        element.Name.LocalName == "DataGridTemplateColumn"
                        && element.Attribute("Header")?.Value == columnHeader);
                    comboXml = Assert.Single(column.Descendants(), element => element.Name.LocalName == "ComboBox");
                }
                else
                {
                    comboXml = Assert.Single(LoadMainWindow().Descendants(), element =>
                        element.Name.LocalName == "ComboBox"
                        && element.Attribute("AutomationProperties.Name")?.Value == columnHeader);
                }
                foreach (var resource in comboXml.Descendants().Attributes("Foreground").ToList())
                {
                    resource.Remove();
                }
                comboXml.Attribute("Visibility")?.Remove();
                var combo = (ComboBox)XamlReader.Parse(comboXml.ToString());
                var panel = new StackPanel { DataContext = row, BindingGroup = new BindingGroup() };
                panel.Children.Add(combo);
                panel.Measure(new Size(600, 300));
                panel.Arrange(new Rect(0, 0, 600, 300));
                panel.UpdateLayout();

                combo.SelectedItem = projection.Songs[0];

                if (row is ManualReviewDraftRow unreviewedRow)
                {
                    Assert.Equal("song-1", unreviewedRow.TruthSongId);
                    Assert.Equal("confirmed", unreviewedRow.Status);
                    Assert.Null(unreviewedRow.Validate(songs.Keys.ToHashSet()));
                }
                else
                {
                    var reviewedRow = (ReviewedManualReviewRow)row;
                    Assert.Equal("song-1", reviewedRow.DraftSongId);
                    Assert.Equal("confirmed", reviewedRow.DraftStatus);
                    Assert.Null(reviewedRow.Validate(songs.Keys.ToHashSet()));
                }
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "Review binding test did not finish.");
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    public void SharedOperationGuardBlocksConcurrentOperations(
        bool isBusy,
        bool operationActive,
        bool expected)
    {
        Assert.Equal(expected, MainWindow.CanStartOperation(isBusy, operationActive));
    }

    [Fact]
    public void ReviewOperationsUseTheSharedOperationGuard()
    {
        var code = File.ReadAllText(GetMainWindowCodePath());
        foreach (var methodName in new[]
        {
            "ExportManualReview_Click",
            "ImportManualReview_Click",
            "UpdateMaster_Click",
            "UpdateOfficialSnapshot_Click",
            "ReviewAction_Click",
            "ApplyDrafts_Click",
        })
        {
            var start = code.IndexOf(
                $"private async void {methodName}",
                StringComparison.Ordinal);
            Assert.True(start >= 0, $"handler not found: {methodName}");
            var end = code.IndexOf("\n    private ", start + 1, StringComparison.Ordinal);
            var body = code[start..(end >= 0 ? end : code.Length)];
            Assert.Contains("CanStartOperation()", body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RunTextBindingsAreExplicitlyOneWay()
    {
        var testSourcePath = GetTestSourcePath();
        var xamlPath = Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(testSourcePath)!,
            "..",
            "..",
            "src",
            "JacketCatalogCollector",
            "MainWindow.xaml"));
        var document = XDocument.Load(xamlPath);
        var runBindings = document
            .Descendants()
            .Where(element => element.Name.LocalName == "Run")
            .Select(element => element.Attribute("Text")?.Value)
            .Where(value => value?.StartsWith("{Binding ", StringComparison.Ordinal) == true)
            .Cast<string>()
            .ToList();

        Assert.NotEmpty(runBindings);
        Assert.All(runBindings, binding => Assert.Contains("Mode=OneWay", binding));
    }

    [Fact]
    public void StudioOpensOnStepOneAndCollectionRequiresExplicitSelection()
    {
        var document = LoadMainWindow();
        var tabs = document
            .Descendants()
            .Where(element => element.Name.LocalName == "TabItem")
            .Select(element => element.Attribute("AutomationProperties.Name")?.Value)
            .ToList();
        var buttonLabels = document
            .Descendants()
            .Where(element => element.Name.LocalName == "Button")
            .Select(element => element.Attribute("Content")?.Value)
            .ToList();

        Assert.Equal("Step 1  マスタ・公式更新", tabs.First());
        Assert.Contains("Step 2  ジャケット収集", tabs);
        Assert.Contains("Step 3  AI 補助レビュー", tabs);
        Assert.Contains("Step 4  近似 M7 収集", tabs);
        Assert.Contains("Step 5  リリース検証", tabs);
        Assert.Contains("Library  全曲カタログ管理", tabs);
        Assert.True(int.Parse(document.Root!.Attribute("MinWidth")!.Value) <= 1024);
        Assert.Contains(document.Descendants(), element => element.Attribute("Source")?.Value == "StudioTheme.xaml");
        var outer = Assert.Single(document.Root.Elements(), element => element.Name.LocalName == "TabControl");
        Assert.Equal("0", outer.Attribute("SelectedIndex")?.Value);
        Assert.Equal("Left", outer.Attribute("TabStripPlacement")?.Value);
        Assert.Contains("このジャケットを保存", buttonLabels);
        Assert.Contains("収集開始", buttonLabels);
        Assert.Contains("収集を停止", buttonLabels);
        Assert.DoesNotContain("収集を終了", buttonLabels);
        Assert.Contains("ウィンドウを検索", buttonLabels);
        Assert.Contains(document.Descendants(), element =>
            element.Attribute("ItemsSource")?.Value == "{Binding WindowCapture.Candidates}"
            && element.Attribute("SelectedItem")?.Value == "{Binding WindowCapture.SelectedCandidate, Mode=TwoWay}");
        Assert.Contains(document.Descendants(), element =>
            element.Attribute("Content")?.Value == "収集開始"
            && element.Attribute("IsEnabled")?.Value == "{Binding CanStartSelectedCollection}");
        Assert.Contains(
            document.Descendants().Where(element => element.Name.LocalName == "TextBlock"),
            element => element.Attribute("Text")?.Value == "{Binding WindowCapture.TargetDisplay}");
        Assert.Contains(
            document.Descendants().Where(element => element.Name.LocalName == "TextBlock"),
            element => element.Attribute("Text")?.Value == "{Binding CaptureNotice, Mode=OneWay}");
        Assert.Contains(
            document.Descendants().Where(element => element.Name.LocalName == "TextBlock"),
            element => element.Attribute("Text")?.Value
                == "{Binding CaptureStatus}");
        Assert.Contains(document.Descendants(), element =>
            element.Name.LocalName == "ProgressBar"
            && element.Attribute("Value")?.Value == "{Binding Observation.CollectionAcceptedCount, Mode=OneWay}");
        Assert.Contains(
            document.Descendants().Where(element => element.Name.LocalName == "CheckBox"),
            element => element.Descendants().Any(child => child.Attribute("Text")?.Value
                    == "自動保存 (既定OFF)")
                && element.Attribute("IsChecked")?.Value
                    == "{Binding Observation.AutoSaveEnabled, Mode=TwoWay}");
        var normalLayoutValues = document
            .Descendants()
            .Where(element => element.Name.LocalName is "TextBlock" or "Button" or "Expander" or "TextBox")
            .SelectMany(element => element.Attributes().Select(attribute => attribute.Value)
                .Append(element.Attribute("Content")?.Value ?? ""))
            .ToList();
        Assert.DoesNotContain(normalLayoutValues, value => value.Contains("詳細・復旧操作", StringComparison.Ordinal));
        Assert.DoesNotContain(normalLayoutValues, value => value.Contains("catalog retry", StringComparison.Ordinal));
        Assert.DoesNotContain(normalLayoutValues, value => value.Contains("ResumeSessionId", StringComparison.Ordinal));
        Assert.DoesNotContain(normalLayoutValues, value => value.Contains("MasterSourceHash", StringComparison.Ordinal));
        Assert.DoesNotContain(normalLayoutValues, value => value.Contains("CatalogIdentity", StringComparison.Ordinal));
    }

    [Fact]
    public void CollectionStatusUsesJapaneseStatusFilterAndUserFacingColumns()
    {
        var document = LoadMainWindow();
        var statusFilter = Assert.Single(
            document.Descendants().Where(element => element.Name.LocalName == "ComboBox"),
            element => element.Attribute("ItemsSource")?.Value
                == "{Binding CoverageFilterOptions}");
        Assert.Null(statusFilter.Attribute("{http://schemas.microsoft.com/winfx/2006/xaml}Name"));
        Assert.DoesNotContain(
            document.Descendants().SelectMany(element => element.Attributes()),
            attribute => attribute.Value.Contains("ReasonOptions", StringComparison.Ordinal));

        var headers = document
            .Descendants()
            .Where(element => element.Name.LocalName is "DataGridTextColumn" or "DataGridTemplateColumn")
            .Select(element => element.Attribute("Header")?.Value)
            .ToList();
        Assert.Contains("M7 result-text", headers);
        Assert.Contains("収集状況", headers);
        foreach (var detail in new[] { "登録ジャケット数　", "song ID　", "理由　" })
            Assert.Contains(document.Descendants(), element => element.Attribute("Text")?.Value == detail);
        Assert.Contains(
            document.Descendants().Where(element => element.Name.LocalName == "TextBlock"),
            element => element.Attribute("Text")?.Value == "{Binding CoverageStatusDisplay}");
        Assert.Contains(
            document.Descendants().Where(element => element.Name.LocalName == "Run"),
            element => element.Attribute("Text")?.Value == "{Binding ReasonDisplay, Mode=OneWay}");
        Assert.DoesNotContain(
            document.Descendants().SelectMany(element => element.Attributes()),
            attribute => attribute.Value.Contains("CollectionSummaryDisplay", StringComparison.Ordinal));

        var adminTab = Assert.Single(
            document.Descendants().Where(element => element.Name.LocalName == "TabItem"),
            element => element.Attribute("AutomationProperties.Name")?.Value == "Step 1  マスタ・公式更新");
        var adminButtons = adminTab.Descendants()
            .Where(element => element.Name.LocalName == "Button")
            .Select(element => element.Attribute("Content")?.Value)
            .ToList();
        Assert.Contains(adminButtons, label => label?.Contains("曲情報を更新", StringComparison.Ordinal) == true);
        Assert.Contains(adminButtons, label => label?.Contains(
            "公式ジャケット情報を更新",
            StringComparison.Ordinal) == true);
    }

    [Fact]
    public void OfficialSnapshotUiUsesFixedRootMetadataAndSafeProgressFields()
    {
        var document = LoadMainWindow();
        var values = document
            .Descendants()
            .Where(element => element.Name.LocalName is "TextBlock" or "Button" or "ProgressBar")
            .SelectMany(element => element.Attributes().Select(attribute => attribute.Value))
            .ToList();

        Assert.Contains(values, value => value.Contains(
            "OfficialSnapshotUpdatedAtDisplay", StringComparison.Ordinal));
        Assert.Contains(values, value => value.Contains(
            "OfficialSnapshotSongCountDisplay", StringComparison.Ordinal));
        Assert.Contains(values, value => value.Contains(
            "OfficialSnapshotStoredImageCountDisplay", StringComparison.Ordinal));
        Assert.Contains(values, value => value.Contains(
            "OfficialSnapshotPathDisplay", StringComparison.Ordinal));
        Assert.Contains(values, value => value.Contains(
            "OfficialSnapshotProgressDetailDisplay", StringComparison.Ordinal));
        Assert.Contains(values, value => value.Contains(
            "OfficialSnapshotProgressIsIndeterminate", StringComparison.Ordinal));
        Assert.Contains(values, value => value.Contains(
            "CanCancelOfficialSnapshot", StringComparison.Ordinal));
        Assert.DoesNotContain(values, value => value.Contains(
            "snapshot_id", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(values, value => value.Contains(
            "source_url", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(values, value => value.Contains(
            "sha256", StringComparison.OrdinalIgnoreCase));

        var buttons = document
            .Descendants()
            .Where(element => element.Name.LocalName == "Button")
            .ToList();
        Assert.Contains(buttons, button => button.Attribute("Click")?.Value
            == "UpdateOfficialSnapshot_Click");
        Assert.Contains(buttons, button => button.Attribute("Click")?.Value
            == "CancelOfficialSnapshot_Click");
        Assert.Contains(buttons, button => button.Attribute("Content")?.Value
            == "取得をキャンセル");
        var update = buttons.Single(button => button.Attribute("Click")?.Value == "UpdateOfficialSnapshot_Click");
        var fullRefresh = buttons.Single(button => button.Attribute("Click")?.Value == "FullRefreshOfficialSnapshot_Click");
        Assert.Equal("WrapPanel", update.Parent!.Name.LocalName);
        Assert.Same(update.Parent, fullRefresh.Parent);
        Assert.Equal("全件を再取得", fullRefresh.Attribute("Content")?.Value);
        Assert.Equal(update.Attribute("IsEnabled")?.Value, fullRefresh.Attribute("IsEnabled")?.Value);
        var code = File.ReadAllText(GetMainWindowCodePath());
        var start = code.IndexOf("private async void FullRefreshOfficialSnapshot_Click", StringComparison.Ordinal);
        var end = code.IndexOf("private async Task UpdateOfficialSnapshotAsync", start, StringComparison.Ordinal);
        var handler = code[start..end];
        Assert.Contains("CanStartOperation()", handler);
        Assert.Contains("MessageBox.Show(", handler);
        Assert.Contains("MessageBoxResult.No) != MessageBoxResult.Yes", handler);
        Assert.True(handler.IndexOf("MessageBox.Show(", StringComparison.Ordinal)
            < handler.IndexOf("await UpdateOfficialSnapshotAsync(fullRefresh: true)", StringComparison.Ordinal));
    }

    [Fact]
    public void WindowStartupBindsFixedDatabaseInitializationWithoutSelection()
    {
        var document = LoadMainWindow();
        var window = document.Root!;
        var code = File.ReadAllText(GetMainWindowCodePath());

        Assert.Equal("MainWindow_Loaded", window.Attribute("Loaded")?.Value);
        Assert.Contains(
            document.Descendants().Where(element => element.Name.LocalName == "TextBlock"),
            element => element.Attribute("Text")?.Value
                == "{Binding LastOperationResultDisplay, Mode=OneWay}");

        var buttons = document
            .Descendants()
            .Where(element => element.Name.LocalName == "Button")
            .Select(element => element.Attribute("Content")?.Value)
            .ToList();
        Assert.DoesNotContain("master/catalogを選択", buttons);
        Assert.Contains(buttons, label => label?.Contains("曲情報を更新", StringComparison.Ordinal) == true);
        Assert.Contains("CollectorDatabasePaths.Resolve()", code, StringComparison.Ordinal);
        Assert.Contains("ScanDdrGpAsync", code, StringComparison.Ordinal);
        Assert.Contains("captureObservationController.StartAsync(candidate)", code, StringComparison.Ordinal);
        Assert.Contains("captureObservationController.ResumeAsync(candidate)", code, StringComparison.Ordinal);
        Assert.DoesNotContain("Directory.GetCurrentDirectory()", code, StringComparison.Ordinal);
        Assert.DoesNotContain("database-paths.v1.json", code, StringComparison.Ordinal);
    }

    [Fact]
    public void InternalDetectorStateIsNotShownInThePrimaryLayout()
    {
        var xaml = File.ReadAllText(GetMainWindowPath());

        Assert.DoesNotContain("Window capture (memory only)", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Observation.DetectorState", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("DuplicatePreview", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void DetectionStatusIsVisibleWithoutInternalIdentifiers()
    {
        var document = LoadMainWindow();
        var textValues = document
            .Descendants()
            .Where(element => element.Name.LocalName is "TextBlock" or "Run")
            .Select(element => element.Attribute("Text")?.Value)
            .Where(value => value is not null)
            .Cast<string>()
            .ToList();

        Assert.Contains("{Binding Observation.DetectedTitleDisplay, Mode=OneWay}", textValues);
        Assert.Contains("{Binding Observation.DetectedArtistDisplay, Mode=OneWay}", textValues);
        Assert.Contains("{Binding Observation.CollectionJudgmentDisplay, Mode=OneWay}", textValues);
        Assert.DoesNotContain("{Binding Observation.InformationTitleLineHash}", textValues);
        Assert.DoesNotContain("{Binding Observation.InformationDiagnostic}", textValues);
        Assert.DoesNotContain(
            document.Descendants().Where(element => element.Name.LocalName == "Button"),
            element => element.Attributes().Any(attribute =>
                attribute.Value.Contains("InformationTitleLine", StringComparison.Ordinal)));
    }

    [Fact]
    public void UnreviewedScreenShowsDraftFieldsAndRoiColumns()
    {
        var document = LoadMainWindow();
        var bindings = document.Descendants()
            .SelectMany(element => element.Attributes())
            .Select(attribute => attribute.Value)
            .ToList();
        var buttons = document.Descendants()
            .Where(element => element.Name.LocalName == "Button")
            .Select(element => element.Attribute("Content")?.Value)
            .ToList();
        var tabs = document
            .Descendants()
            .Where(element => element.Name.LocalName == "TabItem")
            .Select(element => element.Attribute("AutomationProperties.Name")?.Value)
            .ToList();
        Assert.Contains("Step 3  AI 補助レビュー", tabs);
        Assert.Contains("未レビュー", tabs);
        Assert.Contains("レビュー済み", tabs);
        Assert.Contains(
            document.Descendants().Where(element => element.Name.LocalName == "TabItem"),
            element => element.Attribute("AutomationProperties.Name")?.Value == "レビュー済み"
                && element.Attribute("IsEnabled") is null);
        Assert.Contains("{Binding AiGateRows}", bindings);
        Assert.Contains("{Binding AiTriageRows}", bindings);
        Assert.Contains("{Binding CanEvaluateAiReview}", bindings);
        Assert.Contains("{Binding AiKeyNotice}", bindings);
        Assert.Contains("{Binding CanApplyAiGateRows}", bindings);
        Assert.Contains("{Binding SelectedManualReviewRow.AiCandidates}", bindings);
        Assert.Contains("AI 候補を取得", buttons);
        Assert.Contains(bindings, value => value.Contains(
            "ManualReviewUnreviewedCount", StringComparison.Ordinal));
        Assert.Contains(bindings, value => value.Contains(
            "ManualReviewConfirmedCount", StringComparison.Ordinal));
        Assert.Contains(bindings, value => value.Contains(
            "ManualReviewRejectedCount", StringComparison.Ordinal));
        Assert.Contains(bindings, value => value.Contains(
            "ManualReviewHoldCount", StringComparison.Ordinal));
        Assert.Contains(bindings, value => value.Contains(
            "{Binding Status,", StringComparison.Ordinal));
        Assert.Contains(bindings, value => value.Contains(
            "SelectedSearchResult", StringComparison.Ordinal));
        Assert.Contains(bindings, value => value.Contains(
            "{Binding Notes,", StringComparison.Ordinal));
        Assert.DoesNotContain(bindings, value => value.Contains(
            "SelectedManualReviewRow.Status", StringComparison.Ordinal));
        Assert.Contains(bindings, value => value.Contains(
            "TitleRoiImagePath", StringComparison.Ordinal));
        Assert.Contains(bindings, value => value.Contains(
            "ArtistRoiImagePath", StringComparison.Ordinal));
        Assert.Contains(bindings, value => value.Contains(
            "SongSearch", StringComparison.Ordinal));
        Assert.Contains(bindings, value => value.Contains(
            "SongChoices", StringComparison.Ordinal));
        Assert.Contains(bindings, value => value.Contains(
            "ReviewedManualReviewRows", StringComparison.Ordinal));
        Assert.Contains(bindings, value => value.Contains(
            "CanUseManualReviewActions", StringComparison.Ordinal));
        Assert.Contains(bindings, value => value.Contains(
            "CurrentStatusDisplay", StringComparison.Ordinal));
        Assert.Contains(bindings, value => value.Contains(
            "CurrentSongDisplay", StringComparison.Ordinal));
        Assert.Contains(bindings, value => value.Contains(
            "DraftStatus", StringComparison.Ordinal));
        Assert.Contains(bindings, value => value.Contains(
            "RegisteredRoute", StringComparison.Ordinal));
        Assert.Contains(bindings, value => value.Contains(
            "ProcessedAt", StringComparison.Ordinal));
        Assert.Contains("XLSX エクスポート", buttons);
        Assert.Contains("XLSX インポート", buttons);
        Assert.Contains("手動下書きを一括反映", buttons);
        Assert.Contains("選択した行を一括反映", buttons);
        Assert.True(
            buttons.IndexOf("XLSX エクスポート") < buttons.IndexOf("XLSX インポート")
                && buttons.IndexOf("XLSX インポート") < buttons.IndexOf("手動下書きを一括反映"));
        Assert.DoesNotContain("↻", buttons);
        Assert.DoesNotContain("RefreshCandidates_Click", File.ReadAllText(GetMainWindowCodePath()));
        var code = File.ReadAllText(GetMainWindowCodePath());
        Assert.Contains("ExportManualReview_Click", code, StringComparison.Ordinal);
        Assert.Contains("ImportManualReview_Click", code, StringComparison.Ordinal);
        Assert.Contains("SaveFileDialog", code, StringComparison.Ordinal);
        Assert.Contains("OpenFileDialog", code, StringComparison.Ordinal);
        Assert.Contains("OverwritePrompt = true", code, StringComparison.Ordinal);
        Assert.DoesNotContain("IsUnderDataDirectory", code, StringComparison.Ordinal);
        Assert.DoesNotContain("未保存の下書きを保存", buttons);
        Assert.Contains(document.Descendants(), element =>
            element.Attribute("AutomationProperties.Name")?.Value == "反映する曲");
        Assert.Contains("{Binding Notes, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}", bindings);
        Assert.Contains(bindings, value => value.Contains("ObservationIdShort", StringComparison.Ordinal));
        Assert.DoesNotContain("確定", buttons);
        Assert.DoesNotContain("再割当", buttons);
        Assert.Contains("却下", buttons);
        Assert.DoesNotContain("再開", buttons);
    }

    [Fact]
    public void CollectionStatusShowsRegisteredJacketDetailsAndDeleteAction()
    {
        var document = LoadMainWindow();
        var bindings = document.Descendants()
            .SelectMany(element => element.Attributes())
            .Select(attribute => attribute.Value)
            .ToList();
        var buttons = document.Descendants()
            .Where(element => element.Name.LocalName == "Button")
            .ToList();

        Assert.Contains(bindings, value => value.Contains(
            "SelectedCollectionSong", StringComparison.Ordinal));
        Assert.Contains(bindings, value => value.Contains(
            "CollectionReferenceDetails", StringComparison.Ordinal));
        Assert.Contains(bindings, value => value.Contains(
            "SelectedCollectionReference", StringComparison.Ordinal));
        Assert.Contains(bindings, value => value.Contains(
            "SourceImagePath", StringComparison.Ordinal));
        Assert.Contains(bindings, value => value.Contains(
            "ConverterParameter=jacket", StringComparison.Ordinal));
        Assert.Contains(bindings, value => value.Contains(
            "CanDeleteSelectedCollectionReference", StringComparison.Ordinal));
        var references = Assert.Single(document.Descendants(), element =>
            element.Attribute("ItemsSource")?.Value == "{Binding CollectionReferenceDetails}");
        Assert.Equal("ListBox", references.Name.LocalName);
        Assert.Equal("Disabled", references.Attribute("ScrollViewer.HorizontalScrollBarVisibility")?.Value);
        Assert.Contains(references.Descendants(), element => element.Attribute("Text")?.Value == "{Binding RegisteredAtDisplay, Mode=OneWay}");
        Assert.Contains(
            buttons,
            element => element.Attribute("Content")?.Value == "登録ジャケットを削除"
                && element.Attribute("Click")?.Value == "DeleteCollectionReference_Click");
        Assert.Contains(
            buttons,
            element => element.Attribute("Click")?.Value
                    == "PreviewCollectionReferenceImage_Click"
                && element.Attribute("ToolTip")?.Value == "クリックで拡大表示");
    }

    [Fact]
    public void ReviewEditorsAreDisclosedOnDemandAndReviewedStatusStaysTopAligned()
    {
        var document = LoadMainWindow();
        var gateEdit = Assert.Single(document.Descendants(), element =>
            element.Name.LocalName == "ToggleButton" && element.Attribute("Content")?.Value == "編集");
        Assert.Equal("{Binding IsEditing, Mode=TwoWay}", gateEdit.Attribute("IsChecked")?.Value);
        var results = Assert.Single(document.Descendants(), element =>
            element.Attribute("AutomationProperties.Name")?.Value == "検索結果から曲を選択");
        Assert.StartsWith("{Binding HasSongSearch,", results.Attribute("Visibility")!.Value);
        var details = Assert.Single(document.Descendants(), element =>
            element.Name.LocalName == "Expander" && element.Attribute("Header")?.Value == "詳細・保留 / メモ");
        Assert.Equal("{Binding AreDetailsExpanded, Mode=TwoWay}", details.Attribute("IsExpanded")?.Value);
        var reviewedStatus = Assert.Single(document.Descendants(), element =>
            element.Attribute("SelectedValue")?.Value == "{Binding DraftStatus, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}");
        Assert.Equal("Top", reviewedStatus.Attribute("VerticalAlignment")?.Value);
    }

    [Fact]
    public void EditorPresentationStateKeepsDraftAndGateSelectionIndependent()
    {
        var projection = new ProjectionJsonLoader().Load(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "fixtures", "current.json")));
        var choices = projection.Songs.ToDictionary(song => song.SongId);
        var reference = projection.ReviewReferences[0];
        var draft = new ManualReviewDraftRow(reference, null, choices);
        var gate = new AiReviewGateRow(draft, projection.Songs[0], projection.Songs, .98, .95, .90, () => { });
        gate.IsEditing = true;
        Assert.False(gate.IsSelected);
        Assert.False(draft.ShouldPersistDraft);
        Assert.False(draft.AreDetailsExpanded);
        draft.SongSearch = "  ";
        Assert.False(draft.HasSongSearch);
        draft.SongSearch = projection.Songs[0].Title;
        Assert.True(draft.HasSongSearch);
        Assert.False(draft.ShouldPersistDraft);

        var restored = new ManualReviewDraftRow(reference, new ManualReviewDraft
        {
            ObservationId = reference.CandidateEvaluation.ObservationId,
            Status = "hold",
            Notes = "確認待ち",
        }, choices);
        Assert.True(restored.AreDetailsExpanded);
        Assert.Equal("hold", restored.ToDraft().Status);
        restored.AreDetailsExpanded = false;
        Assert.True(restored.IsSaved);
        Assert.Equal("確認待ち", restored.ToDraft().Notes);
    }

    [Fact]
    public void WireframeUsesThreeColumnRailAndSeparateUpdateCards()
    {
        var root = LoadMainWindow().Root!;
        var windowTabs = root.Elements().Single(element => element.Name.LocalName == "TabControl")
            .Elements().Where(element => element.Name.LocalName == "TabItem").ToArray();
        Assert.Equal(6, windowTabs.Length);
        foreach (var tab in windowTabs)
        {
            var header = tab.Elements().Single(element => element.Name.LocalName == "TabItem.Header");
            Assert.Equal(3, header.Descendants().Count(element => element.Name.LocalName == "ColumnDefinition"));
        }
        var updateButtons = windowTabs[0].Descendants()
            .Where(element => element.Attribute("Click")?.Value is "UpdateMaster_Click" or "UpdateOfficialSnapshot_Click")
            .ToArray();
        Assert.Equal(2, updateButtons.Length);
        Assert.All(updateButtons, button => Assert.Equal("{StaticResource PrimaryButton}", button.Attribute("Style")?.Value));
        Assert.NotEqual(
            updateButtons[0].Ancestors().First(element => element.Name.LocalName == "Border"),
            updateButtons[1].Ancestors().First(element => element.Name.LocalName == "Border"));
        Assert.Contains(windowTabs[0].Descendants(), element => element.Attribute("Click")?.Value == "OpenCollection_Click");
        var verify = Assert.Single(windowTabs[4].Descendants(), element => element.Name.LocalName == "Button");
        Assert.Equal("VerifyRelease_Click", verify.Attribute("Click")?.Value);
        Assert.Equal("{StaticResource PrimaryButton}", verify.Attribute("Style")?.Value);
        Assert.Equal("{Binding CanVerifyRelease}", verify.Attribute("IsEnabled")?.Value);
        var step4 = windowTabs[3].Descendants().ToArray();
        Assert.Contains(step4, element => element.Attribute("Text")?.Value == "{Binding NearRailDisplay}");
        Assert.Contains(step4, element => element.Attribute("Text")?.Value == "VS");
        Assert.Contains(step4, element => element.Attribute("Source")?.Value == "{Binding ResultPreview.Title}");
        Assert.Contains(step4, element => element.Attribute("Source")?.Value == "{Binding ResultPreview.Artist}");
    }

    [Fact]
    public void ReleasePrerequisiteLinksOpenTheirWorkflowTabs()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var window = new MainWindow();
                var tabs = (TabControl)window.FindName("WorkflowTabs");
                for (var destination = 1; destination <= 3; destination++)
                {
                    tabs.SelectedIndex = 4;
                    tabs.Measure(new Size(1024, 860));
                    tabs.Arrange(new Rect(0, 0, 1024, 860));
                    tabs.UpdateLayout();
                    var link = Assert.Single(TextBlocks(tabs).SelectMany(block => block.Inlines.OfType<Hyperlink>()),
                        item => item.DataContext is ReleaseMetric metric && metric.TabIndex == destination);
                    link.RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent, link));
                    Assert.Equal(destination, tabs.SelectedIndex);
                }
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "Release navigation test did not finish.");
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private static IEnumerable<TextBlock> TextBlocks(DependencyObject node)
    {
        if (node is TextBlock block)
        {
            yield return block;
        }
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++)
        {
            foreach (var child in TextBlocks(VisualTreeHelper.GetChild(node, index)))
            {
                yield return child;
            }
        }
    }

    [Fact]
    public void WireframeKeepsObservationAndManualEditorInSeparateColumns()
    {
        var document = LoadMainWindow();
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var columns = document.Descendants().Single(element => element.Attribute(xaml + "Name")?.Value == "TriageColumns");
        var observation = columns.Elements().Single(element => element.Attribute(xaml + "Name")?.Value == "TriageObservation");
        var editor = columns.Elements().Single(element => element.Attribute(xaml + "Name")?.Value == "TriageEditor");
        Assert.Equal("2", editor.Attribute("Grid.Column")?.Value);
        Assert.Contains(observation.Descendants(), element => element.Attribute("ItemsSource")?.Value == "{Binding AiTriageRows}");
        Assert.Contains(observation.Descendants(), element => element.Attribute("Text")?.Value == "アーティスト ROI");
        Assert.Contains(editor.Descendants(), element => element.Attribute("Click")?.Value == "ChooseAiCandidate_Click");
        Assert.Contains(editor.Descendants(), element => element.Attribute("Click")?.Value == "ApplyDrafts_Click");
    }

    [Fact]
    public void StudioThemeUsesDistinctWireframeAccentAndPrimaryAndTemplatesTheCheckbox()
    {
        var theme = XDocument.Load(Path.Combine(Path.GetDirectoryName(GetMainWindowPath())!, "StudioTheme.xaml"));
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        string? Brush(string key) =>
            theme.Root!.Elements().Single(element => element.Attribute(xaml + "Key")?.Value == key).Attribute("Color")?.Value;
        Assert.Equal("#93DDFF", Brush("StudioAccent"));
        Assert.Equal("#B0A8FF", Brush("StudioPrimary"));
        Assert.Equal("#171333", Brush("StudioOnPrimary"));
        var checkbox = theme.Root!.Elements().Single(element => element.Attribute("TargetType")?.Value == "CheckBox");
        Assert.Contains(checkbox.Descendants(), element => element.Name.LocalName == "ControlTemplate");
        Assert.Contains(checkbox.Descendants(), element =>
            element.Attribute("Property")?.Value == "Background"
            && element.Attribute("Value")?.Value == "{StaticResource StudioPrimary}");
    }

    private static XDocument LoadMainWindow() => XDocument.Load(GetMainWindowPath());

    private static string GetMainWindowPath()
    {
        var testSourcePath = GetTestSourcePath();
        return Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(testSourcePath)!,
            "..",
            "..",
            "src",
            "JacketCatalogCollector",
            "MainWindow.xaml"));
    }

    private static string GetMainWindowCodePath() => Path.Combine(
        Path.GetDirectoryName(GetMainWindowPath())!,
        "MainWindow.xaml.cs");

    private static string GetTestSourcePath([CallerFilePath] string path = "") => path;
}
