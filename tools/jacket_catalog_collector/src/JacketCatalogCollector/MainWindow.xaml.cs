using System.Windows;
using System.ComponentModel;
using System.IO;
using Microsoft.Win32;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Documents;

namespace JacketCatalogCollector;

public partial class MainWindow : Window
{
    private readonly MainViewModel viewModel;
    private readonly CaptureObservationController captureObservationController;
    private readonly ITitleArtistEvaluationService titleArtistEvaluationService;
    private readonly ProjectionService candidateProjectionService;
    private readonly string repositoryRoot;
    private readonly string evidenceRoot;
    private CancellationTokenSource? operationCancellation;
    private bool captureShutdownComplete;
    private bool startupInitializationStarted;

    public MainWindow()
    {
        InitializeComponent();
        var databasePaths = CollectorDatabasePaths.Resolve();
        repositoryRoot = databasePaths.RepositoryRoot;
        var runner = new ProcessRunner();
        var windowEnumerator = new NativeWindowEnumerator();
        var dispatcher = new WpfCaptureDispatcher(Dispatcher);
        var captureCoordinator = new WindowCaptureCoordinator(
            windowEnumerator,
            new WindowsGraphicsCaptureSessionFactory(),
            dispatcher);
        var windowCapture = new WindowCaptureViewModel(windowEnumerator, captureCoordinator);
        evidenceRoot = Path.Combine(repositoryRoot, "data", "jacket_catalog_collector");
        var observationSession = new JacketObservationSession(
            new JacketObservationDetector(),
            new AtomicObservationCheckpointStore(evidenceRoot),
            new AtomicObservationArtifactPublisher(evidenceRoot),
            new PythonCatalogObservationAdapter(runner, repositoryRoot));
        candidateProjectionService = new ProjectionService(
            runner,
            new ProjectionJsonLoader(),
            repositoryRoot,
            artifactRoot: evidenceRoot);
        viewModel = new MainViewModel(
            new MasterUpdateService(runner, new AtomicMasterPublisher(), repositoryRoot),
            candidateProjectionService,
            new ReviewWorkflowService(runner, repositoryRoot),
            windowCapture,
            new JacketObservationViewModel(
                windowCapture,
                observationSession,
                dispatcher,
                new InformationTitleLineDetector(),
                new PythonCollectionAutoConfirmationService(
                    runner,
                    repositoryRoot,
                    evidenceRoot,
                    databasePaths.MasterPath,
                    databasePaths.CatalogPath,
                    snapshotRootPath: databasePaths.DdrWorldSnapshotRootPath)),
            databasePaths: databasePaths,
            catalogInitializationService: new CatalogInitializationService(
                runner,
                databasePaths.RepositoryRoot,
                databasePaths.CatalogPath,
                databasePaths.MasterPath),
            manualReviewDraftStore: new JsonManualReviewDraftStore(
                Path.Combine(evidenceRoot, "manual-review-drafts.v1.json")),
            manualReviewXlsxImportService: candidateProjectionService,
            manualReviewXlsxExportService: candidateProjectionService,
            referenceDeletionService: new ReferenceDeletionService(
                runner,
                repositoryRoot),
            officialJacketSnapshotService: new PythonOfficialJacketSnapshotService(
                runner,
                repositoryRoot,
                databasePaths.DdrWorldSnapshotRootPath),
            aiReviewSuggestions: new AiReviewSuggestions(evidenceRoot, repositoryRoot, runner),
            resultTextService: new PythonResultTextService(runner, databasePaths),
            releaseVerificationService: new ReleaseVerificationService(runner, databasePaths));
        resultWindowCapture = new ResultTextWindowCapture(
            resultWindowEnumerator, new WindowsGraphicsCaptureSessionFactory(), dispatcher);
        resultWindowTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(200),
        };
        resultWindowTimer.Tick += CheckResultWindow;
        captureObservationController = new CaptureObservationController(
            viewModel.StartObservationSessionAsync,
            viewModel.ResumeObservationSessionAsync,
            viewModel.StopObservationSessionAsync,
            windowCapture.StartAsync,
            windowCapture.StopAsync,
            () => windowCapture.Lifecycle.State,
            viewModel.FinalizeObservationSessionAsync);
        titleArtistEvaluationService = new TitleArtistEvaluationService(runner, repositoryRoot);
        DataContext = viewModel;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (startupInitializationStarted || !CanStartOperation())
        {
            return;
        }
        startupInitializationStarted = true;
        try
        {
            operationCancellation = new CancellationTokenSource();
            await viewModel.InitializeDatabasesAsync(operationCancellation.Token);
        }
        catch (OperationCanceledException)
        {
            // The ViewModel exposes the actionable diagnostic in the status panel.
        }
        finally
        {
            operationCancellation?.Dispose();
            operationCancellation = null;
        }
    }

    private async void StartCapture_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartOperation() || !viewModel.CanStartSelectedCollection
            || viewModel.WindowCapture?.SelectedCandidate is not { } candidate)
        {
            return;
        }
        viewModel.SetCollectionStarting(true);
        try
        {
            await captureObservationController.StartAsync(candidate);
        }
        catch (OperationCanceledException)
        {
            // Window closing cancels detection/start without showing a late dialog.
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "capture開始失敗");
        }
        finally
        {
            viewModel.SetCollectionStarting(false);
        }
    }

    private async void ScanCapture_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.WindowCapture is { } capture)
        {
            await RunOperationAsync(async token =>
            {
                viewModel.BeginDiagnostics("DDR GP のウィンドウを検索中");
                try
                {
                    await capture.ScanDdrGpAsync(token);
                    viewModel.EndDiagnostics("ウィンドウ検索完了", capture.CandidateStatus);
                }
                catch (Exception exception)
                {
                    viewModel.EndDiagnostics("ウィンドウ検索中断", exception.Message);
                }
            });
        }
    }

    private async void StopCapture_Click(object sender, RoutedEventArgs e)
    {
        if (!viewModel.CanStopCollection)
        {
            return;
        }
        viewModel.SetCollectionStopping(true);
        try
        {
            await captureObservationController.StopAsync();
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "capture停止失敗");
        }
        finally
        {
            viewModel.SetCollectionStopping(false);
        }
    }

    private async void ResumeCapture_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartOperation() || !viewModel.CanStartSelectedCollection
            || viewModel.WindowCapture?.SelectedCandidate is not { } candidate)
        {
            return;
        }
        viewModel.SetCollectionStarting(true);
        try
        {
            if (!await captureObservationController.ResumeAsync(candidate))
            {
                return;
            }
        }
        catch (OperationCanceledException)
        {
            // Window closing cancels detection/resume without showing a late dialog.
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "session再開失敗");
        }
        finally
        {
            viewModel.SetCollectionStarting(false);
        }
    }

    private async void AdoptObservation_Click(object sender, RoutedEventArgs e)
    {
        if (!viewModel.CanSaveCapturedObservation || viewModel.Observation is null)
        {
            return;
        }
        try
        {
            await viewModel.Observation.AdoptAsync();
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "観測採用失敗");
        }
    }

    private async void RetryCatalog_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartOperation() || viewModel.Observation is null)
        {
            return;
        }
        try
        {
            await viewModel.RetryCatalogSessionAsync();
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "catalog retry失敗");
        }
    }

    private async void EvaluateTitleArtist_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartOperation())
        {
            return;
        }
        if (viewModel.CurrentMasterPath is null || viewModel.CurrentCatalogPath is null)
        {
            MessageBox.Show(this, "masterとcatalogを先にread-only読込してください。");
            return;
        }
        var dialog = new OpenFileDialog
        {
            Title = "local title/artist evaluation datasetを選択",
            Filter = "JSON (*.json)|*.json",
            InitialDirectory = Path.Combine(repositoryRoot, "data"),
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        var output = Path.Combine(evidenceRoot, "title-artist-evaluation");
        viewModel.BeginDiagnostics("title/artist 評価中");
        try
        {
            operationCancellation = new CancellationTokenSource();
            var receipt = await titleArtistEvaluationService.RunAsync(
                dialog.FileName,
                evidenceRoot,
                viewModel.CurrentMasterPath,
                viewModel.CurrentCatalogPath,
                output,
                operationCancellation.Token);
            var methods = string.Join(
                "\n",
                receipt.Methods.Select(method =>
                    $"{method.MethodVersion}: {method.AdoptionStatus}, "
                    + $"evaluated={method.EvaluatedCount}, "
                    + $"known false={method.KnownFalseAutoConfirmCount}, "
                    + $"reasons={string.Join('/', method.AdoptionFailureReasons)}"));
            MessageBox.Show(
                this,
                $"report: {receipt.ReportDirectory}\n"
                + $"adopted: {string.Join(", ", receipt.AdoptedMethods.DefaultIfEmpty("none"))}\n\n"
                + methods,
                "title/artist評価完了");
        }
        catch (OperationCanceledException)
        {
            MessageBox.Show(this, "title/artist評価を取り消しました。", "title/artist評価取消");
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "title/artist評価失敗");
        }
        finally
        {
            operationCancellation?.Dispose();
            operationCancellation = null;
            viewModel.EndDiagnostics("title/artist 評価終了", "");
        }
    }

    private async void ExportManualReview_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartOperation() || !viewModel.CanUseManualReviewActions)
        {
            return;
        }
        if (viewModel.CurrentMasterPath is null || viewModel.CurrentCatalogPath is null)
        {
            MessageBox.Show(this, "masterとcatalogを先にread-only読込してください。");
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "manual review XLSXを保存",
            Filter = "Excel Workbook (*.xlsx)|*.xlsx",
            DefaultExt = ".xlsx",
            AddExtension = true,
            OverwritePrompt = true,
            InitialDirectory = Directory.Exists(evidenceRoot)
                ? evidenceRoot
                : Path.Combine(repositoryRoot, "data"),
            FileName = "manual-review-export.xlsx",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var output = Path.GetFullPath(dialog.FileName);

        try
        {
            operationCancellation = new CancellationTokenSource();
            await viewModel.ExportManualReviewXlsxAsync(
                output,
                operationCancellation.Token);
            MessageBox.Show(this, output, "XLSX export完了");
        }
        catch (OperationCanceledException)
        {
            MessageBox.Show(this, "manual review XLSX exportを取り消しました。", "XLSX export取消");
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "XLSX export失敗");
        }
        finally
        {
            operationCancellation?.Dispose();
            operationCancellation = null;
        }
    }

    private async void ImportManualReview_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartOperation())
        {
            return;
        }
        if (viewModel.CurrentMasterPath is null || viewModel.CurrentCatalogPath is null)
        {
            MessageBox.Show(this, "masterとcatalogを先にread-only読込してください。");
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "編集済みmanual review XLSXを選択",
            Filter = "Excel Workbook (*.xlsx)|*.xlsx",
            CheckFileExists = true,
            Multiselect = false,
            InitialDirectory = Directory.Exists(evidenceRoot)
                ? evidenceRoot
                : Path.Combine(repositoryRoot, "data"),
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            operationCancellation = new CancellationTokenSource();
            await viewModel.ImportManualReviewXlsxAsync(
                Path.GetFullPath(dialog.FileName),
                operationCancellation.Token);
            MessageBox.Show(this, viewModel.StatusMessage, "XLSX import完了");
        }
        catch (OperationCanceledException)
        {
            MessageBox.Show(this, "manual review XLSX importを取り消しました。", "XLSX import取消");
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "XLSX import失敗");
        }
        finally
        {
            operationCancellation?.Dispose();
            operationCancellation = null;
        }
    }

    private async void DeleteCollectionReference_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartOperation() || !viewModel.CanDeleteSelectedCollectionReference)
        {
            return;
        }
        var reference = viewModel.SelectedCollectionReference;
        if (reference is null)
        {
            return;
        }
        var answer = MessageBox.Show(
            this,
            $"{viewModel.SelectedCollectionSongDisplay}\n{viewModel.SelectedCollectionReferenceDisplay}\n\n"
            + "この登録ジャケットをcatalogから削除しますか？\n元画像と観測artifactは保持します。",
            "登録ジャケット削除確認",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }
        try
        {
            operationCancellation = new CancellationTokenSource();
            await viewModel.DeleteSelectedCollectionReferenceAsync(
                operationCancellation.Token);
        }
        catch (OperationCanceledException)
        {
            // The ViewModel exposes whether the catalog mutation committed.
        }
        catch (Exception)
        {
            // The ViewModel exposes the actionable diagnostic in the status panel.
        }
        finally
        {
            operationCancellation?.Dispose();
            operationCancellation = null;
        }
    }

    private void PreviewCollectionReferenceImage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ReviewReference reference }
            || string.IsNullOrWhiteSpace(reference.SourceImagePath))
        {
            MessageBox.Show(this, "登録画像が見つかりません。", "登録画像表示");
            return;
        }

        var path = Path.GetFullPath(reference.SourceImagePath);
        if (!File.Exists(path))
        {
            MessageBox.Show(this, $"登録画像が見つかりません: {path}", "登録画像表示");
            return;
        }

        try
        {
            var source = new BitmapImage();
            source.BeginInit();
            source.CacheOption = BitmapCacheOption.OnLoad;
            source.UriSource = new Uri(path, UriKind.Absolute);
            source.EndInit();
            source.Freeze();

            var viewer = new Image
            {
                Source = source,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var previewWindow = new Window
            {
                Owner = this,
                Title = $"登録ジャケット画像 - {reference.ReferenceId}",
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Width = Math.Min(Math.Max(source.PixelWidth + 48, 480), 1400),
                Height = Math.Min(Math.Max(source.PixelHeight + 72, 360), 900),
                MinWidth = 480,
                MinHeight = 360,
                Background = Brushes.Black,
                Content = new ScrollViewer
                {
                    Padding = new Thickness(12),
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Content = viewer,
                },
            };
            previewWindow.ShowDialog();
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or InvalidOperationException
                or NotSupportedException)
        {
            MessageBox.Show(this, $"登録画像を開けません: {exception.Message}", "登録画像表示");
        }
    }

    private void OpenCollection_Click(object sender, RoutedEventArgs e) =>
        WorkflowTabs.SelectedItem = CollectionTab;

    private async void GenerateCandidateReport_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartOperation())
        {
            return;
        }
        if (viewModel.CurrentMasterPath is null || viewModel.CurrentCatalogPath is null)
        {
            MessageBox.Show(this, "masterとcatalogを先にread-only読込してください。");
            return;
        }
        var output = Path.Combine(evidenceRoot, "unresolved-candidate-evaluation");
        viewModel.BeginDiagnostics("候補レポート生成中");
        try
        {
            operationCancellation = new CancellationTokenSource();
            await candidateProjectionService.GenerateReportAsync(
                viewModel.CurrentMasterPath,
                viewModel.CurrentCatalogPath,
                output,
                operationCancellation.Token);
            MessageBox.Show(this, $"candidate report: {output}", "candidate report完了");
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "candidate report失敗");
        }
        finally
        {
            operationCancellation?.Dispose();
            operationCancellation = null;
            viewModel.EndDiagnostics("候補レポート生成終了", "");
        }
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (!captureShutdownComplete)
        {
            e.Cancel = true;
            resultWindowTimer.Stop();
            operationCancellation?.Cancel();
            try
            {
                if (resultOperation is not null)
                    await resultOperation;
                viewModel.ClearResultInput();
                await captureObservationController.AbortAsync();
            }
            catch (Exception exception)
            {
                MessageBox.Show(this, exception.Message, "collector終了時の安全停止失敗");
            }
            finally
            {
                captureShutdownComplete = true;
                Close();
            }
            return;
        }
        base.OnClosing(e);
    }

    private async void UpdateMaster_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartOperation() || !viewModel.CanUpdateMaster)
        {
            return;
        }
        try
        {
            operationCancellation = new CancellationTokenSource();
            await viewModel.UpdateMasterAsync(operationCancellation.Token);
        }
        catch (Exception)
        {
            // The ViewModel exposes the actionable diagnostic in the status panel.
        }
        finally
        {
            operationCancellation?.Dispose();
            operationCancellation = null;
        }
    }

    private void CancelUnregisteredReview_Click(object sender, RoutedEventArgs e) => viewModel.CancelUnregisteredReview();

    private async void RegisterUnregistered_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartOperation() || !viewModel.CanRegisterUnregisteredSongs) return;
        try
        {
            operationCancellation = new CancellationTokenSource();
            await viewModel.RegisterUnregisteredSongsAsync(operationCancellation.Token);
        }
        catch (Exception) { /* The ViewModel exposes the diagnostic. */ }
        finally { operationCancellation?.Dispose(); operationCancellation = null; }
    }

    private async void UpdateOfficialSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartOperation() || !viewModel.CanUpdateOfficialSnapshot)
        {
            return;
        }
        await UpdateOfficialSnapshotAsync(fullRefresh: false);
    }

    private async void FullRefreshOfficialSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartOperation() || !viewModel.CanUpdateOfficialSnapshot)
        {
            return;
        }
        if (MessageBox.Show(
                this,
                "公式サイトからすべてのジャケット画像を再取得します。\n画像数に応じて時間がかかります。全件を再取得しますか？",
                "公式ジャケット情報の全件再取得",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }
        await UpdateOfficialSnapshotAsync(fullRefresh: true);
    }

    private async Task UpdateOfficialSnapshotAsync(bool fullRefresh)
    {
        if (!CanStartOperation() || !viewModel.CanUpdateOfficialSnapshot)
        {
            return;
        }
        try
        {
            operationCancellation = new CancellationTokenSource();
            await viewModel.UpdateOfficialSnapshotAsync(operationCancellation.Token, fullRefresh);
        }
        catch (Exception)
        {
            // The ViewModel exposes the actionable diagnostic in the status panel.
        }
        finally
        {
            operationCancellation?.Dispose();
            operationCancellation = null;
        }
    }

    private void CancelOfficialSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.CanCancelOfficialSnapshot)
        {
            operationCancellation?.Cancel();
        }
    }

    private void CancelOperation_Click(object sender, RoutedEventArgs e) =>
        operationCancellation?.Cancel();

    private async void ReviewAction_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartOperation() || sender is not FrameworkElement { Tag: string action })
        {
            return;
        }
        var reference = viewModel.SelectedReference;
        if (reference is null)
        {
            MessageBox.Show(this, "review対象referenceを選択してください。");
            return;
        }
        var songText = viewModel.SelectedSong is null
            ? "song変更なし"
            : $"song={viewModel.SelectedSong.Title} ({viewModel.SelectedSong.SongId})";
        if (MessageBox.Show(
            this,
            $"{action} / reference={reference.ReferenceId} / revision={reference.Revision} / {songText}",
            "manual review確認",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning) != MessageBoxResult.OK)
        {
            return;
        }
        await RunOperationAsync(token => viewModel.ApplyReviewAsync(action, token));
    }

    private async void ApplyDrafts_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartOperation())
        {
            return;
        }
        await RunOperationAsync(token => viewModel.ApplyDraftsAsync(token));
    }

    private async void EvaluateAiReview_Click(object sender, RoutedEventArgs e) =>
        await RunOperationAsync(viewModel.EvaluateAiReviewAsync);

    private async void ApplyAiGate_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartOperation() || !viewModel.CanUseManualReviewActions)
        {
            return;
        }
        var selected = viewModel.AiGateRows.Where(row => row.IsSelected && row.Song is not null).ToArray();
        if (selected.Length == 0)
        {
            return;
        }
        var list = new TextBox
        {
            Text = string.Join("\n", selected.Select(row =>
                $"{row.Draft.ObservationId}  →  {row.Song.Title} / {row.Song.Artist} ({row.Song.SongId})")),
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var panel = new DockPanel { Margin = new Thickness(16) };
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        DockPanel.SetDock(actions, Dock.Bottom);
        panel.Children.Add(actions);
        panel.Children.Add(list);
        var dialog = new Window
        {
            Owner = this,
            Title = $"確認 · レーン A の {selected.Length} 件を反映",
            Width = 660,
            Height = 400,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = panel,
            ShowInTaskbar = false,
        };
        var cancel = new Button { Content = "キャンセル", IsCancel = true };
        var confirm = new Button { Content = "一括反映" };
        confirm.Click += (_, _) => dialog.DialogResult = true;
        actions.Children.Add(cancel);
        actions.Children.Add(confirm);
        dialog.Loaded += (_, _) => cancel.Focus();
        var focused = System.Windows.Input.Keyboard.FocusedElement;
        if (dialog.ShowDialog() == true)
        {
            await RunOperationAsync(token => viewModel.ApplyAiGateRowsAsync(selected, token));
        }
        if (focused is not null)
        {
            System.Windows.Input.Keyboard.Focus(focused);
        }
    }

    private void ChooseAiCandidate_Click(object sender, RoutedEventArgs e)
    {
        if (CanStartOperation()
            && sender is FrameworkElement { DataContext: AiReviewCandidate candidate }
            && viewModel.SelectedManualReviewRow is { } draft && draft.AiCandidates.Contains(candidate))
        {
            draft.TruthSongId = candidate.Song.SongId;
        }
    }

    private void DraftReject_Click(object sender, RoutedEventArgs e)
    {
        if (CanStartOperation() && viewModel.SelectedManualReviewRow is { } draft)
        {
            draft.Status = "rejected";
        }
    }

    private async void ReloadProjection_Click(object sender, RoutedEventArgs e)
    {
        if (!viewModel.CanReloadAfterWrite && WorkflowTabs.SelectedItem != ReleaseVerificationTab)
        {
            return;
        }
        await RunOperationAsync(viewModel.LoadProjectionAsync, allowStale: true);
    }

    private async void VerifyRelease_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.CanVerifyRelease)
        {
            await RunOperationAsync(viewModel.VerifyReleaseAsync);
        }
    }

    private void ReleasePrerequisite_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Hyperlink { DataContext: ReleaseMetric { TabIndex: >= 1 and <= 3 } metric })
        {
            WorkflowTabs.SelectedIndex = metric.TabIndex;
        }
    }

    private async Task RunOperationAsync(Func<CancellationToken, Task> operation, bool allowStale = false)
    {
        if (allowStale
            ? !viewModel.CanStartExclusiveOperation || operationCancellation is not null
            : !CanStartOperation())
        {
            return;
        }
        try
        {
            operationCancellation = new CancellationTokenSource();
            await operation(operationCancellation.Token);
        }
        catch (Exception)
        {
            // The ViewModel exposes the actionable diagnostic in the status panel.
        }
        finally
        {
            operationCancellation?.Dispose();
            operationCancellation = null;
        }
    }

    internal static bool CanStartOperation(bool isBusy, bool operationActive) =>
        !isBusy && !operationActive;

    private bool CanStartOperation() =>
        CanStartOperation(!viewModel.CanChangeCollectorData, operationCancellation is not null);
}
