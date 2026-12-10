using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;

namespace JacketCatalogCollector;

public enum CollectorOperationState
{
    Ready,
    LoadingDatabases,
    InitializingCatalog,
    UpdatingMaster,
    UpdatingOfficialSnapshot,
    Collecting,
    FinalizingCollection,
    RetryingCatalog,
    ReloadingProjection,
    AcquiringResult,
    RegisteringResultText,
    NoMaster,
    Failed,
}

public sealed record CoverageStatusOption(string Value, string Display);

public static class CollectionDisplayLabels
{
    public static string Status(string value) => value switch
    {
        "all" => "すべて",
        "referenced" => "収集済み",
        "needs_review" => "レビュー待ち",
        "uncollected" => "未収集",
        "unresolved" => "曲未特定",
        "auto_confirmed" => "自動確定",
        "manual_confirmed" => "手動確定",
        "rejected" => "却下",
        "orphan" or "orphaned" => "曲情報に存在しないデータ",
        _ => $"不明: {value}",
    };

    public static string Reason(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "-";
        }

        if (value.StartsWith("observation_", StringComparison.Ordinal)
            || value == "title_match_artist_mismatch")
        {
            return "取得画面またはartifact不一致";
        }
        if (value is "missing_title_or_artist"
            or "identity_not_found"
            or "ambiguous_canonical_title_artist"
            or "ambiguous_alias_title_artist")
        {
            return "曲名を特定できない";
        }
        if (value.Contains("duplicate", StringComparison.OrdinalIgnoreCase)
            || value.Contains("already", StringComparison.OrdinalIgnoreCase)
            || value.Contains("catalog_existing", StringComparison.OrdinalIgnoreCase))
        {
            return "重複または既登録";
        }
        if (value is "feature_extraction_failed" or "persisted_feature_invalid"
            || value.Contains("image", StringComparison.OrdinalIgnoreCase)
            || value.Contains("artifact", StringComparison.OrdinalIgnoreCase))
        {
            return "画像・artifact欠損";
        }
        if (value.Contains("drift", StringComparison.OrdinalIgnoreCase)
            || value.Contains("stale", StringComparison.OrdinalIgnoreCase)
            || value.Contains("changed", StringComparison.OrdinalIgnoreCase)
            || value.Contains("version", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("master_", StringComparison.Ordinal)
            || value == "song_not_grand_prix_available"
            || value == "master_song_missing")
        {
            return "曲情報、ジャケット情報、checkpointの更新差異";
        }

        return $"不明: {value}";
    }
}

public sealed partial class MainViewModel : INotifyPropertyChanged
{
    private readonly IMasterUpdateService masterUpdateService;
    private readonly IProjectionService projectionService;
    private readonly IReviewWorkflowService? reviewWorkflowService;
    private readonly CollectorDatabasePaths fixedDatabasePaths;
    private readonly ICatalogInitializationService catalogInitializer;
    private readonly IManualReviewDraftStore? manualReviewDraftStore;
    private readonly IManualReviewXlsxImportService? manualReviewXlsxImportService;
    private readonly IManualReviewXlsxExportService? manualReviewXlsxExportService;
    private readonly IReferenceDeletionService? referenceDeletionService;
    private readonly IOfficialJacketSnapshotService officialJacketSnapshotService;
    private ReviewProjection? projection;
    private MasterSummary? masterSummary;
    private readonly Dictionary<string, ManualReviewDraft> manualReviewDrafts =
        new(StringComparer.Ordinal);
    private string selectedCoverageStatus = "all";
    private string selectedReason = "all";
    private string statusTitle = "準備完了";
    private string statusMessage = "固定pathの曲情報DBとジャケット情報DBを確認します。";
    private bool isBusy;
    private CollectorOperationState operationState = CollectorOperationState.Ready;
    private string lastOperationResult = "まだ処理結果がありません。";
    private string officialSnapshotLastResult = "公式ジャケット情報は未確認です。";
    private string collectionEndResult = "—";
    private int? collectionTargetCount;
    private OfficialJacketSnapshotMetadata? officialSnapshotMetadata;
    private OfficialJacketSnapshotProgress? officialSnapshotProgress;
    private OfficialSnapshotOperationOutcome officialSnapshotOutcome =
        OfficialSnapshotOperationOutcome.NotRun;
    private ReviewReference? selectedReference;
    private ProjectionSong? selectedSong;
    private ProjectionSong? selectedCollectionSong;
    private ReviewReference? selectedCollectionReference;
    private string songSearch = "";
    private string librarySearch = "";
    private int? addedGpSongs;
    private string reviewReason = "";
    private string reviewNote = "";
    private string selectedCandidateClassification = "all";
    private ManualReviewDraftRow? selectedManualReviewRow;
    private ReviewedManualReviewRow? selectedReviewedManualReviewRow;

    public MainViewModel(
        IMasterUpdateService masterUpdateService,
        IProjectionService projectionService,
        IReviewWorkflowService? reviewWorkflowService = null,
        WindowCaptureViewModel? windowCapture = null,
        JacketObservationViewModel? observation = null,
        CollectorDatabasePaths? databasePaths = null,
        ICatalogInitializationService? catalogInitializationService = null,
        IManualReviewDraftStore? manualReviewDraftStore = null,
        IManualReviewXlsxImportService? manualReviewXlsxImportService = null,
        IOfficialJacketSnapshotService? officialJacketSnapshotService = null,
        IManualReviewXlsxExportService? manualReviewXlsxExportService = null,
        IReferenceDeletionService? referenceDeletionService = null,
        AiReviewSuggestions? aiReviewSuggestions = null,
        IResultTextService? resultTextService = null,
        ReleaseVerificationService? releaseVerificationService = null)
    {
        this.masterUpdateService = masterUpdateService;
        this.projectionService = projectionService;
        this.reviewWorkflowService = reviewWorkflowService;
        this.manualReviewDraftStore = manualReviewDraftStore;
        this.manualReviewXlsxImportService = manualReviewXlsxImportService;
        this.manualReviewXlsxExportService = manualReviewXlsxExportService;
        this.referenceDeletionService = referenceDeletionService;
        this.aiReviewSuggestions = aiReviewSuggestions;
        this.resultTextService = resultTextService;
        fixedDatabasePaths = databasePaths ?? CollectorDatabasePaths.Resolve();
        this.releaseVerificationService = releaseVerificationService
            ?? new ReleaseVerificationService(new ProcessRunner(), fixedDatabasePaths);
        ReleaseStages = new(releaseStages);
        this.officialJacketSnapshotService = officialJacketSnapshotService
            ?? new PythonOfficialJacketSnapshotService(
                new ProcessRunner(),
                fixedDatabasePaths.RepositoryRoot,
                fixedDatabasePaths.DdrWorldSnapshotRootPath);
        catalogInitializer = catalogInitializationService ?? CreateCatalogInitializer(databasePaths);
        WindowCapture = windowCapture;
        Observation = observation;
        if (WindowCapture is not null)
        {
            WindowCapture.PropertyChanged += ChildViewModel_PropertyChanged;
        }
        if (Observation is not null)
        {
            Observation.PropertyChanged += ChildViewModel_PropertyChanged;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<ProjectionSong> Songs { get; } = [];
    public WindowCaptureViewModel? WindowCapture { get; }
    public JacketObservationViewModel? Observation { get; }
    public ObservableCollection<ReviewReference> ReviewReferences { get; } = [];
    public ObservableCollection<ReviewReference> CollectionReferenceDetails { get; } = [];
    public ObservableCollection<ManualReviewDraftRow> ManualReviewRows { get; } = [];
    public ObservableCollection<ReviewedManualReviewRow> ReviewedManualReviewRows { get; } = [];
    public ObservableCollection<string> CoverageStatusOptions { get; } =
        ["all", "referenced", "needs_review", "uncollected", "unresolved", "orphaned"];
    public ObservableCollection<CoverageStatusOption> CoverageFilterOptions { get; } =
    [
        new("all", "すべての収集状況"),
        new("referenced", "収集済み"),
        new("needs_review", "レビュー待ち"),
        new("uncollected", "未収集"),
        new("unresolved", "曲未特定"),
        new("orphaned", "曲情報に存在しないデータ"),
    ];
    public ObservableCollection<string> ReasonOptions { get; } = ["all"];
    public ObservableCollection<ProjectionSong> SongChoices { get; } = [];
    public ObservableCollection<string> CandidateClassificationOptions { get; } = ["all"];
    public string? CurrentMasterPath => projection is null ? null : fixedDatabasePaths.MasterPath;
    public string? CurrentCatalogPath => projection is null ? null : fixedDatabasePaths.CatalogPath;
    public int ManualReviewUnreviewedCount => CountManualReviewRows("unreviewed");
    public int ManualReviewConfirmedCount => CountManualReviewRows("confirmed");
    public int ManualReviewRejectedCount => CountManualReviewRows("rejected");
    public int ManualReviewHoldCount => CountManualReviewRows("hold");
    public bool CanUseManualReviewActions => CanChangeCollectorData
        && projection is not null
        && manualReviewDraftStore is not null
        && manualReviewXlsxImportService is not null
        && manualReviewXlsxExportService is not null
        && reviewWorkflowService is not null;
    public bool CanDeleteSelectedCollectionReference => CanChangeCollectorData
        && projection is not null
        && selectedCollectionReference is not null
        && referenceDeletionService is not null;

    public CollectorOperationState OperationState
    {
        get => operationState;
        private set
        {
            if (SetField(ref operationState, value))
            {
                NotifyOperationDisplayProperties();
            }
        }
    }

    public string OperationStateDisplay => OperationState switch
    {
        CollectorOperationState.NoMaster => "未作成",
        CollectorOperationState.Collecting => "収集中",
        CollectorOperationState.UpdatingOfficialSnapshot => "公式ジャケット情報を更新中",
        CollectorOperationState.Failed => "更新失敗",
        CollectorOperationState.Ready => projection is null ? "処理中" : "利用可能",
        _ => "処理中",
    };

    public string UpdateRailStatus => OperationState == CollectorOperationState.Failed
        || officialSnapshotOutcome == OfficialSnapshotOperationOutcome.Failed ? "失敗"
        : masterSummary is not null && officialSnapshotMetadata is not null ? "更新済" : "確認";

    public string CaptureStatus => OperationState switch
    {
        CollectorOperationState.FinalizingCollection => "照合中",
        CollectorOperationState.RetryingCatalog => "照合中",
        _ when collectionStopping => "停止中",
        _ when collectionStarting => "接続中",
        CollectorOperationState.Collecting => "収集中",
        _ => "停止中",
    };

    public bool IsLiveCollection => WindowCapture?.Lifecycle.State == CaptureLifecycleState.Capturing
        && !collectionStopping;

    public string CaptureNotice => CaptureStatus switch
    {
        "接続中" => "選択した DDR GP ウィンドウに接続しています。",
        "照合中" => "採用した観測を照合しています。",
        "収集中" => Observation?.CollectionStateMessage ?? "",
        _ when collectionStopping => "収集を停止しています。",
        _ when WindowCapture?.Lifecycle.EndReason is not (null or CaptureEndReason.None
            or CaptureEndReason.ExplicitStop or CaptureEndReason.Cancelled)
            => WindowCapture!.Lifecycle.Message,
        _ when collectionEndResult != "—" && WindowCapture?.IsDetecting != true => collectionEndResult,
        _ when WindowCapture?.SelectedCandidate is not null => "対象を選択済みです。収集開始を押してください。",
        _ => WindowCapture?.CandidateStatus ?? "ウィンドウを検索し、DDR GP を選択してください。",
    };

    public int CollectionProgressMaximum => Math.Max(1,
        Math.Max(collectionTargetCount ?? CountCoverage("uncollected"), Observation?.CollectionAcceptedCount ?? 0));

    public string CollectionProgressHint => IsLiveCollection
        ? "停止後に採用分の収集状況を再集計します。"
        : "採用した曲数をこのセッションに表示します。";

    public bool HasRecentOperation => StatusTitle != "準備完了";

    public string MasterVersion => projection?.Master.MasterVersion ?? "未選択";
    public string MasterSourceHash => projection?.Master.SourceHash ?? "—";
    public string MasterCounts => projection is null
        ? "—"
        : $"songs: {projection.Master.SongCount} / charts: {projection.Master.ChartCount} / GP: {projection.Master.GrandPrixSongCount}";
    public string CatalogIdentity => projection?.Catalog.CatalogIdentity ?? "未選択";
    public string CatalogSchema => projection is null ? "—" : $"v{projection.Catalog.SchemaVersion}";
    public string MasterUpdatedAtDisplay => FormatLocalTimestamp(masterSummary?.GeneratedAt, "yyyy/MM/dd HH:mm");
    public string MasterUpdatedAtLongDisplay => FormatLocalTimestamp(masterSummary?.GeneratedAt, "yyyy/MM/dd HH:mm:ss");
    public string MasterHeaderDisplay => masterSummary is null
        ? "曲情報: 未作成"
        : $"曲情報: {MasterUpdatedAtDisplay} 更新";
    public string CatalogHeaderDisplay => projection is null
        ? "ジャケット情報: —"
        : $"ジャケット情報: v{projection.Catalog.SchemaVersion}";
    public string OfficialSnapshotHeaderDisplay => officialSnapshotMetadata is null
        ? "公式ジャケット: —"
        : $"公式ジャケット: {FormatLocalTimestamp(officialSnapshotMetadata.CompletedAt, "yyyy/MM/dd")}";
    public string OfficialSnapshotUpdatedAtDisplay =>
        FormatLocalTimestamp(officialSnapshotMetadata?.CompletedAt, "yyyy/MM/dd HH:mm:ss");
    public string OfficialSnapshotSongCountDisplay => officialSnapshotMetadata is null
        ? "—"
        : $"{officialSnapshotMetadata.SongCount:N0} 曲";
    public string OfficialSnapshotStoredImageCountDisplay => officialSnapshotMetadata is null
        ? "—"
        : $"{officialSnapshotMetadata.StoredImageCount:N0} 画像";
    public string OfficialSnapshotPathDisplay => "data/ddrworld_music_snapshot";
    public string OfficialSnapshotUserStatusDisplay => OperationState switch
    {
        CollectorOperationState.UpdatingOfficialSnapshot => "更新中…",
        _ when officialSnapshotOutcome == OfficialSnapshotOperationOutcome.Failed
            => "更新に失敗しました。",
        _ when officialSnapshotMetadata is null => "未作成",
        _ => "利用可能",
    };
    public string OfficialSnapshotProgressTitleDisplay => "公式ジャケット情報を取得中";
    public string OfficialSnapshotProgressPercentDisplay =>
        $"{OfficialSnapshotProgressPercent:0}%";
    public bool OfficialSnapshotProgressIsIndeterminate =>
        officialSnapshotProgress?.Phase == "pages"
        && officialSnapshotProgress.Total is null;
    public double OfficialSnapshotProgressPercent
    {
        get
        {
            if (officialSnapshotProgress is null)
            {
                return 0;
            }
            if (officialSnapshotProgress.Phase == "pages")
            {
                if (officialSnapshotProgress.Total is not > 0)
                {
                    return 0;
                }
                return officialSnapshotProgress.Completed * 12d / officialSnapshotProgress.Total.Value;
            }
            if (officialSnapshotProgress.Total is not > 0)
            {
                return 12;
            }
            return 12d + officialSnapshotProgress.Completed * 88d
                / officialSnapshotProgress.Total.Value;
        }
    }
    public string OfficialSnapshotProgressDetailDisplay
    {
        get
        {
            if (officialSnapshotProgress is null)
            {
                return "公式ジャケット情報を取得中…";
            }
            return officialSnapshotProgress.Phase == "pages"
                ? officialSnapshotProgress.Total is null
                    ? $"曲一覧を取得中… {officialSnapshotProgress.Completed:N0}ページ（総ページ数を確認中）"
                    : $"曲一覧を取得中… {officialSnapshotProgress.Completed:N0} / "
                        + $"{officialSnapshotProgress.Total.Value:N0}ページ"
                : $"ジャケットを取得中… {officialSnapshotProgress.Completed:N0} / "
                    + $"{officialSnapshotProgress.Total.GetValueOrDefault():N0}曲";
        }
    }
    public bool IsOfficialSnapshotUpdating =>
        OperationState == CollectorOperationState.UpdatingOfficialSnapshot;
    public bool CanCancelOfficialSnapshot => IsOfficialSnapshotUpdating && IsBusy;
    public string OfficialSnapshotLastResultDisplay => officialSnapshotLastResult;
    public string MasterUserStatusDisplay => OperationState switch
    {
        CollectorOperationState.LoadingDatabases
            or CollectorOperationState.ReloadingProjection => "読み込み中…",
        CollectorOperationState.UpdatingMaster => "曲情報を更新しています…",
        CollectorOperationState.InitializingCatalog => "曲情報を確認中…",
        CollectorOperationState.UpdatingOfficialSnapshot => "公式ジャケット情報を更新中…",
        CollectorOperationState.Failed when projection is not null => "更新に失敗しました。",
        CollectorOperationState.Failed when masterSummary is not null => "利用可能",
        CollectorOperationState.Failed => "更新に失敗しました。",
        CollectorOperationState.NoMaster => "曲情報がありません。",
        _ => projection is null ? "読み込み中…" : "利用可能",
    };
    public string CatalogUserStatusDisplay => OperationState switch
    {
        CollectorOperationState.LoadingDatabases
            or CollectorOperationState.ReloadingProjection => "読み込み中…",
        CollectorOperationState.InitializingCatalog => "初期情報を作成中…",
        CollectorOperationState.UpdatingOfficialSnapshot => "公式ジャケット情報を更新中…",
        CollectorOperationState.UpdatingMaster when projection is null => "読み込み中…",
        CollectorOperationState.Failed when projection is null => "更新に失敗しました。",
        _ => projection is null ? "読み込み中…" : "利用可能",
    };
    public string MasterSongCountDisplay => projection is null ? "—" : $"{projection.Master.SongCount:N0} 曲";
    public string GrandPrixSongCountDisplay => projection is null
        ? "—" : $"{projection.Coverage.GrandPrixSongCount:N0}";
    public string MasterChartCountDisplay => projection is null ? "—" : $"{projection.Master.ChartCount:N0} 譜面";
    public string AddedGpSongsDisplay => addedGpSongs is { } count
        ? $"今回追加した GP 対象曲 {count:N0} 曲" : "今回追加した GP 対象曲 —";
    public string AddedGpSongCountDisplay => addedGpSongs is { } count ? $"+{count:N0} 曲" : "—";
    public string LibrarySearch
    {
        get => librarySearch;
        set
        {
            if (SetField(ref librarySearch, value ?? ""))
            {
                ApplyFilters();
            }
        }
    }
    public string CollectedCountDisplay => $"{CountCoverage("referenced"):N0}";
    public string ReviewPendingSongCountDisplay => $"{CountCoverage("needs_review"):N0}";
    public string UncollectedCountDisplay => $"{CountCoverage("uncollected"):N0}";
    public string UnresolvedCountDisplay => $"{CountCoverage("unresolved"):N0}";
    public string OrphanedCountDisplay => $"{projection?.Coverage.OrphanedReferenceCount ?? 0:N0}";
    public string CatalogCoverageDisplay => projection is null
        ? "—"
        : $"{CountCoverage("referenced"):N0} / {projection.Coverage.GrandPrixSongCount:N0} 曲";
    public string ReviewPendingCountDisplay => $"{ManualReviewRows.Count:N0} 件";
    public string CollectionSummaryDisplay => projection is null
        ? "収集状況を読み込み中…"
        : $"収集済み: {CountCoverage("referenced"):N0} / レビュー待ち: {CountCoverage("needs_review"):N0}"
            + $" / 未収集: {CountCoverage("uncollected"):N0} / 曲未特定: {CountCoverage("unresolved"):N0}";
    public string CollectionOrphanSummaryDisplay => projection is null
        ? ""
        : $"曲情報に存在しないデータ: {projection.Coverage.OrphanedReferenceCount:N0}"
            + $" / 未割当: {projection.Coverage.UnassignedUnresolvedObservationCount:N0}";
    public string LastOperationResultDisplay => lastOperationResult;
    public string CollectionEndResultDisplay => collectionEndResult;
    public bool CanUpdateMaster => CanChangeCollectorData;
    public bool CanUpdateOfficialSnapshot => CanChangeCollectorData;
    public bool CanStartCollection => CanChangeCollectorData && projection is not null;
    public bool CanStopCollection => !collectionStopping && OperationState != CollectorOperationState.FinalizingCollection
        && (collectionStarting
        || Observation?.IsActive == true
        || OperationState == CollectorOperationState.Collecting
        || WindowCapture?.Lifecycle.State is CaptureLifecycleState.Starting
            or CaptureLifecycleState.Capturing
            or CaptureLifecycleState.Stopping);
    public string CoverageSummary => projection is null
        ? "—"
        : string.Join(
            " / ",
            new[] { "referenced", "needs_review", "uncollected", "unresolved" }.Select(
                status => $"{status}: {projection.Coverage.StatusCounts.GetValueOrDefault(status)}"));
    public string OrphanSummary => projection is null
        ? "—"
        : $"orphan: {projection.Coverage.OrphanedReferenceCount}, 未割当 unresolved: {projection.Coverage.UnassignedUnresolvedObservationCount}";

    public ReviewReference? SelectedReference
    {
        get => selectedReference;
        set => SetField(ref selectedReference, value);
    }

    public ProjectionSong? SelectedSong
    {
        get => selectedSong;
        set => SetField(ref selectedSong, value);
    }

    public ProjectionSong? SelectedCollectionSong
    {
        get => selectedCollectionSong;
        set
        {
            if (SetField(ref selectedCollectionSong, value))
            {
                ApplyCollectionReferenceDetails();
                OnPropertyChanged(nameof(SelectedCollectionSongDisplay));
                NotifyOperationDisplayProperties();
            }
        }
    }

    public ReviewReference? SelectedCollectionReference
    {
        get => selectedCollectionReference;
        set
        {
            if (SetField(ref selectedCollectionReference, value))
            {
                OnPropertyChanged(nameof(SelectedCollectionReferenceDisplay));
                NotifyOperationDisplayProperties();
            }
        }
    }

    public string SelectedCollectionSongDisplay => selectedCollectionSong is null
        ? "曲を選択すると、登録ジャケットの詳細を表示します。"
        : $"{selectedCollectionSong.Title} / "
            + $"{(string.IsNullOrWhiteSpace(selectedCollectionSong.Artist)
                ? "アーティスト表記なし"
                : selectedCollectionSong.Artist)}"
            + $"（登録ジャケット {CollectionReferenceDetails.Count}件）";

    public string SelectedCollectionReferenceDisplay => selectedCollectionReference is null
        ? "登録ジャケットを選択してください。"
        : $"{selectedCollectionReference.ReferenceId} / "
            + $"{CollectionDisplayLabels.Status(selectedCollectionReference.ReviewStatus)} / "
            + $"{selectedCollectionReference.RegisteredRoute}";

    public ManualReviewDraftRow? SelectedManualReviewRow
    {
        get => selectedManualReviewRow;
        set
        {
            if (SetField(ref selectedManualReviewRow, value))
            {
                SelectedSong = value is null || projection is null
                    ? null
                    : projection.Songs.FirstOrDefault(
                        song => song.SongId == value.TruthSongId);
            }
        }
    }

    public ReviewedManualReviewRow? SelectedReviewedManualReviewRow
    {
        get => selectedReviewedManualReviewRow;
        set => SetField(ref selectedReviewedManualReviewRow, value);
    }

    public string SongSearch
    {
        get => songSearch;
        set
        {
            if (SetField(ref songSearch, value))
            {
                ApplySongSearch();
            }
        }
    }

    public string ReviewReason
    {
        get => reviewReason;
        set => SetField(ref reviewReason, value);
    }

    public string ReviewNote
    {
        get => reviewNote;
        set => SetField(ref reviewNote, value);
    }

    public string SelectedCoverageStatus
    {
        get => selectedCoverageStatus;
        set
        {
            if (SetField(ref selectedCoverageStatus, value))
            {
                ApplyFilters();
            }
        }
    }

    public string SelectedReason
    {
        get => selectedReason;
        set
        {
            if (SetField(ref selectedReason, value))
            {
                ApplyFilters();
            }
        }
    }

    public string SelectedCandidateClassification
    {
        get => selectedCandidateClassification;
        set
        {
            if (SetField(ref selectedCandidateClassification, value))
            {
                ApplyFilters();
            }
        }
    }

    public string StatusTitle
    {
        get => statusTitle;
        private set
        {
            if (SetField(ref statusTitle, value))
            {
                OnPropertyChanged(nameof(HasRecentOperation));
            }
        }
    }
    public string StatusMessage
    {
        get => statusMessage;
        private set => SetField(ref statusMessage, value);
    }
    public bool IsBusy
    {
        get => isBusy;
        private set
        {
            if (SetField(ref isBusy, value))
            {
                NotifyOperationDisplayProperties();
            }
        }
    }

    private async Task LoadOfficialSnapshotMetadataAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            officialSnapshotMetadata =
                await officialJacketSnapshotService.LoadAsync(cancellationToken);
            NotifyOfficialSnapshotProperties();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            officialSnapshotMetadata = null;
            officialSnapshotOutcome = OfficialSnapshotOperationOutcome.Failed;
            officialSnapshotLastResult =
                "公式ジャケット情報を読み込めませんでした。既存の情報は変更していません。";
            NotifyOfficialSnapshotProperties();
        }
    }

    public async Task InitializeDatabasesAsync(
        CancellationToken cancellationToken = default)
    {
        if (!CanStartExclusiveOperation)
        {
            throw new InvalidOperationException("別の処理を実行中です。");
        }

        IsBusy = true;
        OperationState = CollectorOperationState.LoadingDatabases;
        StatusTitle = "DB確認中";
        StatusMessage = "固定pathの曲情報DBとジャケット情報DBをread-onlyで検証しています。";
        try
        {
            await LoadOfficialSnapshotMetadataAsync(cancellationToken);
            await InitializeDatabasesCoreAsync(cancellationToken);
            if (projection is not null)
            {
                OperationState = CollectorOperationState.Ready;
                StatusTitle = "読込完了";
                StatusMessage =
                    $"固定DBからGP対象 {projection.Coverage.GrandPrixSongCount} 曲を表示しました。";
            }
            else
            {
                OperationState = CollectorOperationState.NoMaster;
            }
        }
        catch (OperationCanceledException)
        {
            ClearProjection();
            StatusTitle = "DB確認取消";
            StatusMessage = "DB確認を取り消しました。DBは変更していません。";
            throw;
        }
        catch (Exception exception)
        {
            ClearProjection();
            OperationState = CollectorOperationState.Failed;
            StatusTitle = "DB初期化/検証失敗";
            StatusMessage = exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task LoadProjectionAsync(
        CancellationToken cancellationToken = default)
    {
        if (!CanStartExclusiveOperation)
        {
            throw new InvalidOperationException("別の処理を実行中です。");
        }

        IsBusy = true;
        OperationState = CollectorOperationState.ReloadingProjection;
        StatusTitle = "読込中";
        StatusMessage = "固定pathのmasterとcatalogをread-onlyで検証しています。";
        try
        {
            await LoadOfficialSnapshotMetadataAsync(cancellationToken);
            await LoadProjectionCoreAsync(cancellationToken);
            OperationState = projection is null
                ? CollectorOperationState.NoMaster
                : CollectorOperationState.Ready;
            StatusTitle = "読込完了";
            StatusMessage = $"固定DBからGP対象 {projection!.Coverage.GrandPrixSongCount} 曲を表示しました。";
        }
        catch (OperationCanceledException)
        {
            if (!projectionIsStale) ClearProjection();
            OperationState = CollectorOperationState.Failed;
            StatusTitle = "読込取消";
            StatusMessage = "読込を取り消しました。DBは変更していません。";
            throw;
        }
        catch (Exception exception)
        {
            if (!projectionIsStale) ClearProjection();
            OperationState = CollectorOperationState.Failed;
            StatusTitle = "読込失敗";
            StatusMessage = exception.Message;
            throw;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ApplyReviewAsync(
        string action,
        CancellationToken cancellationToken = default)
    {
        if (!CanChangeCollectorData)
        {
            throw new InvalidOperationException("現在の状態ではレビューを反映できません。");
        }
        if (reviewWorkflowService is null || projection is null)
        {
            throw new InvalidOperationException("current catalogを先に読み込んでください。");
        }
        if (SelectedReference is null)
        {
            throw new InvalidOperationException("選択中projectionはmanual reviewに対応していません。");
        }
        var selectedSongId = action is "manual_confirm" or "reassign"
            ? SelectedSong?.SongId
                ?? throw new InvalidOperationException("GP対象songを明示選択してください。")
            : null;
        var mutation = new ReviewMutation(
            Guid.NewGuid().ToString("D"),
            SelectedReference.ReferenceId,
            action,
            SelectedReference.Revision,
            SelectedReference.StoredStatus,
            SelectedReference.AssignedSong?.SongId,
            selectedSongId,
            ReviewReason,
            ReviewNote);
        IsBusy = true;
        InvalidateReleaseVerification();
        StatusTitle = "review更新中";
        StatusMessage = $"{action} をrevision precondition付きで実行しています。";
        var committed = false;
        try
        {
            var receipt = await reviewWorkflowService.ApplyAsync(
                fixedDatabasePaths.MasterPath,
                fixedDatabasePaths.CatalogPath,
                mutation,
                cancellationToken);
            committed = true;
            await LoadProjectionCoreAsync(cancellationToken);
            SelectedReference = projection.ReviewReferences.FirstOrDefault(
                item => item.ReferenceId == receipt.ReferenceId);
            StatusTitle = "review更新完了";
            StatusMessage = $"{receipt.Action}: {receipt.Status}, revision={receipt.Revision}";
        }
        catch (Exception exception)
        {
            if (committed)
            {
                MarkProjectionStale();
            }
            StatusTitle = committed ? "レビュー反映済み・状態の再取得に失敗"
                : exception is OperationCanceledException ? "review更新取消" : "review更新失敗/競合";
            StatusMessage = exception.Message;
            throw;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> SaveDraftsAsync(
        CancellationToken cancellationToken = default)
    {
        if (!CanChangeCollectorData)
        {
            return false;
        }
        if (manualReviewDraftStore is null)
        {
            throw new InvalidOperationException("manual review draft store is not configured.");
        }
        if (projection is null)
        {
            StatusTitle = "下書き保存不可";
            StatusMessage = "current catalogを先に読み込んでください。";
            return false;
        }

        var dirtyRows = ManualReviewRows.Where(row => !row.IsSaved).ToList();
        if (dirtyRows.Count == 0)
        {
            StatusTitle = "下書き保存";
            StatusMessage = "未保存の変更はありません。catalog/historyは変更していません。";
            return true;
        }
        var validSongIds = projection.Songs
            .Select(song => song.SongId)
            .ToHashSet(StringComparer.Ordinal);
        var validationErrors = new List<(ManualReviewDraftRow Row, string Message)>();
        foreach (var row in dirtyRows)
        {
            var validationError = row.Validate(validSongIds);
            row.SetValidationError(validationError ?? "");
            if (validationError is not null)
            {
                validationErrors.Add((row, validationError));
            }
        }
        if (validationErrors.Count > 0)
        {
            var first = validationErrors[0];
            StatusTitle = "下書きvalidation error";
            StatusMessage =
                $"{validationErrors.Count}行に入力エラーがあります。"
                + $" observation={first.Row.ObservationId}: {first.Message}";
            return false;
        }

        IsBusy = true;
        StatusTitle = "下書き保存中";
        StatusMessage = $"{dirtyRows.Count}行の未保存下書きを保存しています。";
        try
        {
            var nextDrafts = new Dictionary<string, ManualReviewDraft>(
                manualReviewDrafts,
                StringComparer.Ordinal);
            foreach (var row in dirtyRows)
            {
                nextDrafts[row.ObservationId] = row.ToDraft();
            }
            await manualReviewDraftStore.SaveAsync(nextDrafts.Values, cancellationToken);
            manualReviewDrafts.Clear();
            foreach (var draft in nextDrafts)
            {
                manualReviewDrafts[draft.Key] = draft.Value;
            }
            foreach (var row in dirtyRows)
            {
                row.MarkSaved();
            }
            StatusTitle = "下書き保存完了";
            StatusMessage =
                $"{dirtyRows.Count}行を保存しました。catalog/historyは変更していません。";
            NotifyManualReviewCounts();
            return true;
        }
        catch (OperationCanceledException)
        {
            StatusTitle = "下書き保存取消";
            StatusMessage = "下書き保存を取り消しました。catalog/historyは変更していません。";
            throw;
        }
        catch (Exception exception)
        {
            StatusTitle = "下書き保存失敗";
            StatusMessage = exception.Message;
            throw;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> ImportManualReviewXlsxAsync(
        string inputPath,
        CancellationToken cancellationToken = default)
    {
        if (manualReviewDraftStore is null)
        {
            throw new InvalidOperationException("manual review draft store is not configured.");
        }
        if (manualReviewXlsxImportService is null)
        {
            throw new InvalidOperationException("manual review XLSX import is not configured.");
        }
        if (projection is null)
        {
            StatusTitle = "XLSX import不可";
            StatusMessage = "current catalogを先に読み込んでください。";
            return false;
        }
        if (!CanChangeCollectorData)
        {
            throw new InvalidOperationException("別の処理を実行中です。");
        }

        IsBusy = true;
        StatusTitle = "XLSX import中";
        StatusMessage = "XLSX全行を検証しています。下書きはまだ変更していません。";
        try
        {
            var result = await manualReviewXlsxImportService.ImportManualReviewXlsxAsync(
                fixedDatabasePaths.MasterPath,
                fixedDatabasePaths.CatalogPath,
                inputPath,
                cancellationToken);
            if (result.Drafts is null)
            {
                throw new InvalidOperationException("Manual review XLSX import result has no drafts.");
            }

            var currentReferences = new Dictionary<string, ReviewReference>(StringComparer.Ordinal);
            foreach (var reference in projection.ReviewReferences)
            {
                var observationId = reference.CandidateEvaluation.ObservationId;
                if (!currentReferences.TryAdd(observationId, reference))
                {
                    throw new InvalidOperationException(
                        $"current projection has a duplicate observation ID: {observationId}");
                }
            }

            var importedObservationIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var draft in result.Drafts)
            {
                if (draft is null
                    || string.IsNullOrWhiteSpace(draft.ObservationId)
                    || !importedObservationIds.Add(draft.ObservationId))
                {
                    throw new InvalidOperationException(
                        "Manual review XLSX import result has duplicate or empty observation IDs.");
                }
                if (!currentReferences.TryGetValue(draft.ObservationId, out var reference))
                {
                    throw new InvalidOperationException(
                        $"Manual review XLSX observation is not in the current projection: "
                        + draft.ObservationId);
                }
                if (reference.StoredStatus is "auto_confirmed" or "manual_confirmed" or "rejected")
                {
                    throw new InvalidOperationException(
                        $"Manual review XLSX observation is already reviewed: {draft.ObservationId}");
                }
            }

            var nextDrafts = new Dictionary<string, ManualReviewDraft>(
                manualReviewDrafts,
                StringComparer.Ordinal);
            foreach (var draft in result.Drafts)
            {
                nextDrafts[draft.ObservationId] = draft;
            }

            await manualReviewDraftStore.SaveAsync(nextDrafts.Values, cancellationToken);
            ReplaceManualReviewDrafts(nextDrafts);
            ApplyManualReviewRows();
            StatusTitle = "XLSX import完了";
            StatusMessage =
                $"{result.Drafts.Count}行を下書きへ反映しました。"
                + " catalog/history/確定状態は変更していません。";
            return true;
        }
        catch (OperationCanceledException)
        {
            StatusTitle = "XLSX import取消";
            StatusMessage = "XLSX importを取り消しました。下書き・catalog/historyは変更していません。";
            throw;
        }
        catch (Exception exception)
        {
            StatusTitle = "XLSX import失敗";
            StatusMessage = exception.Message;
            throw;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> ExportManualReviewXlsxAsync(
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        if (manualReviewXlsxExportService is null)
        {
            throw new InvalidOperationException("manual review XLSX export is not configured.");
        }
        if (projection is null)
        {
            StatusTitle = "XLSX export不可";
            StatusMessage = "current catalogを先に読み込んでください。";
            return false;
        }
        if (!CanChangeCollectorData)
        {
            throw new InvalidOperationException("別の処理を実行中です。");
        }

        IsBusy = true;
        StatusTitle = "XLSX export中";
        StatusMessage = "レビュー行を検証してXLSXを作成しています。";
        try
        {
            await manualReviewXlsxExportService.ExportManualReviewXlsxAsync(
                fixedDatabasePaths.MasterPath,
                fixedDatabasePaths.CatalogPath,
                outputPath,
                cancellationToken);
            StatusTitle = "XLSX export完了";
            StatusMessage = $"XLSXを出力しました: {outputPath}";
            return true;
        }
        catch (OperationCanceledException)
        {
            StatusTitle = "XLSX export取消";
            StatusMessage = "XLSX exportを取り消しました。catalog/historyは変更していません。";
            throw;
        }
        catch (Exception exception)
        {
            StatusTitle = "XLSX export失敗";
            StatusMessage = exception.Message;
            throw;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public Task<bool> ApplyDraftsAsync(CancellationToken cancellationToken = default) =>
        ApplyDraftsAsync(cancellationToken, null);

    private async Task<bool> ApplyDraftsAsync(
        CancellationToken cancellationToken, IReadOnlySet<string>? selectedIds)
    {
        if (!CanChangeCollectorData)
        {
            return false;
        }
        if (manualReviewDraftStore is null)
        {
            throw new InvalidOperationException("manual review draft store is not configured.");
        }
        if (reviewWorkflowService is null || projection is null)
        {
            StatusTitle = "一括反映不可";
            StatusMessage = "current catalogを先に読み込んでください。";
            return false;
        }

        var validSongIds = projection.Songs
            .Select(song => song.SongId)
            .ToHashSet(StringComparer.Ordinal);
        var unreviewed = ManualReviewRows.Where(row => selectedIds?.Contains(row.ObservationId) != false);
        var reviewed = selectedIds is null ? ReviewedManualReviewRows : Enumerable.Empty<ReviewedManualReviewRow>();
        var dirtyUnreviewedRows = unreviewed
            .Where(row => !row.IsSaved)
            .ToList();
        var dirtyReviewedRows = reviewed
            .Where(row => !row.IsSaved)
            .ToList();
        var plannedUnreviewedRows = unreviewed
            .Where(row => row.ShouldPersistDraft)
            .ToList();
        var plannedReviewedRows = reviewed
            .Where(row => row.ShouldPersistDraft)
            .ToList();

        var validationErrors = new List<(string ReferenceId, string ObservationId, string Message)>();
        foreach (var row in plannedUnreviewedRows)
        {
            var validationError = row.Validate(validSongIds);
            row.SetValidationError(validationError ?? "");
            if (validationError is not null)
            {
                validationErrors.Add((row.ReferenceId, row.ObservationId, validationError));
            }
        }
        foreach (var row in plannedReviewedRows)
        {
            var validationError = row.Validate(validSongIds);
            row.SetValidationError(validationError ?? "");
            if (validationError is not null)
            {
                validationErrors.Add((row.ReferenceId, row.ObservationId, validationError));
            }
        }
        if (validationErrors.Count > 0)
        {
            var first = validationErrors[0];
            StatusTitle = "一括反映validation error";
            StatusMessage =
                $"{validationErrors.Count}行に入力エラーがあります。"
                + $" reference={first.ReferenceId}, observation={first.ObservationId}: {first.Message}";
            return false;
        }

        var nextDrafts = new Dictionary<string, ManualReviewDraft>(
            manualReviewDrafts,
            StringComparer.Ordinal);
        foreach (var row in dirtyUnreviewedRows)
        {
            if (row.ShouldPersistDraft)
            {
                nextDrafts[row.ObservationId] = row.ToDraft();
            }
            else
            {
                nextDrafts.Remove(row.ObservationId);
            }
        }
        foreach (var row in dirtyReviewedRows)
        {
            if (row.ShouldPersistDraft)
            {
                nextDrafts[row.ObservationId] = row.ToDraft();
            }
            else
            {
                nextDrafts.Remove(row.ObservationId);
            }
        }

        var mutations = new List<ReviewMutation>();
        var cleanupObservationIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in plannedUnreviewedRows)
        {
            var mutation = BuildUnreviewedMutation(row);
            if (mutation is not null)
            {
                mutations.Add(mutation);
                cleanupObservationIds.Add(row.ObservationId);
            }
        }
        foreach (var row in plannedReviewedRows)
        {
            var mutation = BuildReviewedMutation(row);
            if (mutation is not null)
            {
                mutations.Add(mutation);
            }
            if (row.DraftStatus is not "hold"
                && (mutation is not null || row.IsCurrentPlan))
            {
                cleanupObservationIds.Add(row.ObservationId);
            }
        }

        IsBusy = true;
        if (mutations.Count > 0)
        {
            InvalidateReleaseVerification();
        }
        StatusTitle = "review一括反映中";
        StatusMessage = mutations.Count == 0
            ? "下書きを保存し、catalog変更が必要な行を確認しています。"
            : $"{mutations.Count}行を1 transactionで反映しています。";
        var catalogCommitted = false;
        try
        {
            if (dirtyUnreviewedRows.Count > 0 || dirtyReviewedRows.Count > 0)
            {
                await manualReviewDraftStore.SaveAsync(nextDrafts.Values, cancellationToken);
                ReplaceManualReviewDrafts(nextDrafts);
                foreach (var row in dirtyUnreviewedRows)
                {
                    if (row.ShouldPersistDraft)
                    {
                        row.MarkSaved();
                    }
                    else
                    {
                        row.MarkDraftRemoved();
                    }
                }
                foreach (var row in dirtyReviewedRows)
                {
                    if (row.ShouldPersistDraft)
                    {
                        row.MarkSaved();
                    }
                    else
                    {
                        row.MarkDraftRemoved();
                    }
                }
            }

            ReviewMutationBatchReceipt? receipt = null;
            if (mutations.Count > 0)
            {
                receipt = await reviewWorkflowService.ApplyBatchAsync(
                    fixedDatabasePaths.MasterPath,
                    fixedDatabasePaths.CatalogPath,
                    mutations,
                    cancellationToken);
                catalogCommitted = true;
            }

            if (cleanupObservationIds.Count > 0)
            {
                var remaining = manualReviewDrafts.Where(item => !cleanupObservationIds.Contains(item.Key))
                    .ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
                await manualReviewDraftStore.SaveAsync(
                    remaining.Values, catalogCommitted ? CancellationToken.None : cancellationToken);
                ReplaceManualReviewDrafts(remaining);
            }
            if (mutations.Count > 0 || cleanupObservationIds.Count > 0)
            {
                await LoadProjectionCoreAsync(cancellationToken);
            }

            if (receipt is null)
            {
                StatusTitle = "下書き保存完了";
                StatusMessage =
                    "下書きを保存しました。未レビュー・保留はcatalogへ反映していません。";
            }
            else
            {
                StatusTitle = "review一括反映完了";
                StatusMessage =
                    $"requested={receipt.RequestedCount}, applied={receipt.AppliedCount}, "
                    + $"no-op={receipt.NoOpCount}。未レビューの反映対象を一覧から外しました。";
            }
            NotifyManualReviewCounts();
            return true;
        }
        catch (OperationCanceledException)
        {
            if (catalogCommitted)
            {
                MarkProjectionStale();
                StatusTitle = "review一括反映済み・後処理未完了";
                StatusMessage =
                    "catalog/historyは反映済みです。取消はDB反映を戻していません。"
                    + " 状態を再取得してください。";
            }
            else
            {
                StatusTitle = "review一括反映取消";
                StatusMessage = "一括反映を取り消しました。catalog/historyは変更していません。";
            }
            throw;
        }
        catch (Exception exception)
        {
            if (exception is ReviewBatchPostCommitException)
            {
                catalogCommitted = true;
            }
            if (!catalogCommitted)
            {
                foreach (var row in plannedUnreviewedRows)
                {
                    if (exception.Message.Contains(row.ReferenceId, StringComparison.Ordinal)
                        || exception.Message.Contains(row.ObservationId, StringComparison.Ordinal))
                    {
                        row.SetValidationError(exception.Message);
                    }
                }
                foreach (var row in plannedReviewedRows)
                {
                    if (exception.Message.Contains(row.ReferenceId, StringComparison.Ordinal)
                        || exception.Message.Contains(row.ObservationId, StringComparison.Ordinal))
                    {
                        row.SetValidationError(exception.Message);
                    }
                }
            }
            if (catalogCommitted)
            {
                MarkProjectionStale();
                StatusTitle = "review一括反映済み・後処理未完了";
                StatusMessage =
                    $"catalog/historyは反映済みです。状態を再取得してください。詳細: {exception.Message}";
            }
            else
            {
                StatusTitle = "review一括反映失敗/ロールバック";
                StatusMessage = exception.Message;
            }
            throw;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static ReviewMutation? BuildUnreviewedMutation(ManualReviewDraftRow row) =>
        row.Status switch
        {
            "confirmed" => NewMutation(
                row.Reference,
                "manual_confirm",
                row.TruthSongId,
                row.Notes),
            "rejected" => NewMutation(row.Reference, "reject", null, row.Notes),
            _ => null,
        };

    private static ReviewMutation? BuildReviewedMutation(ReviewedManualReviewRow row)
    {
        if (row.DraftStatus == "hold")
        {
            return null;
        }
        if (row.DraftStatus == "unchanged" && row.Notes == row.Reference.Notes)
        {
            return null;
        }
        if (row.DraftStatus == "rejected")
        {
            return NewMutation(row.Reference, "reject", null, row.Notes);
        }
        if (row.DraftStatus == "confirmed")
        {
            var action = row.CurrentStatus == "rejected" ? "manual_confirm" : "reassign";
            return NewMutation(row.Reference, action, row.DraftSongId, row.Notes);
        }
        if (row.DraftStatus == "unchanged")
        {
            var action = row.CurrentStatus == "rejected" ? "reject" : "reassign";
            return NewMutation(row.Reference, action, row.CurrentSongId, row.Notes);
        }
        throw new InvalidOperationException($"unsupported reviewed draft status: {row.DraftStatus}");
    }

    private static ReviewMutation NewMutation(
        ReviewReference reference,
        string action,
        string? songId,
        string note) => new(
            Guid.NewGuid().ToString("D"),
            reference.ReferenceId,
            action,
            reference.Revision,
            reference.CurrentStatus,
            reference.CurrentSongId,
            songId,
            reference.Reason,
            note,
            reference.Notes);

    private void ReplaceManualReviewDrafts(
        IReadOnlyDictionary<string, ManualReviewDraft> drafts)
    {
        manualReviewDrafts.Clear();
        foreach (var draft in drafts)
        {
            manualReviewDrafts[draft.Key] = draft.Value;
        }
    }

    public async Task DeleteSelectedCollectionReferenceAsync(
        CancellationToken cancellationToken = default)
    {
        if (referenceDeletionService is null)
        {
            throw new InvalidOperationException("reference deletion is not configured.");
        }
        if (projection is null || selectedCollectionReference is null)
        {
            StatusTitle = "登録ジャケット削除不可";
            StatusMessage = "収集状況から登録ジャケットを選択してください。";
            return;
        }
        if (!CanChangeCollectorData)
        {
            throw new InvalidOperationException("別の処理を実行中です。");
        }

        var reference = selectedCollectionReference;
        var selectedSongId = selectedCollectionSong?.SongId;
        var deletionCommitted = false;
        IsBusy = true;
        InvalidateReleaseVerification();
        OperationState = CollectorOperationState.ReloadingProjection;
        StatusTitle = "登録ジャケット削除中";
        StatusMessage = "登録状態を確認してcatalogからジャケット情報を削除しています。";
        try
        {
            var receipt = await referenceDeletionService.DeleteAsync(
                fixedDatabasePaths.CatalogPath,
                reference.ReferenceId,
                reference.Revision,
                reference.StoredStatus,
                reference.CurrentSongId,
                cancellationToken);
            if (!receipt.Deleted)
            {
                throw new InvalidOperationException("登録ジャケットの削除結果を確認できません。");
            }
            deletionCommitted = true;
            await LoadProjectionCoreAsync(cancellationToken);
            SelectedCollectionSong = projection?.Songs.FirstOrDefault(
                song => song.SongId == selectedSongId);
            OperationState = projection is null
                ? CollectorOperationState.NoMaster
                : CollectorOperationState.Ready;
            StatusTitle = "登録ジャケット削除完了";
            StatusMessage =
                $"登録ジャケットを削除しました: {reference.ReferenceId}。"
                + "元画像・観測artifactは削除していません。";
        }
        catch (OperationCanceledException)
        {
            if (deletionCommitted)
            {
                MarkProjectionStale();
                OperationState = CollectorOperationState.Failed;
                StatusTitle = "登録ジャケット削除済み・表示更新取消";
                StatusMessage =
                    "catalogからは削除済みですが、表示の再読込を取り消しました。";
            }
            else
            {
                OperationState = projection is null
                    ? CollectorOperationState.NoMaster
                    : CollectorOperationState.Ready;
                StatusTitle = "登録ジャケット削除取消";
                StatusMessage = "登録ジャケットは変更していません。";
            }
            throw;
        }
        catch (Exception exception)
        {
            if (deletionCommitted)
            {
                MarkProjectionStale();
                OperationState = CollectorOperationState.Failed;
                StatusTitle = "登録ジャケット削除済み・表示更新失敗";
                StatusMessage =
                    $"catalogからは削除済みですが、表示を再読込できません: {exception.Message}";
            }
            else
            {
                OperationState = projection is null
                    ? CollectorOperationState.NoMaster
                    : CollectorOperationState.Ready;
                StatusTitle = "登録ジャケット削除失敗";
                StatusMessage = exception.Message;
            }
            throw;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private Task LoadProjectionCoreAsync(CancellationToken cancellationToken) =>
        LoadProjectionCoreAsync(
            fixedDatabasePaths.MasterPath,
            fixedDatabasePaths.CatalogPath,
            cancellationToken,
            existingMasterSummary: null);

    private async Task LoadProjectionCoreAsync(
        string masterPathValue,
        string catalogPathValue,
        CancellationToken cancellationToken,
        MasterSummary? existingMasterSummary = null,
        string? registeredResultSongId = null)
    {
        var loadedProjection = await projectionService.LoadAsync(
            masterPathValue, catalogPathValue, cancellationToken);
        if (registeredResultSongId is not null && !loadedProjection.ResultTextFeatures.Songs.Any(
            song => song.SongId == registeredResultSongId && song.Status == "complete"))
        {
            throw new InvalidOperationException("選択曲の M7 result-text feature が両方そろったことを確認できません。");
        }
        var loadedMasterSummary = existingMasterSummary
            ?? await masterUpdateService.InspectAsync(masterPathValue, cancellationToken);
        var loadedDrafts = manualReviewDraftStore is null
            ? new Dictionary<string, ManualReviewDraft>(StringComparer.Ordinal)
            : (await manualReviewDraftStore.LoadAsync(cancellationToken))
                .ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
        var sameInputs = projection is { } previous
            && previous.Master.SourceHash == loadedProjection.Master.SourceHash
            && previous.Master.MasterVersion == loadedProjection.Master.MasterVersion
            && previous.Catalog.CatalogIdentity == loadedProjection.Catalog.CatalogIdentity
            && previous.Catalog.CreatedAt == loadedProjection.Catalog.CreatedAt;
        var pending = sameInputs ? ManualReviewRows.Where(row => !row.IsSaved && row.ShouldPersistDraft)
            .ToDictionary(row => row.ReferenceId, StringComparer.Ordinal) : null;
        var pendingReviewed = sameInputs ? ReviewedManualReviewRows.Where(row => !row.IsSaved && row.ShouldPersistDraft)
            .ToDictionary(row => row.ReferenceId, StringComparer.Ordinal) : null;
        var releaseInputsChanged = projection is { } previousReleaseInputs
            && !SameReleaseInputs(previousReleaseInputs, loadedProjection);
        var releaseAwaitingReload = projectionIsStale && ReleaseState == ReleaseVerificationState.NotRun;
        projection = loadedProjection;
        projectionIsStale = false;
        if (releaseInputsChanged && ReleaseState != ReleaseVerificationState.NotRun)
        {
            InvalidateReleaseVerification("入力または前提条件が変わりました。候補を生成して再検証してください。");
        }
        else if (releaseAwaitingReload && HasReleaseNotice)
        {
            releaseNotice = "状態を再取得しました。候補を生成して再検証してください。";
        }
        masterSummary = loadedMasterSummary;
        manualReviewDrafts.Clear();
        foreach (var draft in loadedDrafts)
        {
            manualReviewDrafts[draft.Key] = draft.Value;
        }
        RebuildFilterOptions();
        ApplyFilters();
        ApplyManualReviewRows(pending, pendingReviewed);
        LoadAiSuggestions();
        ApplySongSearch();
        NotifyProjectionProperties();
    }

    private async Task InitializeDatabasesCoreAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(fixedDatabasePaths.MasterPath))
        {
            ClearProjection();
            StatusTitle = "曲情報がありません";
            StatusMessage = "曲情報を更新すると固定pathへmaster DBを作成できます。";
            return;
        }

        MasterSummary inspectedMaster;
        try
        {
            inspectedMaster = await masterUpdateService.InspectAsync(
                fixedDatabasePaths.MasterPath,
                cancellationToken);
            masterSummary = inspectedMaster;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new InvalidOperationException(
                $"曲情報DBの検証に失敗しました。catalog作成と収集は開始しません: {exception.Message}",
                exception);
        }

        var catalogCreated = false;
        try
        {
            if (!File.Exists(fixedDatabasePaths.CatalogPath))
            {
                OperationState = CollectorOperationState.InitializingCatalog;
                StatusTitle = "ジャケット情報初期化中";
                StatusMessage = "current schemaの空catalogを固定pathへ作成しています。";
                await catalogInitializer.EnsureCreatedAsync(cancellationToken);
                catalogCreated = true;
            }

            StatusTitle = "ジャケット情報確認中";
            StatusMessage = "固定pathのcatalogをstrict read-only projectionで検証しています。";
            OperationState = CollectorOperationState.ReloadingProjection;
            await LoadProjectionCoreAsync(
                fixedDatabasePaths.MasterPath,
                fixedDatabasePaths.CatalogPath,
                cancellationToken,
                inspectedMaster);
        }
        catch (OperationCanceledException)
        {
            DeleteCreatedCatalog(catalogCreated);
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            DeleteCreatedCatalog(catalogCreated);
            throw new InvalidOperationException(
                $"ジャケット情報DBの初期化または検証に失敗しました。既存fileは置換していません: {exception.Message}",
                exception);
        }
    }

    public async Task UpdateMasterAsync(CancellationToken cancellationToken = default)
        => await UpdateMasterCoreAsync(cancellationToken);

    private async Task UpdateMasterCoreAsync(CancellationToken cancellationToken, RegistryDecision[]? decisions = null)
    {
        if (!CanUpdateMaster)
        {
            throw new InvalidOperationException("曲情報を更新できない状態です。");
        }

        IsBusy = true;
        InvalidateReleaseVerification();
        OperationState = CollectorOperationState.UpdatingMaster;
        StatusTitle = "master更新中";
        StatusMessage = "staging生成とinspectionを実行しています。";
        var projectionReloadFailed = false;
        try
        {
            var result = decisions is null
                ? await masterUpdateService.UpdateAsync(fixedDatabasePaths.MasterPath, cancellationToken)
                : await masterUpdateService.RegisterAndUpdateAsync(fixedDatabasePaths.MasterPath, decisions, cancellationToken);
            if (decisions is not null) registeredSongCount += decisions.Length;
            SetUnregisteredSongs(result.UnregisteredReport);
            if (result.UnregisteredReport is not null)
            {
                OperationState = projection is null ? CollectorOperationState.NoMaster : CollectorOperationState.Ready;
                StatusTitle = "未登録曲の確認待ち";
                StatusMessage = "登録方法を全曲確認してから続行してください。";
                return;
            }
            var after = result.After ?? throw new InvalidOperationException("Master update returned no inspection result.");
            addedGpSongs = result.Before is null ? after.GrandPrixSongCount : after.AddedGpSongCount;
            OnPropertyChanged(nameof(AddedGpSongsDisplay));
            OnPropertyChanged(nameof(AddedGpSongCountDisplay));
            try
            {
                await InitializeDatabasesCoreAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                MarkProjectionStale();
                OperationState = CollectorOperationState.Failed;
                projectionReloadFailed = true;
                StatusTitle = "master更新後の再読込取消";
                StatusMessage = "masterは更新済みですが、projection再読込を取り消しました。";
                lastOperationResult = "曲情報を更新しましたが、表示を更新できませんでした。ログを確認してください。";
                OnPropertyChanged(nameof(LastOperationResultDisplay));
                throw;
            }
            catch (Exception exception)
            {
                MarkProjectionStale();
                OperationState = CollectorOperationState.Failed;
                projectionReloadFailed = true;
                StatusTitle = "master更新後の再読込失敗";
                StatusMessage =
                    $"masterは更新済みですが、catalog/projectionを再読込できません: {exception.Message}";
                lastOperationResult = "曲情報を更新しましたが、表示を更新できませんでした。ログを確認してください。";
                OnPropertyChanged(nameof(LastOperationResultDisplay));
                throw;
            }
            OperationState = projection is null
                ? CollectorOperationState.NoMaster
                : CollectorOperationState.Ready;
            StatusTitle = "master更新完了";
            StatusMessage = result.Before is null
                ? $"新規 master {FormatSummary(after)} を公開しました。"
                : $"before [{FormatSummary(result.Before)}] → after [{FormatSummary(after)}]";
            lastOperationResult =
                $"曲情報を更新しました。\n更新日時: {MasterUpdatedAtDisplay}\nAC収録歴の確認結果:\n{after.AcHistoryReport}";
            if (registeredSongCount > 0)
            {
                lastOperationResult += $"\nmaster/song_identity_registry.json に {registeredSongCount} 曲追記しました。必要に応じて Git コミットしてください。";
                registeredSongCount = 0;
            }
            OnPropertyChanged(nameof(LastOperationResultDisplay));
        }
        catch (OperationCanceledException)
        {
            if (projectionReloadFailed)
            {
                throw;
            }
            StatusTitle = "master更新取消";
            StatusMessage = "更新を取り消しました。既存masterは変更していません。";
            OperationState = CollectorOperationState.Failed;
            lastOperationResult = "曲情報を更新できませんでした。ログを確認してください。";
            OnPropertyChanged(nameof(LastOperationResultDisplay));
            throw;
        }
        catch (Exception exception)
        {
            if (projectionReloadFailed)
            {
                throw;
            }
            StatusTitle = "master更新失敗";
            StatusMessage = exception.Message;
            if (exception is RegistryUpdatedException registered)
            {
                registeredSongCount += registered.RegisteredCount;
                SetUnregisteredSongs(null);
            }
            OperationState = CollectorOperationState.Failed;
            lastOperationResult = "曲情報を更新できませんでした。ログを確認してください。";
            OnPropertyChanged(nameof(LastOperationResultDisplay));
            throw;
        }
        finally
        {
            IsBusy = false;
            NotifyRegistryReview();
        }
    }

    public async Task UpdateOfficialSnapshotAsync(
        CancellationToken cancellationToken = default,
        bool fullRefresh = false)
    {
        if (!CanUpdateOfficialSnapshot)
        {
            throw new InvalidOperationException(
                "公式ジャケット情報を更新できない状態です。");
        }

        IsBusy = true;
        InvalidateReleaseVerification();
        OperationState = CollectorOperationState.UpdatingOfficialSnapshot;
        officialSnapshotOutcome = OfficialSnapshotOperationOutcome.NotRun;
        officialSnapshotProgress = null;
        StatusTitle = "公式ジャケット情報更新中";
        StatusMessage = "固定条件で曲一覧とjacketを取得・検証しています。";
        NotifyOfficialSnapshotProperties();
        var snapshotPublished = false;
        try
        {
            var progress = new Progress<OfficialJacketSnapshotProgress>(value =>
            {
                officialSnapshotProgress = value;
                OnPropertyChanged(nameof(OfficialSnapshotProgressPercent));
                OnPropertyChanged(nameof(OfficialSnapshotProgressPercentDisplay));
                OnPropertyChanged(nameof(OfficialSnapshotProgressIsIndeterminate));
                OnPropertyChanged(nameof(OfficialSnapshotProgressDetailDisplay));
            });
            var result = await officialJacketSnapshotService.UpdateAsync(
                progress,
                cancellationToken,
                fullRefresh);
            snapshotPublished = true;
            officialSnapshotMetadata = result.Metadata;
            officialSnapshotOutcome = OfficialSnapshotOperationOutcome.Succeeded;
            if (projection is not null)
            {
                try
                {
                    OperationState = CollectorOperationState.ReloadingProjection;
                    StatusTitle = "公式ジャケット情報更新後の再読込中";
                    StatusMessage = "固定snapshotと既存projectionを再読込しています。";
                    await LoadProjectionCoreAsync(cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    SetOfficialSnapshotPostPublishFailure(
                        "公式ジャケット情報更新完了・projection再読込取消",
                        "公式ジャケット情報は更新済みですが、表示の再読込を取り消しました。");
                    throw;
                }
                catch (Exception)
                {
                    SetOfficialSnapshotPostPublishFailure(
                        "公式ジャケット情報更新完了・projection再読込失敗",
                        "公式ジャケット情報は更新済みですが、表示を再読込できませんでした。");
                    throw;
                }
            }
            var breakdown = result.Metadata.FetchedImageCount is int fetched
                && result.Metadata.ReusedImageCount is int reused
                ? $"新規取得 {fetched:N0} 画像 / 既存再利用 {reused:N0} 画像"
                : "新規取得・既存再利用の内訳なし（旧形式）";
            officialSnapshotLastResult =
                "公式ジャケット情報を更新しました。\n"
                + $"更新日時: {OfficialSnapshotUpdatedAtDisplay}\n"
                + $"{OfficialSnapshotSongCountDisplay} / "
                + $"{OfficialSnapshotStoredImageCountDisplay}\n"
                + $"{breakdown}\n"
                + $"固定配置先: {OfficialSnapshotPathDisplay}";
            lastOperationResult = officialSnapshotLastResult;
            StatusTitle = "公式ジャケット情報更新完了";
            StatusMessage =
                $"公式ジャケット情報 {OfficialSnapshotSongCountDisplay} / "
                + $"{OfficialSnapshotStoredImageCountDisplay} を再読込しました。{breakdown}";
            OperationState = projection is null
                ? CollectorOperationState.NoMaster
                : CollectorOperationState.Ready;
            OnPropertyChanged(nameof(LastOperationResultDisplay));
            NotifyOfficialSnapshotProperties();
        }
        catch (OperationCanceledException)
        {
            if (snapshotPublished)
            {
                throw;
            }
            officialSnapshotOutcome = OfficialSnapshotOperationOutcome.Canceled;
            officialSnapshotLastResult =
                "公式ジャケット情報の取得をキャンセルしました。\n"
                + "既存の公式ジャケット情報は維持されています。\n"
                + "途中データは完成済み情報として使用しません。";
            lastOperationResult = officialSnapshotLastResult;
            StatusTitle = "公式ジャケット情報更新取消";
            StatusMessage = "既存の公式ジャケット情報は変更していません。";
            OperationState = projection is null
                ? CollectorOperationState.NoMaster
                : CollectorOperationState.Ready;
            OnPropertyChanged(nameof(LastOperationResultDisplay));
            NotifyOfficialSnapshotProperties();
            throw;
        }
        catch (Exception exception)
        {
            if (snapshotPublished)
            {
                throw;
            }
            officialSnapshotOutcome = OfficialSnapshotOperationOutcome.Failed;
            var failureMessage = exception is OfficialJacketSnapshotUpdateException
                ? exception.Message
                : "取得処理を完了できませんでした。";
            officialSnapshotLastResult =
                "公式ジャケット情報の更新に失敗しました。\n"
                + failureMessage + "\n"
                + "既存の公式ジャケット情報は維持されています。";
            lastOperationResult = officialSnapshotLastResult;
            StatusTitle = "公式ジャケット情報更新失敗";
            StatusMessage = failureMessage;
            OperationState = CollectorOperationState.Failed;
            OnPropertyChanged(nameof(LastOperationResultDisplay));
            NotifyOfficialSnapshotProperties();
            throw;
        }
        finally
        {
            officialSnapshotProgress = null;
            IsBusy = false;
            NotifyOfficialSnapshotProperties();
        }
    }

    private void SetOfficialSnapshotPostPublishFailure(
        string statusTitle,
        string statusMessage)
    {
        MarkProjectionStale();
        OperationState = CollectorOperationState.Failed;
        StatusTitle = statusTitle;
        StatusMessage = statusMessage;
        officialSnapshotLastResult =
            "公式ジャケット情報を更新しましたが、表示を再読込できませんでした。";
        lastOperationResult = officialSnapshotLastResult;
        OnPropertyChanged(nameof(LastOperationResultDisplay));
        NotifyOfficialSnapshotProperties();
    }

    public Task StartObservationSessionAsync(
        WindowCandidate candidate,
        CancellationToken cancellationToken = default)
    {
        if ((!CanStartCollection && !collectionStarting) || Observation is null || projection is null)
        {
            throw new InvalidOperationException(
                "master/catalogを先に読み込み、DDR GPを検出してください。");
        }
        InvalidateReleaseVerification();
        return Observation.StartSessionAsync(
            projection.Master,
            projection.Catalog,
            candidate,
            fixedDatabasePaths.MasterPath,
            fixedDatabasePaths.CatalogPath,
            cancellationToken);
    }

    public Task ResumeObservationSessionAsync(
        WindowCandidate candidate,
        CancellationToken cancellationToken = default)
    {
        if ((!CanStartCollection && !collectionStarting) || Observation is null || projection is null)
        {
            throw new InvalidOperationException(
                "master/catalogを先に読み込み、DDR GPを検出してください。");
        }
        InvalidateReleaseVerification();
        return Observation.ResumeSessionAsync(
            projection.Master,
            projection.Catalog,
            candidate,
            fixedDatabasePaths.MasterPath,
            fixedDatabasePaths.CatalogPath,
            cancellationToken);
    }

    public Task StopObservationSessionAsync(CancellationToken cancellationToken = default) =>
        Observation?.StopAsync(cancellationToken) ?? Task.CompletedTask;

    public async Task FinalizeObservationSessionAsync(
        CancellationToken cancellationToken = default)
    {
        if (Observation is null)
        {
            return;
        }
        if (IsBusy)
        {
            throw new InvalidOperationException("別の処理を実行中です。");
        }
        IsBusy = true;
        InvalidateReleaseVerification();
        OperationState = CollectorOperationState.FinalizingCollection;
        StatusTitle = "収集終了・catalog retry中";
        StatusMessage = "開始済みframe/保存処理をdrainしてpending observationをretryしています。";
        CatalogRetrySummary? summary = null;
        Exception? stopFailure = null;
        try
        {
            summary = await Observation.FinalizeCatalogAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            stopFailure = exception;
        }

        var projectionReloadMessage = "未実施";
        var projectionReloaded = false;
        var saved = summary?.SavedObservationCount > 0 || summary?.CatalogCreatedCount > 0
            || summary?.AutoConfirmedCount > 0;
        if (stopFailure is OperationCanceledException stopCancellation)
        {
            MarkProjectionStale(saved);
            projectionReloadMessage = $"未実施（停止取消: {stopCancellation.Message}）";
        }
        else
        {
            try
            {
                OperationState = CollectorOperationState.ReloadingProjection;
                await LoadProjectionCoreAsync(cancellationToken);
                projectionReloaded = true;
                projectionReloadMessage = "成功";
            }
            catch (OperationCanceledException exception)
            {
                MarkProjectionStale(saved);
                projectionReloadMessage = $"取消: {exception.Message}";
            }
            catch (Exception exception)
            {
                MarkProjectionStale(saved);
                projectionReloadMessage = $"失敗: {exception.Message}";
            }
        }

        try
        {
            collectionEndResult = FormatCollectionEndResult(
                summary,
                stopFailure,
                projectionReloaded);
            lastOperationResult = collectionEndResult;
            OnPropertyChanged(nameof(CollectionEndResultDisplay));
            OnPropertyChanged(nameof(CaptureNotice));
            OnPropertyChanged(nameof(LastOperationResultDisplay));
            if (stopFailure is not null)
            {
                OperationState = CollectorOperationState.Failed;
                StatusTitle = "収集終了・停止処理失敗";
                StatusMessage =
                    $"停止/checkpoint処理: {stopFailure.Message} / projection再読込: "
                    + projectionReloadMessage;
            }
            else if (summary?.IsRejected == true)
            {
                OperationState = projectionReloaded
                    ? CollectorOperationState.Ready
                    : CollectorOperationState.Failed;
                StatusTitle = projectionReloaded
                    ? "収集終了・catalog retry拒否"
                    : "収集終了・catalog retry拒否/projection再読込失敗";
                StatusMessage =
                    $"catalog retry: {summary.DisplayMessage} / projection再読込: "
                    + projectionReloadMessage;
            }
            else
            {
                OperationState = projectionReloaded
                    ? CollectorOperationState.Ready
                    : CollectorOperationState.Failed;
                StatusTitle = projectionReloaded
                    ? "収集終了・projection再読込完了"
                    : "収集終了・projection再読込失敗";
                StatusMessage =
                    $"catalog retry: {summary?.DisplayMessage ?? "結果なし"} / projection再読込: "
                    + projectionReloadMessage;
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task RetryCatalogSessionAsync(CancellationToken cancellationToken = default)
    {
        if (Observation is null || projection is null)
        {
            throw new InvalidOperationException(
                "master/catalogとprojectionを先に読み込んでください。");
        }
        if (!CanChangeCollectorData)
        {
            throw new InvalidOperationException("別の処理を実行中です。");
        }
        IsBusy = true;
        InvalidateReleaseVerification();
        OperationState = CollectorOperationState.RetryingCatalog;
        StatusTitle = "catalog retry中";
        StatusMessage = "指定sessionのcheckpoint/artifactを検証してcatalogへretryしています。";
        try
        {
            var summary = await Observation.RetryCatalogAsync(
                projection.Master,
                projection.Catalog,
                fixedDatabasePaths.MasterPath,
                fixedDatabasePaths.CatalogPath,
                cancellationToken);
            try
            {
                OperationState = CollectorOperationState.ReloadingProjection;
                await LoadProjectionCoreAsync(cancellationToken);
                OperationState = CollectorOperationState.Ready;
                StatusTitle = "catalog retry・projection再読込完了";
                StatusMessage =
                    $"catalog retry: {summary.DisplayMessage} / projection再読込: 成功";
            }
            catch (OperationCanceledException exception)
            {
                MarkProjectionStale(summary.SavedObservationCount > 0 || summary.CatalogCreatedCount > 0);
                OperationState = CollectorOperationState.Failed;
                StatusTitle = "catalog retry・projection再読込取消";
                StatusMessage =
                    $"catalog retry: {summary.DisplayMessage} / projection再読込: 取消: {exception.Message}";
                throw;
            }
            catch (Exception exception)
            {
                MarkProjectionStale(summary.SavedObservationCount > 0 || summary.CatalogCreatedCount > 0);
                OperationState = CollectorOperationState.Failed;
                StatusTitle = "catalog retry・projection再読込失敗";
                StatusMessage =
                    $"catalog retry: {summary.DisplayMessage} / projection再読込: 失敗: {exception.Message}";
                throw;
            }
        }
        catch (Exception exception) when (StatusTitle == "catalog retry中")
        {
            OperationState = CollectorOperationState.Failed;
            StatusTitle = "catalog retry失敗";
            StatusMessage = exception.Message;
            throw;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void RebuildFilterOptions()
    {
        ReasonOptions.Clear();
        ReasonOptions.Add("all");
        foreach (var reason in projection!.Songs.Select(song => song.Reason)
                     .Concat(projection.ReviewReferences.Select(reference => reference.Reason))
                     .Where(reason => !string.IsNullOrEmpty(reason))
                     .Distinct(StringComparer.Ordinal)
                     .Order(StringComparer.Ordinal))
        {
            ReasonOptions.Add(reason);
        }
        SelectedCoverageStatus = "all";
        SelectedReason = "all";
        CandidateClassificationOptions.Clear();
        CandidateClassificationOptions.Add("all");
        foreach (var classification in projection.ReviewReferences
                     .Select(reference => reference.CandidateEvaluation.Classification)
                     .Distinct(StringComparer.Ordinal)
                     .Order(StringComparer.Ordinal))
        {
            CandidateClassificationOptions.Add(classification);
        }
        SelectedCandidateClassification = "all";
    }

    private void ApplyFilters()
    {
        if (projection is null)
        {
            return;
        }
        var selectedCollectionSongId = selectedCollectionSong?.SongId;
        var statusBySong = projection.ResultTextFeatures.Songs.ToDictionary(
            item => item.SongId, item => item.Status, StringComparer.Ordinal);
        Songs.Clear();
        foreach (var song in projection.Songs.Where(
                     song => (SelectedCoverageStatus == "all" || song.CoverageStatus == SelectedCoverageStatus)
                         && (SelectedReason == "all" || song.Reason == SelectedReason)
                         && (librarySearch.Trim().Length == 0 || SongSearchRank(song, librarySearch.Trim()) is not null)))
        {
            song.ResultTextStatus = statusBySong.GetValueOrDefault(song.SongId, "—");
            if (LibraryResultTextFilter == "complete" && song.ResultTextStatus != "complete"
                || LibraryResultTextFilter == "missing" && song.ResultTextStatus == "complete")
            {
                continue;
            }
            Songs.Add(song);
        }
        SelectedCollectionSong = selectedCollectionSongId is null
            ? null
            : Songs.FirstOrDefault(song => song.SongId == selectedCollectionSongId);
        ReviewReferences.Clear();
        foreach (var reference in projection.ReviewReferences.Where(
                     reference => (SelectedCoverageStatus == "all" || reference.ReviewStatus == SelectedCoverageStatus)
                         && (SelectedReason == "all" || reference.Reason == SelectedReason)
                         && (SelectedCandidateClassification == "all"
                             || reference.CandidateEvaluation.Classification == SelectedCandidateClassification))
                     .OrderBy(reference => reference.CandidateEvaluation.Classification, StringComparer.Ordinal)
                     .ThenBy(reference => reference.CandidateEvaluation.ObservationId, StringComparer.Ordinal))
        {
            ReviewReferences.Add(reference);
        }
    }

    private void ApplyCollectionReferenceDetails()
    {
        var selectedReferenceId = selectedCollectionReference?.ReferenceId;
        CollectionReferenceDetails.Clear();
        if (projection is not null && selectedCollectionSong is not null)
        {
            foreach (var reference in projection.ReviewReferences
                         .Where(reference => reference.CurrentSongId == selectedCollectionSong.SongId)
                         .OrderByDescending(reference => reference.ProcessedAt, StringComparer.Ordinal)
                         .ThenBy(reference => reference.ReferenceId, StringComparer.Ordinal))
            {
                CollectionReferenceDetails.Add(reference);
            }
        }
        SelectedCollectionReference = selectedReferenceId is null
            ? CollectionReferenceDetails.FirstOrDefault()
            : CollectionReferenceDetails.FirstOrDefault(
                reference => reference.ReferenceId == selectedReferenceId);
        OnPropertyChanged(nameof(SelectedCollectionSongDisplay));
        OnPropertyChanged(nameof(SelectedCollectionReferenceDisplay));
        NotifyOperationDisplayProperties();
    }

    private void ApplyManualReviewRows(
        IReadOnlyDictionary<string, ManualReviewDraftRow>? pending = null,
        IReadOnlyDictionary<string, ReviewedManualReviewRow>? pendingReviewed = null)
    {
        UnsubscribeManualReviewRows();
        ManualReviewRows.Clear();
        ReviewedManualReviewRows.Clear();
        SelectedManualReviewRow = null;
        SelectedReviewedManualReviewRow = null;
        if (projection is null)
        {
            NotifyManualReviewCounts();
            return;
        }

        var songsById = projection.Songs.ToDictionary(song => song.SongId, StringComparer.Ordinal);
        foreach (var reference in projection.ReviewReferences
                     .Where(IsUnreflectedReviewTarget)
                     .OrderBy(reference => reference.CandidateEvaluation.ObservationId, StringComparer.Ordinal)
                     .ThenBy(reference => reference.ReferenceId, StringComparer.Ordinal))
        {
            var observationId = reference.CandidateEvaluation.ObservationId;
            manualReviewDrafts.TryGetValue(observationId, out var draft);
            var cached = pending?.GetValueOrDefault(reference.ReferenceId);
            var row = cached is not null && SameReviewState(cached.Reference, reference)
                ? cached : new ManualReviewDraftRow(reference, draft, songsById);
            row.Reference = reference;
            row.PropertyChanged += ManualReviewRow_PropertyChanged;
            ManualReviewRows.Add(row);
        }
        foreach (var reference in projection.ReviewReferences
                     .Where(IsReviewedManualReviewTarget)
                     .OrderBy(reference => reference.ProcessedAt, StringComparer.Ordinal)
                     .ThenBy(reference => reference.CandidateEvaluation.ObservationId, StringComparer.Ordinal)
                     .ThenBy(reference => reference.ReferenceId, StringComparer.Ordinal))
        {
            var observationId = reference.CandidateEvaluation.ObservationId;
            manualReviewDrafts.TryGetValue(observationId, out var draft);
            var cached = pendingReviewed?.GetValueOrDefault(reference.ReferenceId);
            var row = cached is not null && SameReviewState(cached.Reference, reference)
                ? cached : new ReviewedManualReviewRow(reference, draft, songsById);
            row.Reference = reference;
            ReviewedManualReviewRows.Add(row);
        }
        NotifyManualReviewCounts();
        RebuildAiLanes();
    }

    private static bool IsUnreflectedReviewTarget(ReviewReference reference) =>
        reference.StoredStatus is not ("auto_confirmed" or "manual_confirmed" or "rejected");

    private static bool SameReviewState(ReviewReference before, ReviewReference after) =>
        before.CandidateEvaluation.ObservationId == after.CandidateEvaluation.ObservationId
        && before.Revision == after.Revision && before.StoredStatus == after.StoredStatus
        && before.CurrentSongId == after.CurrentSongId && before.Notes == after.Notes;

    private static bool IsReviewedManualReviewTarget(ReviewReference reference) =>
        reference.CurrentStatus is "auto_confirmed" or "manual_confirmed" or "rejected";

    private void ManualReviewRow_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ManualReviewDraftRow.IsSaved)
            or nameof(ManualReviewDraftRow.Status))
        {
            NotifyManualReviewCounts();
            if (AiGateRows.Any(row => row.Draft.ShouldPersistDraft))
            {
                RebuildAiLanes();
            }
        }
    }

    private int CountManualReviewRows(string status) =>
        ManualReviewRows.Count(row => row.Status == status);

    private void NotifyManualReviewCounts()
    {
        OnPropertyChanged(nameof(ManualReviewUnreviewedCount));
        OnPropertyChanged(nameof(ManualReviewConfirmedCount));
        OnPropertyChanged(nameof(ManualReviewRejectedCount));
        OnPropertyChanged(nameof(ManualReviewHoldCount));
        OnPropertyChanged(nameof(ReviewPendingCountDisplay));
        OnPropertyChanged(nameof(ReviewPendingSongCountDisplay));
        OnPropertyChanged(nameof(CollectionSummaryDisplay));
        OnPropertyChanged(nameof(CanEvaluateAiReview));
    }

    private void UnsubscribeManualReviewRows()
    {
        foreach (var row in ManualReviewRows)
        {
            row.PropertyChanged -= ManualReviewRow_PropertyChanged;
        }
    }

    private void ApplySongSearch()
    {
        SongChoices.Clear();
        if (projection is null)
        {
            return;
        }
        var query = SongSearch.Trim();
        foreach (var song in projection.Songs
                     .Select(song => (Song: song, Rank: SongSearchRank(song, query)))
                     .Where(item => item.Rank is not null)
                     .OrderBy(item => item.Rank)
                     .ThenBy(item => item.Song.Title, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(item => item.Song.SongId, StringComparer.Ordinal))
        {
            SongChoices.Add(song.Song);
        }
    }

    private static int? SongSearchRank(ProjectionSong song, string query)
    {
        if (query.Length == 0)
        {
            return 0;
        }
        if (string.Equals(song.Title, query, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }
        if (song.Aliases.Any(alias =>
                string.Equals(alias, query, StringComparison.OrdinalIgnoreCase)))
        {
            return 1;
        }
        if (song.Title.StartsWith(query, StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }
        if (song.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return 3;
        }
        if (song.Artist.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return 4;
        }
        if (song.SongId.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return 5;
        }
        return null;
    }

    private void NotifyProjectionProperties()
    {
        NotifyReleaseVerification();
        RefreshNearJackets();
        OnPropertyChanged(nameof(MasterVersion));
        OnPropertyChanged(nameof(CurrentMasterPath));
        OnPropertyChanged(nameof(CurrentCatalogPath));
        OnPropertyChanged(nameof(MasterSourceHash));
        OnPropertyChanged(nameof(MasterCounts));
        OnPropertyChanged(nameof(CatalogIdentity));
        OnPropertyChanged(nameof(CatalogSchema));
        OnPropertyChanged(nameof(CoverageSummary));
        OnPropertyChanged(nameof(OrphanSummary));
        OnPropertyChanged(nameof(MasterUpdatedAtDisplay));
        OnPropertyChanged(nameof(MasterUpdatedAtLongDisplay));
        OnPropertyChanged(nameof(MasterHeaderDisplay));
        OnPropertyChanged(nameof(CatalogHeaderDisplay));
        OnPropertyChanged(nameof(MasterSongCountDisplay));
        OnPropertyChanged(nameof(GrandPrixSongCountDisplay));
        OnPropertyChanged(nameof(UpdateRailStatus));
        OnPropertyChanged(nameof(MasterChartCountDisplay));
        OnPropertyChanged(nameof(CollectedCountDisplay));
        OnPropertyChanged(nameof(ReviewPendingSongCountDisplay));
        OnPropertyChanged(nameof(UncollectedCountDisplay));
        OnPropertyChanged(nameof(UnresolvedCountDisplay));
        OnPropertyChanged(nameof(OrphanedCountDisplay));
        OnPropertyChanged(nameof(CatalogCoverageDisplay));
        OnPropertyChanged(nameof(CollectionSummaryDisplay));
        OnPropertyChanged(nameof(CollectionOrphanSummaryDisplay));
        OnPropertyChanged(nameof(SelectedCollectionSongDisplay));
        OnPropertyChanged(nameof(SelectedCollectionReferenceDisplay));
        NotifyOperationDisplayProperties();
    }

    private void NotifyOfficialSnapshotProperties()
    {
        OnPropertyChanged(nameof(OfficialSnapshotHeaderDisplay));
        OnPropertyChanged(nameof(UpdateRailStatus));
        OnPropertyChanged(nameof(OfficialSnapshotUpdatedAtDisplay));
        OnPropertyChanged(nameof(OfficialSnapshotSongCountDisplay));
        OnPropertyChanged(nameof(OfficialSnapshotStoredImageCountDisplay));
        OnPropertyChanged(nameof(OfficialSnapshotPathDisplay));
        OnPropertyChanged(nameof(OfficialSnapshotUserStatusDisplay));
        OnPropertyChanged(nameof(OfficialSnapshotProgressPercent));
        OnPropertyChanged(nameof(OfficialSnapshotProgressPercentDisplay));
        OnPropertyChanged(nameof(OfficialSnapshotProgressIsIndeterminate));
        OnPropertyChanged(nameof(OfficialSnapshotProgressDetailDisplay));
        OnPropertyChanged(nameof(OfficialSnapshotLastResultDisplay));
        NotifyOperationDisplayProperties();
    }

    private void ClearProjection()
    {
        if (ReleaseState != ReleaseVerificationState.NotRun)
        {
            InvalidateReleaseVerification("入力を確認できませんでした。状態を再取得してから検証してください。");
        }
        projection = null;
        SetAiSuggestions(null);
        masterSummary = null;
        Songs.Clear();
        ReviewReferences.Clear();
        CollectionReferenceDetails.Clear();
        UnsubscribeManualReviewRows();
        ManualReviewRows.Clear();
        ReviewedManualReviewRows.Clear();
        SongChoices.Clear();
        SelectedReference = null;
        SelectedSong = null;
        SelectedCollectionSong = null;
        SelectedCollectionReference = null;
        SelectedManualReviewRow = null;
        SelectedReviewedManualReviewRow = null;
        manualReviewDrafts.Clear();
        ReasonOptions.Clear();
        ReasonOptions.Add("all");
        CandidateClassificationOptions.Clear();
        CandidateClassificationOptions.Add("all");
        SelectedCoverageStatus = "all";
        SelectedReason = "all";
        SelectedCandidateClassification = "all";
        NotifyManualReviewCounts();
        NotifyProjectionProperties();
    }

    private void DeleteCreatedCatalog(bool catalogCreated)
    {
        if (catalogCreated && File.Exists(fixedDatabasePaths.CatalogPath))
        {
            File.Delete(fixedDatabasePaths.CatalogPath);
        }
    }

    private static ICatalogInitializationService CreateCatalogInitializer(
        CollectorDatabasePaths? paths)
    {
        var resolved = paths ?? CollectorDatabasePaths.Resolve();
        return new CatalogInitializationService(
            new ProcessRunner(),
            resolved.RepositoryRoot,
            resolved.CatalogPath,
            resolved.MasterPath);
    }

    private static string FormatSummary(MasterSummary summary) =>
        $"version={summary.MasterVersion}, hash={summary.SourceHash}, songs={summary.SongCount}, charts={summary.ChartCount}, GP={summary.GrandPrixSongCount}";

    private int CountCoverage(string status) => projection?.Coverage.StatusCounts.GetValueOrDefault(status) ?? 0;

    internal static string FormatLocalTimestamp(string? value, string format)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            return "—";
        }
        return parsed.ToLocalTime().ToString(format, CultureInfo.InvariantCulture);
    }

    private static string FormatCollectionEndResult(
        CatalogRetrySummary? summary,
        Exception? stopFailure,
        bool projectionReloaded)
    {
        var display = summary is null
            ? "収集を終了できませんでした。結果を取得できませんでした。"
            : "収集を終了しました。\n"
                + $"保存済み: {summary.SavedObservationCount} / "
                + $"ジャケット新規登録: {summary.CatalogCreatedCount} / "
                + $"登録済み: {summary.CatalogExistingCount} / "
                + $"反映失敗: {summary.CatalogFailureCount} / "
                + $"保留中: {summary.PendingObservationCount}";

        if (stopFailure is not null || summary?.IsRejected == true)
        {
            display += "\n収集結果を確定できませんでした。ログを確認してください。";
        }
        if (!projectionReloaded)
        {
            display += "\n表示の更新に失敗しました。ログを確認してください。";
        }
        return display;
    }

    private void ChildViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if ((ReferenceEquals(sender, Observation) && e.PropertyName == nameof(JacketObservationViewModel.CollectionStateMessage))
            || (ReferenceEquals(sender, WindowCapture) && e.PropertyName == nameof(WindowCaptureViewModel.CandidateStatus)))
        {
            OnPropertyChanged(nameof(CaptureNotice));
        }
        if (ReferenceEquals(sender, Observation) && e.PropertyName == nameof(JacketObservationViewModel.CollectionAcceptedCount))
        {
            OnPropertyChanged(nameof(CollectionProgressMaximum));
        }
        if (ReferenceEquals(sender, Observation)
            && e.PropertyName is nameof(JacketObservationViewModel.CanAdopt)
                or nameof(JacketObservationViewModel.CanConfigureAutoSave))
        {
            NotifyCollectionControls();
        }
        var collectionStateChanged =
            (ReferenceEquals(sender, WindowCapture)
                && (e.PropertyName is nameof(WindowCaptureViewModel.IsDetecting)
                    or nameof(WindowCaptureViewModel.Lifecycle)
                    or nameof(WindowCaptureViewModel.SelectedCandidate)))
            || (ReferenceEquals(sender, Observation)
                && e.PropertyName is nameof(JacketObservationViewModel.IsActive));
        if (!collectionStateChanged)
        {
            return;
        }

        if (!IsBusy)
        {
            if (Observation?.IsActive == true
                || WindowCapture?.Lifecycle.State is CaptureLifecycleState.Starting
                    or CaptureLifecycleState.Capturing)
            {
                OperationState = CollectorOperationState.Collecting;
            }
            else if (OperationState == CollectorOperationState.Collecting)
            {
                OperationState = projection is null
                    ? CollectorOperationState.NoMaster
                    : CollectorOperationState.Ready;
            }
        }
        NotifyOperationDisplayProperties();
    }

    private void NotifyOperationDisplayProperties()
    {
        NotifyReleaseGate();
        OnPropertyChanged(nameof(OperationStateDisplay));
        OnPropertyChanged(nameof(UpdateRailStatus));
        OnPropertyChanged(nameof(CaptureStatus));
        OnPropertyChanged(nameof(CaptureNotice));
        OnPropertyChanged(nameof(IsLiveCollection));
        OnPropertyChanged(nameof(CollectionProgressMaximum));
        OnPropertyChanged(nameof(CollectionProgressHint));
        OnPropertyChanged(nameof(MasterUserStatusDisplay));
        OnPropertyChanged(nameof(CatalogUserStatusDisplay));
        OnPropertyChanged(nameof(CanUpdateMaster));
        OnPropertyChanged(nameof(CanRegisterUnregisteredSongs));
        OnPropertyChanged(nameof(CanUpdateOfficialSnapshot));
        OnPropertyChanged(nameof(CanStartCollection));
        OnPropertyChanged(nameof(CanStartSelectedCollection));
        OnPropertyChanged(nameof(UncollectedSongs));
        OnPropertyChanged(nameof(CanStopCollection));
        NotifyCollectionControls();
        OnPropertyChanged(nameof(CanUseManualReviewActions));
        OnPropertyChanged(nameof(CanApplyAiGateRows));
        OnPropertyChanged(nameof(CanDeleteSelectedCollectionReference));
        OnPropertyChanged(nameof(CanChangeCollectorData));
        OnPropertyChanged(nameof(CanStartExclusiveOperation));
        OnPropertyChanged(nameof(CanReloadAfterWrite));
        OnPropertyChanged(nameof(ProjectionFreshnessDisplay));
        OnPropertyChanged(nameof(CanEvaluateAiReview));
        OnPropertyChanged(nameof(CanCancelMaster));
        OnPropertyChanged(nameof(IsOfficialSnapshotUpdating));
        OnPropertyChanged(nameof(CanCancelOfficialSnapshot));
        OnPropertyChanged(nameof(OfficialSnapshotUserStatusDisplay));
        NotifyResultControls();
    }

    private void NotifyCollectionControls()
    {
        OnPropertyChanged(nameof(CanSaveCapturedObservation));
        OnPropertyChanged(nameof(CanConfigureCollectionAutoSave));
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
