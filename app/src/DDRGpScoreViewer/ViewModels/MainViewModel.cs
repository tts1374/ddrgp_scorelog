using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DDRGpScoreViewer;
using DDRGpScoreViewer.Capture;
using DDRGpScoreViewer.Data;
using DDRGpScoreViewer.Diagnostics;
using DDRGpScoreViewer.Models;
using DDRGpScoreViewer.Runtime;
using DDRGpScoreViewer.Updates;
using DDRGpScoreViewer.WebBestSync;
using DDRGpScoreViewer.WebIdentity;

namespace DDRGpScoreViewer.ViewModels;

public sealed class MainViewModel : INotifyPropertyChanged
{
    private const int ChartBestPageSize = 50;
    private const int RecentPlayPageSize = ScoreViewerRepository.RecentPlayPageSize;
    private const int ChartDetailHistoryPageSize = ScoreViewerRepository.ChartDetailHistoryPageSize;
    public const string BestSortScoreDescending = "score_desc";
    public const string BestSortScoreAscending = "score_asc";
    public const string BestSortTitleAscending = "title_asc";
    public const string BestSortLevelAscending = "level_asc";
    public const string BestSortLastPlayedDescending = "last_played_desc";
    public const string BestSortPlayCountDescending = "play_count_desc";
    public const string ChartDetailAllPlaysMode = "all_plays";
    public const string ChartDetailBestProgressionMode = "best_progression";
    internal static readonly TimeSpan DefaultUnresolvedNotificationDisplayDuration =
        TimeSpan.FromSeconds(3);

    private readonly ScoreViewerRepository repository;
    private readonly ReleaseLog? releaseLog;
    private readonly IPersonalScoreDbWorkflowRunner? workflowRunner;
    private readonly ISingleFrameCaptureService? captureService;
    private readonly IContinuousCaptureService? continuousCaptureService;
    private readonly ILiveMonitoringCaptureService? liveMonitoringService;
    private readonly ICaptureSaveWorkflowRunner? captureSaveWorkflowRunner;
    private readonly IViewerPathStore? pathStore;
    private readonly IUserSettingsStore userSettingsStore;
    private readonly ViewerDatabasePaths defaultDatabasePaths;
    private readonly IScoreDatabaseInitializer scoreDatabaseInitializer;
    private readonly IDdrGpWindowEnumerator ddrGpWindowEnumerator;
    private readonly AutomaticMonitoringOptions automaticMonitoringOptions;
    private readonly SynchronizationContext? uiSynchronizationContext;
    private readonly IPersonalScoreDataBackupService personalScoreDataBackupService;
    private readonly IScreenshotImportService screenshotImportService;
    private WebBestSyncCoordinator? webBestSyncCoordinator;
    private WebPlayerIdentityService? webPlayerIdentityService;
    private readonly CancellationTokenSource webBestSyncCancellation = new();
    private Task? webBestSyncTask;
    private bool webAuthorizationBusy;
    private string webAuthorizationMessage = "";
    private PlayHistoryItem? selectedPlay;
    private ChartBestItem? selectedChartBest;
    private ChartBestItem? navigationChart;
    private NavigationOrigin backOrigin;
    private NavigationOrigin historyBackOrigin;
    private HomePlayItem? homeLatestPlay;
    private HomePlayItem? chartDetailLatestPlay;
    private HomePlayItem? chartDetailScoreBestPlay;
    private HomePlayItem? chartDetailExScoreBestPlay;
    private IReadOnlyList<HomePlayItem> chartDetailAllPlayPoints = [];
    private IReadOnlyList<HomePlayItem> chartDetailBestPlayPoints = [];
    private int chartDetailTotalCount;
    private int chartDetailFullComboCount;
    private string chartDetailGraphMode = ChartDetailAllPlaysMode;
    private IReadOnlyList<ChartBestItem> allChartBests = [];
    private IReadOnlyDictionary<string, IReadOnlyList<string>> titleSearchAliases =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
    private IReadOnlyList<LocalizedOption> bestVersionOptions =
        UserSettings.SupportedBestVersions
            .Select(version => new LocalizedOption(version, version))
            .ToArray();
    private string bestBrowseMode = UserSettings.DefaultBestBrowseMode;
    private string bestPlayStyleFilter = UserSettings.SinglePlayStyle;
    private string bestLevelFilter = UserSettings.DefaultBestLevel;
    private string bestSongQuery = "";
    private string bestVersionFilter = UserSettings.DefaultBestVersion;
    private string bestGoalFilter = UserSettings.DefaultBestGoal;
    private string bestSortFilter = BestSortScoreDescending;
    private int chartBestDisplayedCount;
    private int chartBestTotalCount;
    private int bestProgressTargetCount;
    private int bestProgressRecordedCount;
    private int bestProgressUnrecordedCount;
    private int bestProgressClearCount;
    private int bestProgressFullComboCount;
    private int bestProgressAaaCount;
    private int bestProgressAaBandCount;
    private string bestDifficultyFilter = "";
    private string bestPlayStatusFilter = "";
    private string bestRankFilter = "";
    private string bestClearFilter = "";
    private int totalPlayCount;
    private string lastSavedAt = "";
    private bool suppressBestBrowseStatePersistence;
    private HomeSummaryData homeTodaySummary = HomeSummaryData.Empty(DateTimeOffset.Now);
    private FlareSkillData flareSkillData = FlareSkillData.Empty;
    private string flareSkillPlayStyle = "SINGLE";
    private bool isFlareSkillAvailable;
    private string flareSkillUnavailableMessage = Localization.Get(
        "プレーデータと楽曲データを読み込むと算出できます。");
    private string statusTitle = Localization.Get("既定のDBを確認しています");
    private string statusMessage = Localization.Get(
        "現在の環境に対応する既定pathのDBを検証して、履歴と自己ベストを表示します。");
    private bool hasData;
    private string masterVersion = "—";
    private int bundledChartCount;
    private string dataManagementStatusMessage = "";
    private string saveStatusTitle = "";
    private string saveStatusMessage = "";
    private bool hasSaveStatus;
    private bool isSaving;
    private string captureStatusTitle = "";
    private string captureStatusMessage = "";
    private bool hasCaptureStatus;
    private readonly HashSet<string> unresolvedCaptureNotificationEventIds =
        new(StringComparer.Ordinal);
    private string unresolvedNotificationTitle = "";
    private string unresolvedNotificationMessage = "";
    private bool hasUnresolvedNotification;
    private long unresolvedNotificationGeneration;
    private bool isCapturing;
    private bool isContinuousCapturing;
    private bool isStoppingCapture;
    private TaskCompletionSource? continuousCaptureFinished;
#if DEBUG
    private TaskCompletionSource? singleCaptureFinished;
    private TaskCompletionSource? manualSaveFinished;
#endif
    private MonitoringState monitoringState = MonitoringState.Idle;
    private string monitoringTarget = "未選択";
    private string monitoringTargetSize = "—";
    private int monitoringFrameCount;
    private int monitoringSampledFrameCount;
    private int monitoringResultFrameCount;
    private int monitoringConfirmedCandidateCount;
    private int monitoringDiscardedFrameCount;
    private int monitoringPendingCandidateCount;
    private int monitoringCandidateQueueDropCount;
    private DateTimeOffset? monitoringStartedAtUtc;
    private DateTimeOffset? monitoringLatestEventAtUtc;
    private string monitoringReason = "—";
    private MonitoringResultSummary monitoringResults = MonitoringResultSummary.Empty;
    private bool isMonitoringStartPending;
    private bool applicationExitRequested;
    private string scoreDatabasePath = "—";
    private string masterDatabasePath = "—";
    private string catalogDatabasePath = "—";
    private MasterDatabaseInspection masterDatabaseInspection =
        MasterDatabaseInspection.Missing(
            string.Empty,
            "master DBがまだ検証されていません。現在の環境の既定pathを確認してください。");
    private JacketCatalogInspection jacketCatalogInspection =
        JacketCatalogInspection.Missing(
            string.Empty,
            "jacket参照catalogがまだ検証されていません。現在の環境の既定pathを確認してください。");
    private long monitoringSessionSequence;
    private long activeMonitoringSession;
    private CancellationTokenSource? monitoringCancellation;
    private CancellationTokenSource? monitoringStartCancellation;
    private TaskCompletionSource? monitoringStartFinished;
    private nint? activeMonitoringTargetHandle;
    private ILiveMonitoringCaptureService? activeLiveMonitoringService;
    private int monitoringOperationReserved;
    private CancellationTokenSource? automaticMonitoringCancellation;
    private Task? automaticMonitoringTask;
    private bool automaticMonitoringManuallyStopped;
    private bool automaticMonitoringBlocked;
    private string automaticMonitoringBlockReason = "—";
    private bool automaticMonitoringRequiresWindowGap;
    private bool automaticMonitoringWindowLossStopInProgress;
    private bool automaticMonitoringWaitingForUpdate;
    private bool referenceDataUpdateInProgress;
    private bool isSettingsPage;
    private bool isDataManagementPage;
    private bool isFlareSkillPage;
    private int personalDataOperationReserved;
    private bool startMonitoringOnLaunch = UserSettings.Defaults.StartMonitoringOnLaunch;
    private bool notifyUnresolvedResults = UserSettings.Defaults.NotifyUnresolvedResults;
    private string defaultPlayStyle = UserSettings.Defaults.DefaultPlayStyle;
    private string startupPage = UserSettings.Defaults.StartupPage;
    private bool appliedStartMonitoringOnLaunch = UserSettings.Defaults.StartMonitoringOnLaunch;
    private bool appliedNotifyUnresolvedResults = UserSettings.Defaults.NotifyUnresolvedResults;
    private string appliedDefaultPlayStyle = UserSettings.Defaults.DefaultPlayStyle;
    private string appliedStartupPage = UserSettings.Defaults.StartupPage;
    private string language = UserSettings.Defaults.Language;
    private string appliedLanguage = UserSettings.Defaults.Language;
    private string theme = UserSettings.Defaults.Theme;
    private string appliedTheme = UserSettings.Defaults.Theme;
    private string settingsStatusMessage = "";
    private readonly IApplicationUpdateService? applicationUpdateService;
    private string applicationUpdateStatusTitle = Localization.Get("アプリ更新");
    private string applicationUpdateStatusMessage = Localization.Get(
        "起動後にGitHub Releasesを確認します。");
    private string applicationUpdateVersion = "";
    private int applicationUpdateProgress;
    private bool hasApplicationUpdateStatus;
    private bool applicationUpdateAvailable;
    private bool applicationUpdateDownloaded;
    private int applicationUpdateOperationReserved;
    private ScreenshotImportState screenshotImportState = ScreenshotImportState.Idle;
    private int screenshotImportCompletedCount;
    private int screenshotImportTotalCount;
    private string screenshotImportCurrentFileName = "";
    private CancellationTokenSource? screenshotImportCancellation;
    private TaskCompletionSource? screenshotImportFinished;
    private bool webBestSyncEnabled;
    private bool webBestSyncEnabledDirty;
    private string webPlayerDisplayName = "Player";
    private string appliedWebPlayerDisplayName = "Player";
    private bool webPlayerDisplayNameDirty;
    private string webBestSyncStatusTitle = Localization.Get("連携停止中");
    private string webBestSyncStatusMessage = "";
    private string webBestSyncLastSuccessDisplay = Localization.Get("未同期");
    private string webBestSyncDetails = "";
    private string webBestSyncPendingDisplay = Localization.Format("未同期: {0:N0}譜面", 0);
    private WebBestSyncStatus webBestSyncStatus = WebBestSyncStatus.Disabled;
    private int webBestSyncPendingCount;
    private int webBestSyncUnknownChartCount;

    public MainViewModel(
        ScoreViewerRepository repository,
        IPersonalScoreDbWorkflowRunner? workflowRunner = null,
        ISingleFrameCaptureService? captureService = null,
        IContinuousCaptureService? continuousCaptureService = null,
        ICaptureSaveWorkflowRunner? captureSaveWorkflowRunner = null,
        IViewerPathStore? pathStore = null,
        ViewerDatabasePaths? defaultDatabasePaths = null,
        IScoreDatabaseInitializer? scoreDatabaseInitializer = null,
        IDdrGpWindowEnumerator? ddrGpWindowEnumerator = null,
        ILiveMonitoringCaptureService? liveMonitoringService = null,
        IApplicationUpdateService? applicationUpdateService = null,
        AutomaticMonitoringOptions? automaticMonitoringOptions = null,
        IUserSettingsStore? userSettingsStore = null,
        IPersonalScoreDataBackupService? personalScoreDataBackupService = null,
        IScreenshotImportService? screenshotImportService = null,
        ReleaseLog? releaseLog = null)
    {
        this.repository = repository;
        this.releaseLog = releaseLog;
        this.workflowRunner = workflowRunner;
        this.captureService = captureService;
        this.continuousCaptureService = continuousCaptureService;
        this.liveMonitoringService = liveMonitoringService;
        this.captureSaveWorkflowRunner = captureSaveWorkflowRunner;
        this.pathStore = pathStore;
        this.defaultDatabasePaths = defaultDatabasePaths ?? ViewerDatabasePaths.ResolveDefault();
        this.userSettingsStore = userSettingsStore ??
            new LocalUserSettingsStore(this.defaultDatabasePaths.UserSettingsPath);
        this.scoreDatabaseInitializer = scoreDatabaseInitializer ?? new PersonalScoreDbInitializer();
        this.ddrGpWindowEnumerator = ddrGpWindowEnumerator ?? new DdrGpWindowEnumerator();
        this.automaticMonitoringOptions = automaticMonitoringOptions ?? new AutomaticMonitoringOptions();
        this.automaticMonitoringOptions.Validate();
        this.applicationUpdateService = applicationUpdateService;
        this.personalScoreDataBackupService = personalScoreDataBackupService ??
            new PersonalScoreDataBackupService();
        this.screenshotImportService = screenshotImportService ??
            new AppOwnedScreenshotImportService();
        uiSynchronizationContext = SynchronizationContext.Current;
        scoreDatabasePath = this.defaultDatabasePaths.ScoreDatabasePath;
        masterDatabasePath = this.defaultDatabasePaths.MasterDatabasePath;
        catalogDatabasePath = this.defaultDatabasePaths.JacketCatalogDatabasePath;
    }

    internal void ConfigureWebBestSync(
        WebBestSyncCoordinator coordinator,
        WebPlayerIdentityService identityService,
        WebBestSyncSnapshot? initialState = null)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(identityService);
        if (webBestSyncCoordinator is not null)
        {
            throw new InvalidOperationException("Web Best sync is already configured.");
        }
        // Read before connecting Web operations; a failed store must remain disconnected.
        var state = initialState ?? coordinator.State;
        webBestSyncCoordinator = coordinator;
        webPlayerIdentityService = identityService;
        coordinator.StateChanged += ApplyWebBestSyncState;
        ApplyWebBestSyncState(state);
        try
        {
            var identity = identityService.LoadIdentity();
            var displayName = identity.DisplayName;
            if (!string.IsNullOrWhiteSpace(displayName))
            {
                ApplyWebPlayerDisplayName(displayName);
            }
            if (identityService.PendingAuthorization is { } pending)
            {
                WebAuthorizationMessage = Localization.Get("連携の結果を確認してください。保存済みの情報は保持しています。");
                if (pending.State == AppAuthorizationState.CredentialActivationPending)
                {
                    coordinator.SetEnabledAsync(false, CancellationToken.None).GetAwaiter().GetResult();
                }
            }
            if (identity.State == PlayerIdentityState.AuthInvalid)
            {
                ApplyWebAuthenticationInvalid();
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            InvalidDataException or CryptographicException or JsonException)
        {
            SettingsStatusMessage = Localization.Get(
                "Web Player情報を読み込めませんでした。ローカルの保存データは変更されていません。");
        }
        OnPropertyChanged(nameof(IsWebBestSyncAvailable));
        OnPropertyChanged(nameof(CanSyncWebBestsNow));
        OnPropertyChanged(nameof(CanDeletePublicBests));
        OnPropertyChanged(nameof(CanOpenPublicPlayerPage));
        NotifyWebAccountActions();
    }

    internal void ReportWebBestSyncUnavailable(string statePath, Exception exception)
    {
        WebBestSyncStatusTitle = Localization.Get("Web同期状態を読み込めません");
        WebBestSyncStatusMessage = Localization.Get(
            "Web送信を停止しています。履歴閲覧とローカル保存は利用できます。アプリを終了し、同期状態ファイルのアクセス権と保管状態を確認してから再起動してください。ファイルの削除・再作成は行わないでください。");
        WebBestSyncLastSuccessDisplay = Localization.Get("不明");
        WebBestSyncPendingDisplay = Localization.Get("未送信: 不明");
        WebBestSyncDetails = Localization.Format("同期状態ファイル: {0} / 理由: {1}", statePath, exception.Message);
    }

    internal Func<TimeSpan, Func<Task>, Task> UnresolvedNotificationScheduler { get; set; } =
        ScheduleUnresolvedNotificationAsync;

    internal AppProcessScoreWriteGate ScreenshotImportDbGate { get; set; } =
        AppProcessScoreWriteGate.Shared;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<ChartBestItem>? ChartBestSelectionRequested;
    public event EventHandler? ChartBestListReset;
    public event EventHandler? ChartDetailUpdated;
    public event Action<UnresolvedCaptureNotification>? UnresolvedCaptureNotificationRequested;
    public event Action<UnresolvedCaptureNotification>? UnresolvedCaptureDiagnosticRecorded;
    public event Action<CaptureSaveEventResult>? CaptureSaveDiagnosticRecorded;

    public ObservableCollection<PlayHistoryItem> Plays { get; } = [];
    public ObservableCollection<ChartBestItem> ChartBests { get; } = [];
    public ObservableCollection<HomePlayItem> HomeRecentPlays { get; } = [];
    public ObservableCollection<HomePlayItem> HomeBestUpdates { get; } = [];
    public ObservableCollection<HomePlayItem> ChartDetailHistory { get; } = [];
    public ObservableCollection<ScreenshotImportItemResult> ScreenshotImportResults { get; } = [];

    public IReadOnlyList<LocalizedOption> BestLevelOptions { get; } =
        [
            .. Enumerable.Range(1, 19).Select(level =>
                new LocalizedOption($"level_{level}", $"Lv.{level}")),
        ];

    public IReadOnlyList<LocalizedOption> BestSortOptions { get; } =
    [
        Localization.Option(BestSortScoreDescending, "スコアが高い順"),
        Localization.Option(BestSortScoreAscending, "スコアが低い順"),
        Localization.Option(BestSortTitleAscending, "曲名順"),
        Localization.Option(BestSortLevelAscending, "レベルが低い順"),
        Localization.Option(BestSortLastPlayedDescending, "最近プレーした順"),
        Localization.Option(BestSortPlayCountDescending, "プレー回数が多い順"),
    ];

    public IReadOnlyList<LocalizedOption> BestGoalOptions { get; } =
    [
        Localization.Option("AAA", "AAA"),
        Localization.Option("AA+", "AA+"),
        Localization.Option("AA", "AA"),
    ];

    public IReadOnlyList<LocalizedOption> BestDifficultyOptions { get; } = BestFilterOptions(
        ("BEGINNER", "BEGINNER"), ("BASIC", "BASIC"), ("DIFFICULT", "DIFFICULT"),
        ("EXPERT", "EXPERT"), ("CHALLENGE", "CHALLENGE"));

    public IReadOnlyList<LocalizedOption> BestPlayStatusOptions { get; } = BestFilterOptions(
        ("played", "記録あり"), ("unplayed", "未記録"));

    public IReadOnlyList<LocalizedOption> BestRankOptions { get; } = BestFilterOptions(
        ("AAA", "AAA"), ("AA", "AA帯"), ("A", "A以下"), ("belowAAA", "AAA未達成"));

    public IReadOnlyList<LocalizedOption> BestClearOptions { get; } = BestFilterOptions(
        ("CLEAR", "CLEAR以上"), ("FC", "FC以上"), ("PFC", "PFC以上"), ("MFC", "MFC"), ("FAILED", "FAILED"));

    private static IReadOnlyList<LocalizedOption> BestFilterOptions(params (string Code, string Label)[] options) =>
        [Localization.Option("", "すべて"), .. options.Select(option => Localization.Option(option.Code, option.Label))];

    public IReadOnlyList<LocalizedOption> StartupPageOptions { get; } =
        [
            Localization.Option(UserSettings.HomeStartupPage, "ホーム"),
            Localization.Option(UserSettings.BestStartupPage, "自己ベスト"),
            Localization.Option(UserSettings.HistoryStartupPage, "直近プレー履歴"),
        ];

    public IReadOnlyList<LocalizedOption> LanguageOptions { get; } =
        [
            Localization.Option(UserSettings.JapaneseLanguage, "日本語"),
            Localization.Option(UserSettings.EnglishLanguage, "英語"),
            Localization.Option(UserSettings.KoreanLanguage, "韓国語"),
        ];

    public IReadOnlyList<LocalizedOption> ThemeOptions { get; } =
        [
            Localization.Option(UserSettings.SystemTheme, "システム"),
            Localization.Option(UserSettings.LightTheme, "ライト"),
            Localization.Option(UserSettings.DarkTheme, "ダーク"),
        ];

    public bool IsWebBestSyncAvailable =>
        webBestSyncCoordinator is not null && webPlayerIdentityService is not null;

    public bool IsWebAuthorizationBusy => webAuthorizationBusy;
    public bool CanBeginWebAuthorization => IsWebBestSyncAvailable && !webAuthorizationBusy && !IsPersonalDataOperationBusy;
    public bool CanToggleWebSync => HasRegisteredWebIdentity && !webAuthorizationBusy && !IsPersonalDataOperationBusy;
    public bool CanReplaceWebBests => HasRegisteredWebIdentity && !webAuthorizationBusy &&
        !IsPersonalDataOperationBusy && !IsUpdateProcessing && !applicationExitRequested;
    public string WebSyncToggleLabel => Localization.Get(WebBestSyncEnabled ? "連携を停止する" : "連携を再開する");
    public System.Windows.Visibility GoogleConnectVisibility => webPlayerIdentityService?.GoogleLinked == false
        ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public System.Windows.Visibility GoogleUnlinkVisibility => webPlayerIdentityService?.GoogleLinked == true
        ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public System.Windows.Visibility GoogleSettingsVisibility => webPlayerIdentityService?.GoogleLinked is null
        ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public string WebAuthorizationMessage
    {
        get => webAuthorizationMessage;
        private set => SetProperty(ref webAuthorizationMessage, value);
    }
    public System.Windows.Visibility WebAccountConnectVisibility => HasRegisteredWebIdentity
        ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
    public System.Windows.Visibility WebRegisteredActionsVisibility => HasRegisteredWebIdentity
        ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public System.Windows.Visibility WebAuthorizationPendingVisibility
    {
        get
        {
            try
            {
                return webPlayerIdentityService?.PendingAuthorization is null
                    ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
            {
                return System.Windows.Visibility.Visible;
            }
        }
    }

    public bool WebBestSyncEnabled
    {
        get => webBestSyncEnabled;
        set
        {
            if (SetProperty(ref webBestSyncEnabled, value))
            {
                webBestSyncEnabledDirty =
                    webBestSyncCoordinator?.State.Enabled != value;
                SettingsStatusMessage = Localization.Get("変更内容は保存時に反映されます");
                OnPropertyChanged(nameof(CanSyncWebBestsNow));
            }
        }
    }

    public string WebPlayerDisplayName
    {
        get => webPlayerDisplayName;
        set
        {
            if (SetProperty(ref webPlayerDisplayName, value))
            {
                webPlayerDisplayNameDirty = !string.Equals(
                    value,
                    appliedWebPlayerDisplayName,
                    StringComparison.Ordinal);
                SettingsStatusMessage = Localization.Get("変更内容は保存時に反映されます");
            }
        }
    }

    public string WebBestSyncStatusTitle
    {
        get => webBestSyncStatusTitle;
        private set => SetProperty(ref webBestSyncStatusTitle, value);
    }

    public string WebBestSyncStatusMessage
    {
        get => webBestSyncStatusMessage;
        private set => SetProperty(ref webBestSyncStatusMessage, value);
    }

    public string WebBestSyncLastSuccessDisplay
    {
        get => webBestSyncLastSuccessDisplay;
        private set => SetProperty(ref webBestSyncLastSuccessDisplay, value);
    }

    public string WebBestSyncPendingDisplay
    {
        get => webBestSyncPendingDisplay;
        private set => SetProperty(ref webBestSyncPendingDisplay, value);
    }

    public string WebBestSyncDetails
    {
        get => webBestSyncDetails;
        private set => SetProperty(ref webBestSyncDetails, value);
    }

    public bool CanSyncWebBestsNow =>
        IsWebBestSyncAvailable &&
        HasRegisteredWebIdentity &&
        WebBestSyncEnabled &&
        webBestSyncStatus is not (
            WebBestSyncStatus.Syncing or
            WebBestSyncStatus.Reconciling or
            WebBestSyncStatus.AuthInvalid) &&
        !webAuthorizationBusy && !IsPersonalDataOperationBusy;

    public bool CanDeletePublicBests =>
        IsWebBestSyncAvailable &&
        HasRegisteredWebIdentity &&
        webBestSyncStatus is not (
            WebBestSyncStatus.Syncing or
            WebBestSyncStatus.Reconciling or
            WebBestSyncStatus.PublicBestsDeleted) && !webAuthorizationBusy && !IsPersonalDataOperationBusy;

    public bool CanOpenPublicPlayerPage => GetPublicPlayerId() is not null;

    internal string? GetPublicPlayerId()
    {
        var identity = LoadWebPlayerIdentity();
        return identity?.State is PlayerIdentityState.Registered or PlayerIdentityState.AuthInvalid
            ? identity.PublicPlayerId
            : null;
    }

    private WebPlayerIdentitySnapshot? LoadWebPlayerIdentity()
    {
        try
        {
            return webPlayerIdentityService?.LoadIdentity();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            InvalidDataException or CryptographicException or JsonException)
        {
            return null;
        }
    }

    public System.Windows.Visibility WebBestAuthActionVisibility =>
        LoadWebPlayerIdentity()?.State == PlayerIdentityState.AuthInvalid
            ? System.Windows.Visibility.Visible
            : System.Windows.Visibility.Collapsed;

    private bool HasRegisteredWebIdentity
    {
        get
        {
            try
            {
                return LoadWebPlayerIdentity()?.State == PlayerIdentityState.Registered &&
                    webPlayerIdentityService?.PendingAuthorization?.State != AppAuthorizationState.CredentialActivationPending;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                CryptographicException or JsonException)
            {
                return false;
            }
        }
    }

    public LocalizedOption? SelectedBestLevelOption
    {
        get => FindOption(BestLevelOptions, BestLevelFilter);
        set
        {
            if (value is not null)
            {
                BestLevelFilter = value.Code;
            }
        }
    }

    public LocalizedOption? SelectedBestVersionOption
    {
        get => FindOption(BestVersionOptions, BestVersionFilter);
        set
        {
            if (value is not null)
            {
                BestVersionFilter = value.Code;
            }
        }
    }

    public LocalizedOption? SelectedBestSortOption
    {
        get => FindOption(BestSortOptions, BestSortFilter);
        set
        {
            if (value is not null)
            {
                BestSortFilter = value.Code;
            }
        }
    }

    public LocalizedOption? SelectedBestGoalOption
    {
        get => FindOption(BestGoalOptions, BestGoalFilter);
        set
        {
            if (value is not null)
            {
                BestGoalFilter = value.Code;
            }
        }
    }

    public LocalizedOption? SelectedStartupPageOption
    {
        get => FindOption(StartupPageOptions, StartupPage);
        set
        {
            if (value is not null)
            {
                StartupPage = value.Code;
            }
        }
    }

    public LocalizedOption? SelectedLanguageOption
    {
        get => FindOption(LanguageOptions, Language);
        set
        {
            if (value is not null)
            {
                Language = value.Code;
            }
        }
    }

    public LocalizedOption? SelectedThemeOption
    {
        get => FindOption(ThemeOptions, Theme);
        set
        {
            if (value is not null)
            {
                Theme = value.Code;
            }
        }
    }

    public bool StartMonitoringOnLaunch
    {
        get => startMonitoringOnLaunch;
        set
        {
            if (SetProperty(ref startMonitoringOnLaunch, value))
            {
                SettingsStatusMessage = Localization.Get("変更内容は保存時に反映されます");
            }
        }
    }

    public bool NotifyUnresolvedResults
    {
        get => notifyUnresolvedResults;
        set
        {
            if (SetProperty(ref notifyUnresolvedResults, value))
            {
                SettingsStatusMessage = Localization.Get("変更内容は保存時に反映されます");
            }
        }
    }

    public string DefaultPlayStyle
    {
        get => defaultPlayStyle;
        set
        {
            if (UserSettings.IsValidPlayStyle(value))
            {
                if (SetProperty(ref defaultPlayStyle, value))
                {
                    SettingsStatusMessage = Localization.Get("変更内容は保存時に反映されます");
                }
            }
        }
    }

    public string StartupPage
    {
        get => startupPage;
        set
        {
            var normalized = UserSettings.NormalizeStartupPage(value);
            if (normalized is not null)
            {
                if (SetProperty(ref startupPage, normalized))
                {
                    OnPropertyChanged(nameof(SelectedStartupPageOption));
                    SettingsStatusMessage = Localization.Get("変更内容は保存時に反映されます");
                }
            }
        }
    }

    public string Language
    {
        get => language;
        set
        {
            var normalized = UserSettings.NormalizeLanguage(value);
            if (SetProperty(ref language, normalized))
            {
                OnPropertyChanged(nameof(SelectedLanguageOption));
                SettingsStatusMessage = Localization.Get("変更内容は保存時に反映されます");
            }
        }
    }

    public string Theme
    {
        get => theme;
        set
        {
            var normalized = UserSettings.NormalizeTheme(value);
            if (SetProperty(ref theme, normalized))
            {
                OnPropertyChanged(nameof(SelectedThemeOption));
                SettingsStatusMessage = Localization.Get("変更内容は保存時に反映されます");
            }
        }
    }

    public string SettingsStatusMessage
    {
        get => settingsStatusMessage;
        private set => SetProperty(ref settingsStatusMessage, value);
    }

    public IReadOnlyList<LocalizedOption> BestVersionOptions
    {
        get => bestVersionOptions;
        private set
        {
            if (SetProperty(ref bestVersionOptions, value))
            {
                OnPropertyChanged(nameof(SelectedBestVersionOption));
            }
        }
    }

    public PlayHistoryItem? SelectedPlay
    {
        get => selectedPlay;
        set => SetProperty(ref selectedPlay, value);
    }

    public ChartBestItem? SelectedChartBest
    {
        get => selectedChartBest;
        private set
        {
            if (!SetProperty(ref selectedChartBest, value))
            {
                return;
            }
            if (navigationChart is null)
            {
                RefreshChartDetail();
            }
        }
    }

    internal enum NavigationOrigin
    {
        None,
        Home,
        PersonalBests,
        PlayHistory,
    }

    internal NavigationOrigin BackOrigin
    {
        get => backOrigin;
        private set
        {
            if (SetProperty(ref backOrigin, value))
            {
                OnPropertyChanged(nameof(BackActionDisplay));
                OnPropertyChanged(nameof(BackActionVisibility));
            }
        }
    }

    public string BackActionDisplay => BackOrigin switch
    {
        NavigationOrigin.Home => Localization.Get("← ホームに戻る"),
        NavigationOrigin.PersonalBests => Localization.Get("← 自己ベストに戻る"),
        NavigationOrigin.PlayHistory => Localization.Get("← プレー履歴に戻る"),
        _ => "",
    };

    public System.Windows.Visibility BackActionVisibility =>
        BackOrigin == NavigationOrigin.None
            ? System.Windows.Visibility.Collapsed
            : System.Windows.Visibility.Visible;

    public ChartBestItem? ChartDetailChart => navigationChart ?? SelectedChartBest;

    public string ChartDetailGraphMode
    {
        get => chartDetailGraphMode;
        private set => SetProperty(ref chartDetailGraphMode, value);
    }

    public IReadOnlyList<HomePlayItem> ChartDetailGraphPlays =>
        ChartDetailGraphMode == ChartDetailBestProgressionMode
            ? chartDetailBestPlayPoints
            : chartDetailAllPlayPoints;

    public IReadOnlyList<HomePlayItem> ChartDetailAllPlayPoints => chartDetailAllPlayPoints;

    public IReadOnlyList<HomePlayItem> ChartDetailBestPlayPoints => chartDetailBestPlayPoints;

    public HomePlayItem? ChartDetailLatestPlay => chartDetailLatestPlay;

    public int ChartDetailDisplayedCount => ChartDetailHistory.Count;

    public int ChartDetailTotalCount => chartDetailTotalCount;

    public bool CanLoadMoreChartDetailHistory =>
        ChartDetailDisplayedCount < ChartDetailTotalCount;

    public System.Windows.Visibility ChartDetailLoadMoreVisibility =>
        CanLoadMoreChartDetailHistory
            ? System.Windows.Visibility.Visible
            : System.Windows.Visibility.Collapsed;

    public string ChartDetailHistoryLoadMoreHintDisplay =>
        Localization.Format("{0} / {1}プレー", ChartDetailDisplayedCount, ChartDetailTotalCount);

    public string ChartDetailHistoryRangeDisplay =>
        Localization.Format("表示中のプレー {0} / {1}プレー", ChartDetailDisplayedCount, ChartDetailTotalCount);

    public string ChartDetailSongTitle => ChartDetailChart?.SongTitle ?? "—";

    public string ChartDetailPlayStyleDisplay => ChartDetailChart?.PlayStyleDisplay ?? "—";

    public string ChartDetailDifficultyDisplay => ChartDetailChart?.DifficultyDisplay ?? "—";

    public string ChartDetailLevelDisplay => ChartDetailChart?.LevelDisplay ?? "—";

    public string ChartDetailChartMetadata =>
        ChartDetailChart is { } chart
            ? $"{chart.PlayStyleDisplay} · {chart.LevelDisplay} · {chart.DetailVersionDisplay}"
            : "—";

    public string ChartDetailBestScoreDisplay => ChartDetailChart?.BestScoreDisplay ?? "—";

    public string ChartDetailBestExScoreDisplay => ChartDetailChart?.BestExScoreDisplay ?? "—";

    public string ChartDetailRankDisplay => ChartDetailChart is { IsPlayed: true } chart
        ? chart.RankDisplay
        : "—";

    public System.Windows.Visibility ChartDetailRankBadgeVisibility =>
        ChartDetailChart is { IsPlayed: true, HasRank: true }
            ? System.Windows.Visibility.Visible
            : System.Windows.Visibility.Collapsed;

    public System.Windows.Visibility ChartDetailRankPlaceholderVisibility =>
        ChartDetailChart is { IsPlayed: true, HasRank: true }
            ? System.Windows.Visibility.Collapsed
            : System.Windows.Visibility.Visible;

    public string ChartDetailClearDisplay => ChartDetailChart is { IsPlayed: true } chart
        ? chart.ClearDisplay
        : "—";

    public System.Windows.Visibility ChartDetailClearBadgeVisibility =>
        ChartDetailChart is { IsPlayed: true, HasClear: true }
            ? System.Windows.Visibility.Visible
            : System.Windows.Visibility.Collapsed;

    public System.Windows.Visibility ChartDetailClearPlaceholderVisibility =>
        ChartDetailChart is { IsPlayed: true, HasClear: true }
            ? System.Windows.Visibility.Collapsed
            : System.Windows.Visibility.Visible;

    public string ChartDetailFlareRankDisplay => ChartDetailChart is { IsPlayed: true } chart
        ? chart.FlareRankDisplay
        : "—";

    public System.Windows.Visibility ChartDetailFlareBadgeVisibility =>
        ChartDetailChart is { IsPlayed: true, FlareBadgeGroup: not "None" }
            ? System.Windows.Visibility.Visible
            : System.Windows.Visibility.Collapsed;

    public System.Windows.Visibility ChartDetailFlarePlaceholderVisibility =>
        ChartDetailChart is { IsPlayed: true, FlareBadgeGroup: not "None" }
            ? System.Windows.Visibility.Collapsed
            : System.Windows.Visibility.Visible;

    public string ChartDetailRankBadgeGroup => ChartDetailChart is { IsPlayed: true } chart
        ? chart.RankBadgeGroup
        : "Neutral";

    public string ChartDetailClearBadgeGroup => ChartDetailChart is { IsPlayed: true } chart
        ? chart.ClearBadgeGroup
        : "Neutral";

    public string ChartDetailFlareBadgeGroup => ChartDetailChart is { IsPlayed: true } chart
        ? chart.FlareBadgeGroup
        : "None";

    public string ChartDetailScoreBestAtDisplay => chartDetailScoreBestPlay?.Play.PlayedAtDisplay ?? "—";

    public string ChartDetailExScoreBestAtDisplay => chartDetailExScoreBestPlay?.Play.PlayedAtDisplay ?? "—";

    public string ChartDetailPlayCountDisplay =>
        Localization.Format("{0}回", ChartDetailTotalCount);

    public string ChartDetailHistoryCountDisplay =>
        Localization.Format("{0}件", ChartDetailTotalCount);

    public int ChartDetailFullComboCount => chartDetailFullComboCount;

    public string ChartDetailFullComboCountDisplay =>
        Localization.Format("{0}回", chartDetailFullComboCount);

    public System.Windows.Visibility ChartDetailPlayVisibility =>
        ChartDetailTotalCount == 0
            ? System.Windows.Visibility.Collapsed
            : System.Windows.Visibility.Visible;

    public System.Windows.Visibility ChartDetailEmptyVisibility =>
        ChartDetailTotalCount == 0
            ? System.Windows.Visibility.Visible
            : System.Windows.Visibility.Collapsed;

    public System.Windows.Visibility ChartDetailBestProgressionEmptyVisibility =>
        ChartDetailTotalCount > 0 &&
        ChartDetailGraphMode == ChartDetailBestProgressionMode &&
        chartDetailBestPlayPoints.Count == 0
            ? System.Windows.Visibility.Visible
            : System.Windows.Visibility.Collapsed;

    public string ChartDetailBestProgressionEmptyMessage =>
        Localization.Get("直近100プレー内に自己ベスト更新はありません。");

    public string BestPlayStyleFilter
    {
        get => bestPlayStyleFilter;
        set
        {
            if (!SetProperty(ref bestPlayStyleFilter, value))
            {
                return;
            }
            UpdateBestVersionOptions();
            OnPropertyChanged(nameof(BestProgressTitle));
            OnBestFilterChanged();
        }
    }

    public string BestBrowseMode
    {
        get => bestBrowseMode;
        set
        {
            var normalized = UserSettings.NormalizeBestBrowseMode(value);
            if (!SetProperty(ref bestBrowseMode, normalized))
            {
                return;
            }
            OnPropertyChanged(nameof(BestBrowseModeDisplay));
            OnPropertyChanged(nameof(BestSelectionDisplay));
            OnPropertyChanged(nameof(BestProgressVisibility));
            OnPropertyChanged(nameof(BestSortVisibility));
            OnPropertyChanged(nameof(BestProgressTitle));
            OnBestFilterChanged();
            PersistBestBrowseState();
        }
    }

    public string BestLevelFilter
    {
        get => bestLevelFilter;
        set
        {
            var normalized = UserSettings.NormalizeBestLevel(value);
            if (!SetProperty(ref bestLevelFilter, normalized))
            {
                return;
            }
            OnPropertyChanged(nameof(SelectedBestLevelOption));
            OnPropertyChanged(nameof(BestSelectionDisplay));
            OnBestFilterChanged();
            PersistBestBrowseState();
        }
    }

    public string BestSongQuery
    {
        get => bestSongQuery;
        set
        {
            if (!SetProperty(ref bestSongQuery, value ?? ""))
            {
                return;
            }
            OnPropertyChanged(nameof(BestSelectionDisplay));
            OnPropertyChanged(nameof(BestProgressTitle));
            OnBestFilterChanged();
        }
    }

    public string BestVersionFilter
    {
        get => bestVersionFilter;
        set
        {
            var normalized = UserSettings.NormalizeBestVersion(value);
            if (!SetProperty(ref bestVersionFilter, normalized))
            {
                return;
            }
            OnPropertyChanged(nameof(SelectedBestVersionOption));
            OnPropertyChanged(nameof(BestSelectionDisplay));
            OnBestFilterChanged();
            PersistBestBrowseState();
        }
    }

    public string BestGoalFilter
    {
        get => bestGoalFilter;
        set
        {
            var normalized = UserSettings.NormalizeBestGoal(value);
            if (!SetProperty(ref bestGoalFilter, normalized))
            {
                return;
            }
            OnPropertyChanged(nameof(SelectedBestGoalOption));
            OnPropertyChanged(nameof(BestSelectionDisplay));
            OnPropertyChanged(nameof(BestProgressTitle));
            OnBestFilterChanged();
            PersistBestBrowseState();
        }
    }

    public string BestBrowseModeDisplay => BestBrowseMode switch
    {
        UserSettings.VersionBrowseMode => Localization.Get("バージョンから"),
        UserSettings.TitleBrowseMode => Localization.Get("曲名から"),
        UserSettings.GoalBrowseMode => Localization.Get("目標から"),
        _ => Localization.Get("レベルから"),
    };

    public string BestSelectionDisplay => BestBrowseMode switch
    {
        UserSettings.VersionBrowseMode => BestVersionFilter,
        UserSettings.TitleBrowseMode => string.IsNullOrWhiteSpace(BestSongQuery)
            ? Localization.Get("曲名を入力")
            : BestSongQuery.Trim(),
        UserSettings.GoalBrowseMode => Localization.Format("{0}を目指す", BestGoalFilter),
        _ => BestLevelFilter.StartsWith("level_", StringComparison.Ordinal)
            ? $"Lv.{BestLevelFilter[6..]}"
            : BestLevelFilter,
    };

    public System.Windows.Visibility BestProgressVisibility =>
        BestBrowseMode is UserSettings.TitleBrowseMode or UserSettings.GoalBrowseMode
            ? System.Windows.Visibility.Collapsed
            : System.Windows.Visibility.Visible;

    public System.Windows.Visibility BestSortVisibility =>
        BestBrowseMode == UserSettings.GoalBrowseMode
            ? System.Windows.Visibility.Collapsed
            : System.Windows.Visibility.Visible;

    public System.Windows.Visibility BestEmptyStateVisibility =>
        ChartBestTotalCount == 0
            ? System.Windows.Visibility.Visible
            : System.Windows.Visibility.Collapsed;

    public string BestEmptyStateMessage => Localization.Get("該当する譜面はありません");

    public string BestProgressTitle =>
        Localization.Format(
            "{0}・{1}の記録状況",
            BestSelectionDisplay,
            BestPlayStyleFilter == UserSettings.DoublePlayStyle ? "DP" : "SP");

    public int BestProgressTargetCount => bestProgressTargetCount;
    public int BestProgressRecordedCount => bestProgressRecordedCount;
    public int BestProgressUnrecordedCount => bestProgressUnrecordedCount;
    public int BestProgressClearCount => bestProgressClearCount;
    public int BestProgressFullComboCount => bestProgressFullComboCount;
    public int BestProgressAaaCount => bestProgressAaaCount;
    public int BestProgressAaBandCount => bestProgressAaBandCount;
    public int BestProgressAOrLowerCount => BestProgressRecordedCount - BestProgressAaaCount - BestProgressAaBandCount;

    public System.Windows.GridLength BestProgressAaaWidth => AttainmentWidth(BestProgressAaaCount);
    public System.Windows.GridLength BestProgressAaBandWidth => AttainmentWidth(BestProgressAaBandCount);
    public System.Windows.GridLength BestProgressAOrLowerWidth => AttainmentWidth(BestProgressAOrLowerCount);
    public System.Windows.GridLength BestProgressUnrecordedWidth => AttainmentWidth(BestProgressUnrecordedCount);

    public string BestProgressBreakdown => Localization.Format(
        "対象 {0:N0} / AAA {1:N0} / AA帯 {2:N0} / A以下 {3:N0} / 未記録 {4:N0}",
        BestProgressTargetCount, BestProgressAaaCount, BestProgressAaBandCount, BestProgressAOrLowerCount,
        BestProgressUnrecordedCount);

    private static System.Windows.GridLength AttainmentWidth(int count) =>
        new(count, System.Windows.GridUnitType.Star);

    public string BestDifficultyFilter
    {
        get => bestDifficultyFilter;
        set => SetBestDetailFilter(ref bestDifficultyFilter, value);
    }

    public string BestPlayStatusFilter
    {
        get => bestPlayStatusFilter;
        set => SetBestDetailFilter(ref bestPlayStatusFilter, value);
    }

    public string BestRankFilter
    {
        get => bestRankFilter;
        set => SetBestDetailFilter(ref bestRankFilter, value);
    }

    public string BestClearFilter
    {
        get => bestClearFilter;
        set => SetBestDetailFilter(ref bestClearFilter, value);
    }

    public IReadOnlyList<BestConditionChip> BestConditionChips =>
        [
            .. new[]
            {
                (nameof(BestDifficultyFilter), BestDifficultyFilter, BestDifficultyOptions),
                (nameof(BestPlayStatusFilter), BestPlayStatusFilter, BestPlayStatusOptions),
                (nameof(BestRankFilter), BestRankFilter, BestRankOptions),
                (nameof(BestClearFilter), BestClearFilter, BestClearOptions),
            }
            .Where(filter => filter.Item2.Length != 0)
            .Select(filter => new BestConditionChip(filter.Item1, FindOption(filter.Item3, filter.Item2)?.Display ?? filter.Item2)),
        ];

    public int BestDetailFilterCount => BestConditionChips.Count;

    public string BestDetailFilterLabel => BestDetailFilterCount == 0
        ? Localization.Get("詳細フィルター")
        : Localization.Format("詳細フィルター ({0})", BestDetailFilterCount);

    public void RemoveBestDetailFilter(string propertyName)
    {
        switch (propertyName)
        {
            case nameof(BestDifficultyFilter):
                BestDifficultyFilter = "";
                break;
            case nameof(BestPlayStatusFilter):
                BestPlayStatusFilter = "";
                break;
            case nameof(BestRankFilter):
                BestRankFilter = "";
                break;
            case nameof(BestClearFilter):
                BestClearFilter = "";
                break;
        }
    }

    public void ClearBestDetailFilters()
    {
        if (BestDetailFilterCount == 0)
        {
            return;
        }

        SetProperty(ref bestDifficultyFilter, "", nameof(BestDifficultyFilter));
        SetProperty(ref bestPlayStatusFilter, "", nameof(BestPlayStatusFilter));
        SetProperty(ref bestRankFilter, "", nameof(BestRankFilter));
        SetProperty(ref bestClearFilter, "", nameof(BestClearFilter));
        OnBestDetailFilterChanged();
    }

    private void SetBestDetailFilter(ref string field, string? value,
        [System.Runtime.CompilerServices.CallerMemberName] string propertyName = "")
    {
        if (SetProperty(ref field, value ?? "", propertyName))
        {
            OnBestDetailFilterChanged();
        }
    }

    private void OnBestDetailFilterChanged()
    {
        OnPropertyChanged(nameof(BestConditionChips));
        OnPropertyChanged(nameof(BestDetailFilterCount));
        OnPropertyChanged(nameof(BestDetailFilterLabel));
        if (BestBrowseMode != UserSettings.GoalBrowseMode)
        {
            OnBestFilterChanged();
        }
    }

    public string BestSortFilter
    {
        get => bestSortFilter;
        set
        {
            var normalized = value switch
            {
                "スコア（高い順）" => BestSortScoreDescending,
                "スコア（低い順）" => BestSortScoreAscending,
                "曲名（昇順）" => BestSortTitleAscending,
                "レベル（昇順）" => BestSortLevelAscending,
                "最終プレー（新しい順）" => BestSortLastPlayedDescending,
                "プレー回数（多い順）" => BestSortPlayCountDescending,
                _ => value,
            };
            if (!SetProperty(ref bestSortFilter, normalized))
            {
                return;
            }
            OnPropertyChanged(nameof(SelectedBestSortOption));
            OnBestFilterChanged();
        }
    }

    public int ChartBestDisplayedCount
    {
        get => chartBestDisplayedCount;
        private set => SetProperty(ref chartBestDisplayedCount, value);
    }

    public int ChartBestTotalCount
    {
        get => chartBestTotalCount;
        private set => SetProperty(ref chartBestTotalCount, value);
    }

    public bool CanLoadMoreChartBests => ChartBestDisplayedCount < ChartBestTotalCount;

    public string ChartBestRangeDisplay => ChartBestTotalCount == 0
        ? BestBrowseMode is UserSettings.TitleBrowseMode or UserSettings.GoalBrowseMode
            ? Localization.Get("該当する譜面はありません")
            : Localization.Format("表示 {0}譜面 / 全{1}譜面", 0, 0)
        : Localization.Format(
            "表示 1〜{0} / 全{1}譜面",
            ChartBestDisplayedCount,
            ChartBestTotalCount);

    public string ChartBestLoadMoreHintDisplay => CanLoadMoreChartBests
        ? Localization.Get("下端までスクロールすると次の50譜面を表示")
        : Localization.Format("全{0}譜面を表示中", ChartBestTotalCount);

    public bool CanLoadMorePlays => Plays.Count < totalPlayCount;

    public int RecentPlayDisplayedCount => Plays.Count;

    public int RecentPlayTotalCount => totalPlayCount;

    public string RecentPlayRangeDisplay => totalPlayCount == 0
        ? Localization.Format("表示 {0}件 / 全{1}件", 0, 0)
        : Localization.Format("表示 1〜{0}件 / 全{1}件", Plays.Count, totalPlayCount);

    public string RecentPlayLoadMoreHintDisplay => Localization.Format("{0}件を表示", Plays.Count);

    public HomePlayItem? HomeLatestPlay
    {
        get => homeLatestPlay;
        private set => SetProperty(ref homeLatestPlay, value);
    }

    public HomeSummaryData HomeTodaySummary => homeTodaySummary;

    public int HomeTodayPlayCount => homeTodaySummary.PlayCount;

    public string HomeTodayTotalNotesDisplay => homeTodaySummary.TotalNotesDisplay;

    public string HomeTodayCaloriesDisplay => homeTodaySummary.CaloriesDisplay;

    public string HomeTodayCaloriesGroupedDisplay =>
        homeTodaySummary.Calories is double calories && double.IsFinite(calories)
            ? $"{calories:N1} kcal"
            : "—";

    public string HomeTodaySummaryCopyText => homeTodaySummary.CopyText;

    public string HomeTodayDateDisplay => homeTodaySummary.DateDisplay;

    public string FlareSkillPlayStyle => flareSkillPlayStyle;
    public FlareSkillStyleResult SelectedFlareSkill => flareSkillPlayStyle == "DOUBLE"
        ? flareSkillData.Double
        : flareSkillData.Single;
    public FlareSkillCategoryResult FlareClassic => SelectedFlareSkill.Classic;
    public FlareSkillCategoryResult FlareWhite => SelectedFlareSkill.White;
    public FlareSkillCategoryResult FlareGold => SelectedFlareSkill.Gold;
    public string FlareTotalDisplay => SelectedFlareSkill.TotalDisplay;
    public string FlareRankMainDisplay => SelectedFlareSkill.Rank.MainRank;
    public string FlareRankSubDisplay => SelectedFlareSkill.Rank.SubRank;
    public string FlareRankJapaneseDisplay => SelectedFlareSkill.Rank.JapaneseDisplay;
    public string FlareNextRankDisplay => SelectedFlareSkill.Rank.NextRankDisplay;
    public string FlareNextRankThresholdDisplay => SelectedFlareSkill.Rank.NextRankThresholdDisplay;
    public string FlarePointsToNextDisplay => SelectedFlareSkill.PointsToNextDisplay;
    public double FlareRankProgress => SelectedFlareSkill.Rank.Progress(SelectedFlareSkill.Total);
    public string FlareAbnormalExclusionDisplay => SelectedFlareSkill.AbnormalExclusionDisplay;
    public System.Windows.Visibility FlareAbnormalExclusionVisibility => SelectedFlareSkill.TotalAbnormalExclusionCount > 0
        ? System.Windows.Visibility.Visible
        : System.Windows.Visibility.Collapsed;
    public bool IsFlareSkillAvailable => isFlareSkillAvailable;
    public string FlareSkillUnavailableMessage => flareSkillUnavailableMessage;
    public System.Windows.Visibility FlareSkillContentVisibility => IsFlareSkillAvailable
        ? System.Windows.Visibility.Visible
        : System.Windows.Visibility.Collapsed;
    public System.Windows.Visibility FlareSkillUnavailableVisibility => IsFlareSkillAvailable
        ? System.Windows.Visibility.Collapsed
        : System.Windows.Visibility.Visible;

    public bool HasHomeBestUpdates => HomeBestUpdates.Count > 0;

    public string HomeBestUpdateSummaryDisplay => HomeBestUpdates.Count switch
    {
        0 => Localization.Get("自己ベスト更新はまだありません"),
        var count => Localization.Format("直近の自己ベスト更新を{0}件表示", count),
    };

    public string StatusTitle
    {
        get => statusTitle;
        private set => SetProperty(ref statusTitle, Localization.Get(value));
    }

    public string StatusMessage
    {
        get => statusMessage;
        private set => SetProperty(ref statusMessage, Localization.Get(value));
    }

    public bool HasData
    {
        get => hasData;
        private set
        {
            if (SetProperty(ref hasData, value))
            {
                OnPropertyChanged(nameof(StatusVisibility));
                OnPropertyChanged(nameof(DataVisibility));
            }
        }
    }

    public bool IsSettingsPage => isSettingsPage;
    public bool IsDataManagementPage => isDataManagementPage;
    public bool IsFlareSkillPage => isFlareSkillPage;

    public System.Windows.Visibility StatusVisibility =>
        HasData || IsSettingsPage || IsDataManagementPage || IsFlareSkillPage
            ? System.Windows.Visibility.Collapsed
            : System.Windows.Visibility.Visible;
    public System.Windows.Visibility DataVisibility =>
        HasData || IsSettingsPage || IsDataManagementPage || IsFlareSkillPage
            ? System.Windows.Visibility.Visible
            : System.Windows.Visibility.Collapsed;

    public string DataManagementPlayCountDisplay =>
        Localization.Format("{0}件", totalPlayCount);

    public string DataManagementBestChartCountDisplay =>
        Localization.Format("{0}譜面", allChartBests.Count(item => item.IsPlayed));

    public string DataManagementLastSavedDisplay => totalPlayCount == 0
        ? "—"
        : ViewerTimestampFormatter.Format(
            lastSavedAt,
            "yyyy/MM/dd HH:mm:ss");

    public bool? IsPersonalScoreDataHealthy { get; private set; }

    public string PersonalScoreDataStatusDisplay => Localization.Get(IsPersonalScoreDataHealthy switch
    {
        true => "正常",
        false => "確認できません",
        null => "未確認",
    });

    public string DataManagementStatusMessage
    {
        get => dataManagementStatusMessage;
        private set => SetProperty(ref dataManagementStatusMessage, Localization.Get(value));
    }

    public ScreenshotImportState CurrentScreenshotImportState => screenshotImportState;

    public bool IsScreenshotImporting =>
        CurrentScreenshotImportState == ScreenshotImportState.Importing;

    public bool CanStartScreenshotImport =>
        !applicationExitRequested &&
        !IsScreenshotImporting &&
        !IsPersonalDataOperationBusy &&
        !IsUpdateProcessing &&
        masterDatabaseInspection.IsCompatible &&
        jacketCatalogInspection.IsCompatible &&
        ScoreDatabasePath != "—" &&
        MasterDatabasePath != "—" &&
        CatalogDatabasePath != "—";

    public bool CanCancelScreenshotImport => IsScreenshotImporting;

    public string ScreenshotImportStateDisplay => CurrentScreenshotImportState switch
    {
        ScreenshotImportState.Idle => Localization.Get("待機中"),
        ScreenshotImportState.Importing => Localization.Get("インポート中"),
        ScreenshotImportState.Completed => Localization.Get("完了"),
        ScreenshotImportState.Cancelled => Localization.Get("キャンセル済み"),
        _ => Localization.Get("待機中"),
    };

    public int ScreenshotImportCompletedCount => screenshotImportCompletedCount;

    public int ScreenshotImportTotalCount => screenshotImportTotalCount;

    public string ScreenshotImportProgressDisplay =>
        Localization.Format(
            "{0} / {1}件を処理中",
            IsScreenshotImporting && ScreenshotImportTotalCount > 0
                ? Math.Min(ScreenshotImportCompletedCount + 1, ScreenshotImportTotalCount)
                : ScreenshotImportCompletedCount,
            ScreenshotImportTotalCount);

    public string ScreenshotImportCurrentFileDisplay =>
        string.IsNullOrWhiteSpace(screenshotImportCurrentFileName)
            ? Localization.Get("PNGをドロップするか、ファイルを選択してください。")
            : screenshotImportCurrentFileName;

    public string ScreenshotImportSummaryDisplay => Localization.Format(
        "保存 {0}件 / 重複 {1}件 / 認識失敗 {2}件 / 入力エラー {3}件",
        ScreenshotImportResults.Count(result => result.Status == ScreenshotImportItemStatus.Saved),
        ScreenshotImportResults.Count(result => result.Status == ScreenshotImportItemStatus.Duplicate),
        ScreenshotImportResults.Count(result => result.Status == ScreenshotImportItemStatus.RecognitionFailed),
        ScreenshotImportResults.Count(result => result.Status == ScreenshotImportItemStatus.InputError));

    public System.Windows.Visibility ScreenshotImportProgressVisibility =>
        IsScreenshotImporting
            ? System.Windows.Visibility.Visible
            : System.Windows.Visibility.Collapsed;

    public System.Windows.Visibility ScreenshotImportResultsVisibility =>
        ScreenshotImportResults.Count > 0
            ? System.Windows.Visibility.Visible
            : System.Windows.Visibility.Collapsed;

    public string BundledDataStatusDisplay => masterDatabaseInspection.IsCompatible
        ? Localization.Get("利用可能")
        : Localization.Get("確認できません");

    public string BundledDataVersionDisplay => masterDatabaseInspection.IsCompatible
        ? MasterVersion
        : "—";

    public string BundledChartCountDisplay => masterDatabaseInspection.IsCompatible
        ? Localization.Format("{0}譜面", bundledChartCount)
        : "—";

    public string MasterVersion
    {
        get => masterVersion;
        private set => SetProperty(ref masterVersion, value);
    }

    public string ScoreDatabasePath
    {
        get => scoreDatabasePath;
        private set => SetProperty(ref scoreDatabasePath, value);
    }

    public string MasterDatabasePath
    {
        get => masterDatabasePath;
        private set => SetProperty(ref masterDatabasePath, value);
    }

    public string CatalogDatabasePath
    {
        get => catalogDatabasePath;
        private set => SetProperty(ref catalogDatabasePath, value);
    }

    public string DatabaseEnvironmentDisplay => defaultDatabasePaths.Environment switch
    {
        ViewerDatabaseEnvironment.Development => Localization.Get("development（development root）"),
        ViewerDatabaseEnvironment.Production => Localization.Get("production（LocalAppData）"),
        _ => Localization.Get("unknown"),
    };

    public MasterDatabaseStatus MasterDatabaseStatus => masterDatabaseInspection.Status;

    public string MasterDatabaseStatusDisplay => MasterDatabaseStatus switch
    {
        MasterDatabaseStatus.Missing => Localization.Get("missing（既定pathを確認）"),
        MasterDatabaseStatus.Unreadable => Localization.Get("read不可（既定pathを確認）"),
        MasterDatabaseStatus.Incompatible => Localization.Get("schema incompatible（既定pathを確認）"),
        MasterDatabaseStatus.Compatible => Localization.Get("compatible"),
        _ => Localization.Get(MasterDatabaseStatus.ToString()),
    };

    public string MasterDatabaseReason => masterDatabaseInspection.Message;

    public MasterDatabaseStatus CatalogDatabaseStatus => jacketCatalogInspection.Status;

    public string CatalogDatabaseStatusDisplay => CatalogDatabaseStatus switch
    {
        MasterDatabaseStatus.Missing => Localization.Get("missing（既定pathを確認）"),
        MasterDatabaseStatus.Unreadable => Localization.Get("read不可（既定pathを確認）"),
        MasterDatabaseStatus.Incompatible => Localization.Get("schema incompatible（既定pathを確認）"),
        MasterDatabaseStatus.Compatible => Localization.Get("compatible"),
        _ => Localization.Get(CatalogDatabaseStatus.ToString()),
    };

    public string CatalogDatabaseReason => jacketCatalogInspection.Message;

    public string SaveStatusTitle
    {
        get => saveStatusTitle;
        private set => SetProperty(ref saveStatusTitle, Localization.Get(value));
    }

    public string SaveStatusMessage
    {
        get => saveStatusMessage;
        private set => SetProperty(ref saveStatusMessage, Localization.Get(value));
    }

    public bool HasSaveStatus
    {
        get => hasSaveStatus;
        private set
        {
            if (SetProperty(ref hasSaveStatus, value))
            {
                OnPropertyChanged(nameof(SaveStatusVisibility));
            }
        }
    }

    public bool IsSaving
    {
        get => isSaving;
        private set
        {
            if (SetProperty(ref isSaving, value))
            {
                OnPropertyChanged(nameof(CanStartMonitoring));
                OnPropertyChanged(nameof(CanRunDeveloperOperations));
                OnPropertyChanged(nameof(CanManagePersonalData));
            }
        }
    }

    public System.Windows.Visibility SaveStatusVisibility =>
        HasSaveStatus ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    public string UnresolvedNotificationTitle
    {
        get => unresolvedNotificationTitle;
        private set => SetProperty(ref unresolvedNotificationTitle, Localization.Get(value));
    }

    public string UnresolvedNotificationMessage
    {
        get => unresolvedNotificationMessage;
        private set => SetProperty(ref unresolvedNotificationMessage, Localization.Get(value));
    }

    public bool HasUnresolvedNotification
    {
        get => hasUnresolvedNotification;
        private set
        {
            if (SetProperty(ref hasUnresolvedNotification, value))
            {
                OnPropertyChanged(nameof(UnresolvedNotificationVisibility));
            }
        }
    }

    public System.Windows.Visibility UnresolvedNotificationVisibility =>
        HasUnresolvedNotification
            ? System.Windows.Visibility.Visible
            : System.Windows.Visibility.Collapsed;

    public string CaptureStatusTitle
    {
        get => captureStatusTitle;
        private set => SetProperty(ref captureStatusTitle, Localization.Get(value));
    }

    public string CaptureStatusMessage
    {
        get => captureStatusMessage;
        private set => SetProperty(ref captureStatusMessage, Localization.Get(value));
    }

    public bool HasCaptureStatus
    {
        get => hasCaptureStatus;
        private set
        {
            if (SetProperty(ref hasCaptureStatus, value))
            {
                OnPropertyChanged(nameof(CaptureStatusVisibility));
            }
        }
    }

    public bool IsCapturing
    {
        get => isCapturing;
        private set
        {
            if (SetProperty(ref isCapturing, value))
            {
                OnPropertyChanged(nameof(CanStartMonitoring));
                OnPropertyChanged(nameof(CanRunDeveloperOperations));
                OnPropertyChanged(nameof(CanManagePersonalData));
            }
        }
    }

    public bool IsContinuousCapturing
    {
        get => isContinuousCapturing;
        private set
        {
            if (SetProperty(ref isContinuousCapturing, value))
            {
                OnPropertyChanged(nameof(CanStartMonitoring));
                OnPropertyChanged(nameof(CanStopMonitoring));
                OnPropertyChanged(nameof(CanRunDeveloperOperations));
                OnPropertyChanged(nameof(CanManagePersonalData));
            }
        }
    }

    public bool IsStoppingCapture
    {
        get => isStoppingCapture;
        private set
        {
            if (SetProperty(ref isStoppingCapture, value))
            {
                OnPropertyChanged(nameof(CanManagePersonalData));
            }
        }
    }

    public System.Windows.Visibility CaptureStatusVisibility =>
        HasCaptureStatus ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    public string ApplicationUpdateStatusTitle
    {
        get => applicationUpdateStatusTitle;
        private set => SetProperty(ref applicationUpdateStatusTitle, Localization.Get(value));
    }

    public string ApplicationUpdateStatusMessage
    {
        get => applicationUpdateStatusMessage;
        private set => SetProperty(ref applicationUpdateStatusMessage, Localization.Get(value));
    }

    public string ApplicationUpdateVersion
    {
        get => applicationUpdateVersion;
        private set => SetProperty(ref applicationUpdateVersion, value);
    }

    public int ApplicationUpdateProgress
    {
        get => applicationUpdateProgress;
        private set => SetProperty(ref applicationUpdateProgress, value);
    }

    public bool HasApplicationUpdateStatus
    {
        get => hasApplicationUpdateStatus;
        private set => SetProperty(ref hasApplicationUpdateStatus, value);
    }

    public System.Windows.Visibility ApplicationUpdateStatusVisibility =>
        applicationUpdateService is null
            ? System.Windows.Visibility.Collapsed
            : System.Windows.Visibility.Visible;

    public bool IsApplicationUpdateBusy =>
        Volatile.Read(ref applicationUpdateOperationReserved) != 0;

    public bool IsUpdateProcessing =>
        IsApplicationUpdateBusy || referenceDataUpdateInProgress;

    public bool IsPersonalDataOperationBusy =>
        Volatile.Read(ref personalDataOperationReserved) != 0;

    public bool CanCheckForApplicationUpdate =>
        applicationUpdateService is not null &&
        !IsApplicationUpdateBusy &&
        !applicationExitRequested;

    public bool CanDownloadAndApplyApplicationUpdate =>
        applicationUpdateService is not null &&
        (applicationUpdateAvailable || applicationUpdateDownloaded) &&
        !IsApplicationUpdateBusy &&
        !applicationExitRequested;

    public MonitoringState CurrentMonitoringState
    {
        get => monitoringState;
        private set
        {
            if (SetProperty(ref monitoringState, value))
            {
                OnPropertyChanged(nameof(MonitoringStateDisplay));
                OnPropertyChanged(nameof(MonitoringTargetStatus));
                OnPropertyChanged(nameof(MonitoringStartActionVisibility));
                OnPropertyChanged(nameof(MonitoringStartActionDisplay));
                OnPropertyChanged(nameof(CanStartMonitoring));
                OnPropertyChanged(nameof(CanStopMonitoring));
                OnPropertyChanged(nameof(CanRunDeveloperOperations));
                OnPropertyChanged(nameof(CanManagePersonalData));
            }
        }
    }

    public string MonitoringStateDisplay => CurrentMonitoringState switch
    {
        MonitoringState.Idle => Localization.Get("待機中"),
        MonitoringState.Starting => Localization.Get("監視開始中"),
        MonitoringState.WaitingForGame => Localization.Get("ゲーム待機中"),
        MonitoringState.SelectingTarget => Localization.Get("対象windowを選択中"),
        MonitoringState.Monitoring => Localization.Get("監視中"),
        MonitoringState.Stopping => Localization.Get("停止処理中"),
        MonitoringState.Stopped => Localization.Get("停止済み"),
        MonitoringState.ManuallyStopped => Localization.Get("手動停止済み"),
        MonitoringState.Blocked => Localization.Get("監視開始不可"),
        MonitoringState.ShuttingDown => Localization.Get("終了処理中"),
        MonitoringState.TargetClosed => Localization.Get("対象window終了"),
        MonitoringState.Resized => Localization.Get("対象windowのサイズ変更"),
        MonitoringState.DeviceLost => Localization.Get("GPU device lost"),
        MonitoringState.CaptureFailed => Localization.Get("capture失敗"),
        MonitoringState.WorkflowFailed => Localization.Get("workflow失敗"),
        _ => CurrentMonitoringState.ToString(),
    };

    public string MonitoringTarget
    {
        get => monitoringTarget;
        private set
        {
            if (SetProperty(ref monitoringTarget, value))
            {
                OnPropertyChanged(nameof(MonitoringTargetStatus));
            }
        }
    }

    public string MonitoringTargetSize
    {
        get => monitoringTargetSize;
        private set => SetProperty(ref monitoringTargetSize, value);
    }

    public string MonitoringTargetStatus => CurrentMonitoringState switch
    {
        MonitoringState.Starting => Localization.Get("検出済み・開始中"),
        MonitoringState.WaitingForGame => Localization.Get("待機中"),
        MonitoringState.SelectingTarget => Localization.Get("選択待ち"),
        MonitoringState.Monitoring or MonitoringState.Stopping => Localization.Get("選択済み"),
        MonitoringState.ManuallyStopped => Localization.Get("手動停止"),
        MonitoringState.Blocked => Localization.Get("開始不可"),
        MonitoringState.ShuttingDown => Localization.Get("終了処理中"),
        MonitoringState.TargetClosed => Localization.Get("閉鎖"),
        MonitoringState.Resized => Localization.Get("resize検出"),
        MonitoringState.DeviceLost => Localization.Get("device lost"),
        _ when MonitoringTarget != "未選択" => Localization.Get("停止済み"),
        _ => Localization.Get("未選択"),
    };

    public int MonitoringFrameCount
    {
        get => monitoringFrameCount;
        private set => SetProperty(ref monitoringFrameCount, value);
    }

    public int MonitoringSampledFrameCount
    {
        get => monitoringSampledFrameCount;
        private set => SetProperty(ref monitoringSampledFrameCount, value);
    }

    public int MonitoringResultFrameCount
    {
        get => monitoringResultFrameCount;
        private set => SetProperty(ref monitoringResultFrameCount, value);
    }

    public int MonitoringConfirmedCandidateCount
    {
        get => monitoringConfirmedCandidateCount;
        private set => SetProperty(ref monitoringConfirmedCandidateCount, value);
    }

    public int MonitoringDiscardedFrameCount
    {
        get => monitoringDiscardedFrameCount;
        private set => SetProperty(ref monitoringDiscardedFrameCount, value);
    }

    public int MonitoringPendingCandidateCount
    {
        get => monitoringPendingCandidateCount;
        private set => SetProperty(ref monitoringPendingCandidateCount, value);
    }

    public int MonitoringCandidateQueueDropCount
    {
        get => monitoringCandidateQueueDropCount;
        private set => SetProperty(ref monitoringCandidateQueueDropCount, value);
    }

    public string MonitoringStartedAtDisplay => FormatMonitoringTime(monitoringStartedAtUtc);
    public string MonitoringLatestEventAtDisplay => FormatMonitoringTime(monitoringLatestEventAtUtc);

    public string MonitoringReason
    {
        get => monitoringReason;
        private set => SetProperty(ref monitoringReason, Localization.Get(value));
    }

    public MonitoringResultSummary MonitoringResults
    {
        get => monitoringResults;
        private set
        {
            if (SetProperty(ref monitoringResults, value))
            {
                OnPropertyChanged(nameof(MonitoringResultsDisplay));
                OnPropertyChanged(nameof(MonitoringResultAtDisplay));
            }
        }
    }

    public string MonitoringResultsDisplay =>
        $"saved={MonitoringResults.Saved}, duplicate={MonitoringResults.Duplicate}, " +
        $"excluded={MonitoringResults.Excluded}, unresolved={MonitoringResults.Unresolved}, " +
        $"analysis_failed={MonitoringResults.AnalysisFailed}, db_rejected={MonitoringResults.DbRejected}, " +
        $"workflow_failed={MonitoringResults.WorkflowFailed}, sampled={MonitoringSampledFrameCount}, " +
        $"result={MonitoringResultFrameCount}, candidate={MonitoringConfirmedCandidateCount}, " +
        $"discarded={MonitoringDiscardedFrameCount}, pending={MonitoringPendingCandidateCount}, " +
        $"queue_dropped={MonitoringCandidateQueueDropCount}";

    public string MonitoringResultAtDisplay =>
        MonitoringResults.RecordedAtUtc == DateTimeOffset.MinValue
            ? "—"
            : FormatMonitoringTime(MonitoringResults.RecordedAtUtc);

    public bool CanStartMonitoring =>
        TrayMenuState.FromMonitoringState(CurrentMonitoringState).CanStart &&
        !IsSaving && !IsCapturing && !IsContinuousCapturing &&
        !isMonitoringStartPending && !IsMonitoringStartInProgress &&
        !IsUpdateProcessing && !applicationExitRequested;

    public bool CanRunDeveloperOperations =>
        !applicationExitRequested &&
        !isMonitoringStartPending &&
        !IsMonitoringStartInProgress &&
        Volatile.Read(ref monitoringOperationReserved) == 0 &&
        !IsSaving &&
        !IsCapturing &&
        !IsContinuousCapturing &&
        CurrentMonitoringState is not (
            MonitoringState.SelectingTarget or
            MonitoringState.Monitoring or
            MonitoringState.Stopping);

    public bool CanManagePersonalData =>
        !applicationExitRequested &&
        !IsPersonalDataOperationBusy &&
        !IsScreenshotImporting &&
        Volatile.Read(ref monitoringOperationReserved) == 0 &&
        !isMonitoringStartPending &&
        !IsMonitoringStartInProgress &&
        !IsSaving &&
        !IsCapturing &&
        !IsContinuousCapturing &&
        !IsStoppingCapture &&
        !IsUpdateProcessing &&
        CurrentMonitoringState is not (
            MonitoringState.SelectingTarget or
            MonitoringState.Monitoring or
            MonitoringState.Stopping);

    public bool CanStopMonitoring =>
        (IsContinuousCapturing || IsMonitoringStartInProgress) &&
        !applicationExitRequested &&
        (TrayMenuState.FromMonitoringState(CurrentMonitoringState).CanStop ||
            IsStoppingCapture || CurrentMonitoringState == MonitoringState.CaptureFailed);

    public bool IsApplicationExitRequested => applicationExitRequested;

    public bool IsAutomaticMonitoringEnabled =>
        automaticMonitoringOptions.Enabled && appliedStartMonitoringOnLaunch;

    public System.Windows.Visibility MonitoringStartActionVisibility =>
        CurrentMonitoringState switch
        {
            MonitoringState.Idle or MonitoringState.Stopped =>
                IsAutomaticMonitoringEnabled
                    ? System.Windows.Visibility.Collapsed
                    : System.Windows.Visibility.Visible,
            MonitoringState.ManuallyStopped => System.Windows.Visibility.Visible,
            _ => System.Windows.Visibility.Collapsed,
        };

    public string MonitoringStartActionDisplay =>
        CurrentMonitoringState == MonitoringState.ManuallyStopped
            ? Localization.Get("監視を再開")
            : Localization.Get("監視を開始する");

    internal string AppliedStartupPage => appliedStartupPage;

    internal string AppliedTheme => appliedTheme;

    internal void SetSettingsPage(bool value)
    {
        if (isSettingsPage == value)
        {
            return;
        }

        isSettingsPage = value;
        OnPropertyChanged(nameof(IsSettingsPage));
        OnPropertyChanged(nameof(StatusVisibility));
        OnPropertyChanged(nameof(DataVisibility));
    }

    internal void SetDataManagementPage(bool value)
    {
        if (isDataManagementPage == value)
        {
            return;
        }

        isDataManagementPage = value;
        OnPropertyChanged(nameof(IsDataManagementPage));
        OnPropertyChanged(nameof(StatusVisibility));
        OnPropertyChanged(nameof(DataVisibility));
    }

    internal void SetFlareSkillPage(bool value)
    {
        if (isFlareSkillPage == value)
        {
            return;
        }

        isFlareSkillPage = value;
        OnPropertyChanged(nameof(IsFlareSkillPage));
        OnPropertyChanged(nameof(StatusVisibility));
        OnPropertyChanged(nameof(DataVisibility));
    }

    public async Task<bool> ImportScreenshotsAsync(
        IEnumerable<string> imagePaths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(imagePaths);
        var paths = imagePaths.Where(path => !string.IsNullOrWhiteSpace(path)).ToArray();
        if (paths.Length == 0 || !CanStartScreenshotImport)
        {
            return false;
        }

        ScreenshotImportResults.Clear();
        screenshotImportCompletedCount = 0;
        screenshotImportTotalCount = paths.Length;
        screenshotImportCurrentFileName = "";
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        screenshotImportFinished = finished;
        using var importCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        screenshotImportCancellation = importCancellation;
        SetScreenshotImportState(ScreenshotImportState.Importing);
        var cancelled = false;
        try
        {
            foreach (var path in paths)
            {
                if (importCancellation.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }

                screenshotImportCurrentFileName = Path.GetFileName(path);
                NotifyScreenshotImportState();
                try
                {
                    var result = await Task.Run(
                        () => screenshotImportService.ProcessAsync(
                            path,
                            ScoreDatabasePath,
                            MasterDatabasePath,
                            CatalogDatabasePath,
                            importCancellation.Token),
                        importCancellation.Token);
                    ScreenshotImportResults.Add(result);
                    screenshotImportCompletedCount++;
                    NotifyScreenshotImportState();
                }
                catch (OperationCanceledException) when (importCancellation.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }
                catch (Exception exception)
                {
                    ScreenshotImportResults.Add(new ScreenshotImportItemResult(
                        path,
                        ScreenshotImportItemStatus.InputError,
                        Localization.Get("この画像の処理を完了できませんでした。"),
                        [exception.Message]));
                    screenshotImportCompletedCount++;
                    NotifyScreenshotImportState();
                }
            }

            cancelled |= importCancellation.IsCancellationRequested;
            string? reloadFailure = null;
            if (ScreenshotImportResults.Any(
                result => result.Status == ScreenshotImportItemStatus.Saved))
            {
                try
                {
                    var data = await ScreenshotImportDbGate.RunAsync(
                        () => repository.Load(
                            ScoreDatabasePath,
                            MasterDatabasePath,
                            CatalogDatabasePath),
                        CancellationToken.None);
                    ApplyData(data);
                }
                catch (ViewerDatabaseException exception)
                {
                    reloadFailure = Localization.Format(
                        "インポート後の表示更新に失敗しました。保存済みデータは変更されていません。{0}",
                        Localization.Get(exception.UserMessage));
                }
            }

            SetScreenshotImportState(
                cancelled ? ScreenshotImportState.Cancelled : ScreenshotImportState.Completed);
            DataManagementStatusMessage = reloadFailure ?? (cancelled
                ? "スクリーンショットのインポートをキャンセルしました。完了済みの結果は保持されています。"
                : "スクリーンショットのインポートが完了しました。");
            return true;
        }
        finally
        {
            screenshotImportCurrentFileName = "";
            finished.TrySetResult();
            if (ReferenceEquals(screenshotImportCancellation, importCancellation))
            {
                screenshotImportCancellation = null;
            }
            if (ReferenceEquals(screenshotImportFinished, finished))
            {
                screenshotImportFinished = null;
            }
            NotifyScreenshotImportState();
        }
    }

    public void CancelScreenshotImport() => screenshotImportCancellation?.Cancel();

    public PersonalScoreDataBackupResult CreatePersonalScoreBackup(string backupPath)
    {
        if (!TryReservePersonalDataOperation())
        {
            return new(
                false,
                "現在別の処理を実行しているため、バックアップを開始できません。",
                0);
        }

        try
        {
            var result = personalScoreDataBackupService.CreateBackup(
                defaultDatabasePaths.ScoreDatabasePath,
                backupPath);
            DataManagementStatusMessage = result.Message;
            return result;
        }
        finally
        {
            ReleasePersonalDataOperation();
        }
    }

    public PersonalScoreDataBackupResult RestorePersonalScoreBackup(string backupPath)
    {
        if (!TryReservePersonalDataOperation())
        {
            return new(
                false,
                "現在別の処理を実行しているため、復元を開始できません。",
                0);
        }

        try
        {
            webBestSyncCoordinator?.RequireReconciliation();
            var result = personalScoreDataBackupService.RestoreBackup(
                defaultDatabasePaths.ScoreDatabasePath,
                backupPath);
            if (!result.Succeeded)
            {
                DataManagementStatusMessage = result.Message;
                return result;
            }

            Load(
                defaultDatabasePaths.ScoreDatabasePath,
                defaultDatabasePaths.MasterDatabasePath,
                defaultDatabasePaths.JacketCatalogDatabasePath,
                persist: false);
            DataManagementStatusMessage = result.Message;
            QueueWebBestSync();
            return result;
        }
        finally
        {
            ReleasePersonalDataOperation();
        }
    }

    public Task ApplyWebSettingsAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    internal async Task<WebBestReplacementReview?> PrepareWebBestReplacementAsync(CancellationToken cancellationToken)
    {
        if (webBestSyncCoordinator is null || !CanReplaceWebBests ||
            !TryReservePersonalDataOperation(allowLiveCapture: true))
        {
            return null;
        }
        try
        {
            var review = await webBestSyncCoordinator.PrepareReplacementAsync(cancellationToken);
            if (review is null)
            {
                ReleasePersonalDataOperation();
            }
            return review;
        }
        catch
        {
            ReleasePersonalDataOperation();
            throw;
        }
    }

    internal async Task<bool> ConfirmWebBestReplacementAsync(CancellationToken cancellationToken)
    {
        try
        {
            return webBestSyncCoordinator is not null &&
                await webBestSyncCoordinator.ConfirmReplacementAsync(cancellationToken);
        }
        finally
        {
            ReleasePersonalDataOperation();
        }
    }

    internal async Task CancelWebBestReplacementAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (webBestSyncCoordinator is not null)
            {
                await webBestSyncCoordinator.CancelReplacementAsync(cancellationToken);
            }
        }
        finally
        {
            ReleasePersonalDataOperation();
        }
    }

    public async Task ToggleWebBestSyncAsync(CancellationToken cancellationToken = default)
    {
        if (webBestSyncCoordinator is null || !CanToggleWebSync)
        {
            return;
        }
        await webBestSyncCoordinator.SetEnabledAsync(!webBestSyncCoordinator.State.Enabled, cancellationToken);
        webBestSyncEnabledDirty = false;
        SetProperty(ref webBestSyncEnabled, webBestSyncCoordinator.State.Enabled, nameof(WebBestSyncEnabled));
        OnPropertyChanged(nameof(WebSyncToggleLabel));
        OnPropertyChanged(nameof(CanReplaceWebBests));
        OnPropertyChanged(nameof(CanSyncWebBestsNow));
        if (webBestSyncCoordinator.State.Enabled)
        {
            await RefreshWebPlayerAsync(cancellationToken);
        }
    }

    public async Task RefreshWebPlayerAsync(CancellationToken cancellationToken = default)
    {
        if (webPlayerIdentityService is not null && HasRegisteredWebIdentity)
        {
            ApplyPlayerIdentityResult(await webPlayerIdentityService.GetCurrentPlayerAsync(cancellationToken));
        }
    }

    internal Uri? GetWebProfileUri() => webPlayerIdentityService?.ProfileUri;

    internal async Task<AppAuthorizationStartResult> BeginWebAuthorizationAsync(bool unlink, CancellationToken cancellationToken)
    {
        if (webPlayerIdentityService is null || !CanBeginWebAuthorization)
        {
            return new(PlayerIdentityRequestStatus.InvalidState);
        }
        SetProperty(ref webAuthorizationBusy, true, nameof(IsWebAuthorizationBusy));
        NotifyWebAccountActions();
        try
        {
            var result = await webPlayerIdentityService.BeginAppAuthorizationAsync(unlink, cancellationToken);
            WebAuthorizationMessage = result.Status == PlayerIdentityRequestStatus.Succeeded
                ? Localization.Format("ブラウザーで操作を確認してください。照合コード: {0}", result.ComparisonCode ?? "—")
                : Localization.Get("連携を開始できませんでした。アプリで状態を確認して再度お試しください。");
            if (result.Status == PlayerIdentityRequestStatus.AuthenticationInvalid)
            {
                ApplyWebAuthenticationInvalid();
            }
            return result;
        }
        finally
        {
            SetProperty(ref webAuthorizationBusy, false, nameof(IsWebAuthorizationBusy));
            NotifyWebAccountActions();
        }
    }

    public async Task CompleteWebAuthorizationAsync(CancellationToken cancellationToken = default)
    {
        if (webPlayerIdentityService is null || !CanBeginWebAuthorization)
        {
            return;
        }
        SetProperty(ref webAuthorizationBusy, true, nameof(IsWebAuthorizationBusy));
        NotifyWebAccountActions();
        try
        {
            var priorCredential = LoadWebPlayerIdentity()?.AppCredential;
            var completingActivation = webPlayerIdentityService.PendingAuthorization?.State ==
                AppAuthorizationState.CredentialActivationPending;
            var result = await webPlayerIdentityService.CompleteAppAuthorizationAsync(cancellationToken);
            if (result.Status == PlayerIdentityRequestStatus.Succeeded)
            {
                if (result.Identity.DisplayName is not null)
                {
                    ApplyWebPlayerDisplayName(result.Identity.DisplayName);
                }
                WebAuthorizationMessage = Localization.Get("連携操作が完了しました。公開ユーザーと同期状態を確認してください。");
                if ((completingActivation || priorCredential != result.Identity.AppCredential) && webBestSyncCoordinator is not null)
                {
                    try
                    {
                        if (webBestSyncCoordinator.State.Enabled)
                        {
                            webBestSyncCoordinator.RequireReconciliation();
                            await webBestSyncCoordinator.SynchronizeAsync(cancellationToken);
                        }
                        else
                        {
                            await webBestSyncCoordinator.SetEnabledAsync(true, cancellationToken);
                        }
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        SettingsStatusMessage = Localization.Get("連携は完了しましたが、Webへの送信を開始できませんでした。アプリを再起動して送信状況を確認してください。");
                    }
                }
            }
            else
            {
                if (result.Status == PlayerIdentityRequestStatus.AuthenticationInvalid)
                {
                    ApplyWebAuthenticationInvalid();
                    WebAuthorizationMessage = Localization.Get("連携待ちが終了しました。「アカウントを作成・引き継ぐ」から同じ公開ユーザーへログインしてください。");
                }
                else
                {
                    WebAuthorizationMessage = Localization.Get("結果を確認できませんでした。保存済みの連携情報で結果を確認してください。");
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            WebAuthorizationMessage = Localization.Get("結果確認を中断しました。アプリで再確認できます。");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            WebAuthorizationMessage = Localization.Get("結果を確認できませんでした。保存済みの連携情報で結果を確認してください。");
        }
        finally
        {
            SetProperty(ref webAuthorizationBusy, false, nameof(IsWebAuthorizationBusy));
            NotifyWebAccountActions();
        }
    }

    public async Task CancelWebAuthorizationAsync(CancellationToken cancellationToken = default)
    {
        if (webPlayerIdentityService is not null)
        {
            try
            {
                await webPlayerIdentityService.CancelAppAuthorizationAsync(cancellationToken);
                WebAuthorizationMessage = Localization.Get(webPlayerIdentityService.PendingAuthorization is null
                    ? "連携をキャンセルしました。"
                    : "連携の結果を確認してください。保存済みの情報は保持しています。");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception exception) when (exception is System.Net.Http.HttpRequestException or
                TaskCanceledException or IOException or UnauthorizedAccessException or CryptographicException or JsonException)
            {
                WebAuthorizationMessage = Localization.Get("キャンセル結果を確認できませんでした。保存済みの情報で再確認できます。");
            }
            finally
            {
                NotifyWebAccountActions();
            }
        }
    }

    private void NotifyWebAccountActions()
    {
        OnPropertyChanged(nameof(WebAccountConnectVisibility));
        OnPropertyChanged(nameof(WebRegisteredActionsVisibility));
        OnPropertyChanged(nameof(WebAuthorizationPendingVisibility));
        OnPropertyChanged(nameof(CanBeginWebAuthorization));
        OnPropertyChanged(nameof(CanToggleWebSync));
        OnPropertyChanged(nameof(CanOpenPublicPlayerPage));
        OnPropertyChanged(nameof(WebBestAuthActionVisibility));
        OnPropertyChanged(nameof(WebSyncToggleLabel));
        OnPropertyChanged(nameof(CanReplaceWebBests));
        OnPropertyChanged(nameof(CanSyncWebBestsNow));
        OnPropertyChanged(nameof(CanDeletePublicBests));
        OnPropertyChanged(nameof(GoogleConnectVisibility));
        OnPropertyChanged(nameof(GoogleUnlinkVisibility));
        OnPropertyChanged(nameof(GoogleSettingsVisibility));
    }

    public async Task ForgetInvalidWebIdentityAsync(
        CancellationToken cancellationToken = default)
    {
        if (webBestSyncCoordinator is null || webPlayerIdentityService is null)
        {
            return;
        }
        var result = webPlayerIdentityService.ForgetInvalidIdentity();
        if (result.Status != PlayerIdentityRequestStatus.Succeeded)
        {
            SettingsStatusMessage = Localization.Get(
                "認証情報を削除できませんでした。ローカルの保存データは変更されていません。");
            return;
        }

        await webBestSyncCoordinator.SetEnabledAsync(false, cancellationToken);
        webBestSyncEnabledDirty = false;
        SetProperty(ref webBestSyncEnabled, false, nameof(WebBestSyncEnabled));
        ApplyWebPlayerDisplayName("Player");
        OnPropertyChanged(nameof(CanOpenPublicPlayerPage));
        NotifyWebAccountActions();
        SettingsStatusMessage = Localization.Get(
            "認証情報を削除しました。公開データの同期はOFFです。ローカルの保存データはそのまま利用できます。");
    }

    public Task SyncWebBestsNowAsync(CancellationToken cancellationToken = default) =>
        HasRegisteredWebIdentity
            ? webBestSyncCoordinator?.SynchronizeAsync(cancellationToken) ?? Task.CompletedTask
            : Task.CompletedTask;

    public Task DeletePublicBestsAsync(CancellationToken cancellationToken = default) =>
        HasRegisteredWebIdentity
            ? webBestSyncCoordinator?.DeletePublicBestsAsync(cancellationToken) ?? Task.CompletedTask
            : Task.CompletedTask;

    public Task ResumeWebBestSyncAsync(CancellationToken cancellationToken = default)
    {
        if (webBestSyncCoordinator?.State.Enabled != true)
        {
            return Task.CompletedTask;
        }
        webBestSyncTask = SafeWebBestSyncAsync(cancellationToken);
        return webBestSyncTask;
    }

    private void QueueWebBestSync()
    {
        if (webBestSyncCoordinator?.State.Enabled != true || applicationExitRequested)
        {
            return;
        }
        webBestSyncTask = SafeWebBestSyncAsync(webBestSyncCancellation.Token);
    }

    private async Task SafeWebBestSyncAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!HasRegisteredWebIdentity)
            {
                return;
            }
            if (webBestSyncCoordinator!.State.Enabled && webPlayerIdentityService is not null && HasRegisteredWebIdentity)
            {
                var result = await webPlayerIdentityService.GetCurrentPlayerAsync(cancellationToken);
                ApplyPlayerIdentityResult(result);
                if (result.Status is PlayerIdentityRequestStatus.AuthenticationInvalid or PlayerIdentityRequestStatus.CredentialChanged)
                {
                    return;
                }
            }
            await webBestSyncCoordinator.SynchronizeAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    internal void ApplyWebBestSyncState(WebBestSyncSnapshot state)
    {
        if (uiSynchronizationContext is not null &&
            !ReferenceEquals(SynchronizationContext.Current, uiSynchronizationContext))
        {
            uiSynchronizationContext.Post(_ => ApplyWebBestSyncStateCore(state), null);
            return;
        }

        ApplyWebBestSyncStateCore(state);
    }

    private void ApplyWebBestSyncStateCore(WebBestSyncSnapshot state)
    {
        if (!webBestSyncEnabledDirty || state.Status == WebBestSyncStatus.PublicBestsDeleted)
        {
            webBestSyncEnabledDirty = false;
            SetProperty(ref webBestSyncEnabled, state.Enabled, nameof(WebBestSyncEnabled));
        }
        webBestSyncStatus = state.Status;
        webBestSyncPendingCount = state.PendingCount;
        webBestSyncUnknownChartCount = state.UnknownChartCount;
        (WebBestSyncStatusTitle, WebBestSyncStatusMessage) = state.Status switch
        {
            WebBestSyncStatus.Disabled => (
                Localization.Get(HasRegisteredWebIdentity ? "送信停止中（公開は継続）" : "連携停止中"),
                ""),
            WebBestSyncStatus.Idle => (
                Localization.Get("同期済み"),
                ""),
            WebBestSyncStatus.Syncing => (
                Localization.Get("変更分を同期中"),
                ""),
            WebBestSyncStatus.Reconciling => (
                Localization.Get("自己ベストを同期中"),
                ""),
            WebBestSyncStatus.ErrorRetryable => (
                Localization.Get("同期できませんでした"),
                Localization.Get(
                    "ローカルの保存データには影響しません。通信状態を確認し、自動再試行をお待ちください。")),
            WebBestSyncStatus.AuthInvalid => (
                Localization.Get("認証情報の確認が必要です"),
                Localization.Get("確認が完了するまでWeb同期を停止しています。")),
            WebBestSyncStatus.PublicBestsDeleted => (
                Localization.Get("公開データなし"),
                ""),
            _ when state.UnknownChartCount > 0 => (
                Localization.Get("一部の譜面をあとで同期します"),
                ""),
            _ => (
                Localization.Get("同期待ち"),
                ""),
        };
        WebBestSyncLastSuccessDisplay = state.Status == WebBestSyncStatus.PublicBestsDeleted
            ? "—"
            : state.LastSuccessfulSyncAt is null
            ? Localization.Get("未同期")
            : state.LastSuccessfulSyncAt.Value.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss");
        WebBestSyncPendingDisplay = Localization.Format("未同期: {0:N0}譜面", state.PendingCount);
        WebBestSyncDetails = state.LastErrorCode ?? "";
        OnPropertyChanged(nameof(CanSyncWebBestsNow));
        OnPropertyChanged(nameof(CanDeletePublicBests));
        OnPropertyChanged(nameof(CanOpenPublicPlayerPage));
        OnPropertyChanged(nameof(WebBestAuthActionVisibility));
        NotifyWebAccountActions();
    }

    private bool ApplyPlayerIdentityResult(PlayerIdentityOperationResult result)
    {
        if (result.Status == PlayerIdentityRequestStatus.CredentialChanged ||
            result.Status == PlayerIdentityRequestStatus.AuthenticationInvalid &&
            !string.Equals(result.Identity.AppCredential, LoadWebPlayerIdentity()?.AppCredential, StringComparison.Ordinal))
        {
            return false;
        }
        if (result.Status == PlayerIdentityRequestStatus.Succeeded && result.Player is not null)
        {
            ApplyWebPlayerDisplayName(result.Player.DisplayName);
            OnPropertyChanged(nameof(CanOpenPublicPlayerPage));
            NotifyWebAccountActions();
            return true;
        }
        if (result.Status == PlayerIdentityRequestStatus.AuthenticationInvalid)
        {
            ApplyWebAuthenticationInvalid();
            return false;
        }

        SettingsStatusMessage = result.Status switch
        {
            PlayerIdentityRequestStatus.NetworkError or PlayerIdentityRequestStatus.ServerError =>
                Localization.Get(
                    "Web Player情報を更新できませんでした。通信状態を確認して再度お試しください。"),
            PlayerIdentityRequestStatus.LocalStorageError =>
                Localization.Get(
                    "認証情報を保存できませんでした。ローカルの保存データは変更されていません。"),
            _ => Localization.Get("公開プレイヤー名を更新できませんでした。入力内容を確認してください。"),
        };
        return false;
    }

    private void ApplyWebPlayerDisplayName(string displayName)
    {
        appliedWebPlayerDisplayName = displayName;
        webPlayerDisplayNameDirty = false;
        SetProperty(ref webPlayerDisplayName, displayName, nameof(WebPlayerDisplayName));
    }

    private void ApplyWebAuthenticationInvalid()
    {
        if (webBestSyncCoordinator is not null)
        {
            ApplyWebBestSyncState(
                webBestSyncCoordinator.State with
                {
                    Status = WebBestSyncStatus.AuthInvalid,
                    LastErrorCode = "AUTH_INVALID",
                });
        }
        SettingsStatusMessage = Localization.Get(
            "Web同期に使う認証情報を確認してください。新しいPlayerは自動作成されません。");
    }

    internal void RestoreUserSettings()
    {
        try
        {
            ApplyUserSettings(userSettingsStore.Load());
            SettingsStatusMessage = Localization.Get("変更内容は保存時に反映されます");
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException or
            ArgumentException or InvalidOperationException)
        {
            ApplyUserSettings(null);
            SettingsStatusMessage = Localization.Format(
                "保存済み設定を読み込めなかったため、初期値を使用しています。{0}",
                exception.Message);
        }
    }

    internal bool SaveUserSettings()
    {
        var settings = new UserSettings(
            StartMonitoringOnLaunch,
            NotifyUnresolvedResults,
            DefaultPlayStyle,
            StartupPage,
            Language,
            BestBrowseMode,
            BestLevelFilter,
            BestVersionFilter,
            BestGoalFilter,
            Theme);
        if (!settings.IsValid)
        {
            SettingsStatusMessage = Localization.Get("設定値を確認してから保存してください。");
            return false;
        }

        try
        {
            userSettingsStore.Save(settings);
            ApplyUserSettings(settings);
            SettingsStatusMessage = string.Equals(
                appliedLanguage,
                Localization.CurrentLanguage,
                StringComparison.Ordinal)
                ? Localization.Get("設定を保存しました。")
                : Localization.Get("設定を保存しました。言語変更を反映するためアプリを自動的に再起動します。");
            return true;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException)
        {
            SettingsStatusMessage = Localization.Format(
                "設定を保存できませんでした。{0}",
                exception.Message);
            return false;
        }
    }

    internal void SetLanguageChangeRestartFailureStatus(Exception? exception = null)
    {
        if (exception is not null)
        {
            releaseLog?.Error("language_change_restart_failed", exception);
        }
        SettingsStatusMessage = Localization.Format(
            "設定を保存しましたが、自動再起動に失敗しました。{0}",
            Localization.Get("アプリを手動で再起動してください。"));
    }

    internal void ResetUserSettings()
    {
        StartMonitoringOnLaunch = UserSettings.Defaults.StartMonitoringOnLaunch;
        NotifyUnresolvedResults = UserSettings.Defaults.NotifyUnresolvedResults;
        DefaultPlayStyle = UserSettings.Defaults.DefaultPlayStyle;
        StartupPage = UserSettings.Defaults.StartupPage;
        Language = UserSettings.Defaults.Language;
        Theme = UserSettings.Defaults.Theme;
        SettingsStatusMessage = Localization.Get("初期値に戻しました。保存すると反映されます。");
    }

    private void ApplyUserSettings(UserSettings? settings)
    {
        var effective = settings?.IsValid == true ? settings : UserSettings.Defaults;
        appliedStartMonitoringOnLaunch = effective.StartMonitoringOnLaunch;
        appliedNotifyUnresolvedResults = effective.NotifyUnresolvedResults;
        appliedDefaultPlayStyle = effective.DefaultPlayStyle;
        appliedStartupPage = effective.StartupPage;
        appliedLanguage = effective.Language;
        appliedTheme = effective.Theme;
        StartMonitoringOnLaunch = effective.StartMonitoringOnLaunch;
        NotifyUnresolvedResults = effective.NotifyUnresolvedResults;
        DefaultPlayStyle = effective.DefaultPlayStyle;
        StartupPage = effective.StartupPage;
        Language = effective.Language;
        Theme = effective.Theme;
        suppressBestBrowseStatePersistence = true;
        try
        {
            BestBrowseMode = effective.BestBrowseMode;
            BestLevelFilter = effective.BestLevel;
            BestVersionFilter = effective.BestVersion;
            BestGoalFilter = effective.BestGoal;
        }
        finally
        {
            suppressBestBrowseStatePersistence = false;
        }
        BestPlayStyleFilter = appliedDefaultPlayStyle;
        OnPropertyChanged(nameof(IsAutomaticMonitoringEnabled));
        OnPropertyChanged(nameof(MonitoringStartActionVisibility));

        if (!appliedNotifyUnresolvedResults)
        {
            ClearUnresolvedNotificationDisplay();
        }
    }

    private bool IsMonitoringStartInProgress =>
        monitoringStartFinished is not null;

    public void RequestApplicationExit()
    {
        if (applicationExitRequested)
        {
            return;
        }
        applicationExitRequested = true;
        OnPropertyChanged(nameof(IsApplicationExitRequested));
        OnPropertyChanged(nameof(CanStartMonitoring));
        OnPropertyChanged(nameof(CanRunDeveloperOperations));
        OnPropertyChanged(nameof(CanCheckForApplicationUpdate));
        OnPropertyChanged(nameof(CanDownloadAndApplyApplicationUpdate));
        OnPropertyChanged(nameof(IsUpdateProcessing));
        OnPropertyChanged(nameof(CanManagePersonalData));
        OnPropertyChanged(nameof(CanStartScreenshotImport));
        SetMonitoringState(MonitoringState.ShuttingDown, "終了処理中です。新しい監視を開始しません。");
        screenshotImportCancellation?.Cancel();
        monitoringCancellation?.Cancel();
        monitoringStartCancellation?.Cancel();
        automaticMonitoringCancellation?.Cancel();
        webBestSyncCancellation.Cancel();
    }

    public async Task<ApplicationUpdateResult?> CheckForApplicationUpdateAsync(
        CancellationToken cancellationToken = default)
    {
        if (!TryReserveApplicationUpdateOperation())
        {
            return null;
        }

        try
        {
            SetApplicationUpdateStatus(
                "アプリ更新を確認しています",
                "GitHub Releasesへ接続しています。通信に失敗しても現在のversionで通常利用を続けられます。",
                progress: 0);
            var result = await applicationUpdateService!.CheckForUpdatesAsync(cancellationToken);
            ApplyApplicationUpdateResult(result);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (!applicationExitRequested)
            {
                SetApplicationUpdateStatus(
                    "アプリ更新の確認をcancelしました",
                    "現在のversionで通常利用を続けられます。",
                    progress: 0);
            }
            return null;
        }
        catch (Exception exception)
        {
            var result = new ApplicationUpdateResult(
                ApplicationUpdateStatus.Failed,
                $"アプリ更新の確認に失敗しました。現在のversionで通常利用を続けられます。 {exception.Message}");
            ApplyApplicationUpdateResult(result);
            return result;
        }
        finally
        {
            ReleaseApplicationUpdateOperation();
        }
    }

    public async Task CheckAndApplyApplicationUpdateAsync(
        Func<Task> prepareExit,
        Func<Task> completeExit,
        Action forceExit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prepareExit);
        ArgumentNullException.ThrowIfNull(completeExit);
        ArgumentNullException.ThrowIfNull(forceExit);

        var result = await CheckForApplicationUpdateAsync(cancellationToken);
        if (result?.Status != ApplicationUpdateStatus.Available ||
            applicationExitRequested ||
            cancellationToken.IsCancellationRequested)
        {
            return;
        }

        await DownloadAndApplyApplicationUpdateAsync(
            prepareExit,
            completeExit,
            forceExit,
            cancellationToken);
    }

    public async Task DownloadAndApplyApplicationUpdateAsync(
        Func<Task> prepareExit,
        Func<Task> completeExit,
        Action forceExit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prepareExit);
        ArgumentNullException.ThrowIfNull(completeExit);
        ArgumentNullException.ThrowIfNull(forceExit);
        if (!TryReserveApplicationUpdateOperation())
        {
            return;
        }

        try
        {
            SetApplicationUpdateStatus(
                "アプリ更新をdownloadしています",
                "完了するまで現在のversionを使い続けます。",
                progress: 0);
            var downloaded = await applicationUpdateService!.DownloadAsync(
                progress => SetApplicationUpdateProgress(progress),
                cancellationToken);
            ApplyApplicationUpdateResult(downloaded);
            if (downloaded.Status != ApplicationUpdateStatus.Downloaded)
            {
                return;
            }

            SetApplicationUpdateStatus(
                "アプリ更新を適用しています",
                "監視、進行中の保存、capture runtimeを完全に終了してから再起動します。",
                progress: 100);
            var applied = await applicationUpdateService.ApplyAndRestartAsync(
                prepareExit,
                completeExit,
                forceExit,
                cancellationToken);
            ApplyApplicationUpdateResult(applied);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (!applicationExitRequested)
            {
                SetApplicationUpdateStatus(
                    "アプリ更新をcancelしました",
                    "現在のversionで通常利用を続けられます。",
                    progress: 0);
            }
        }
        catch (Exception exception)
        {
            ApplyApplicationUpdateResult(
                new ApplicationUpdateResult(
                    ApplicationUpdateStatus.Failed,
                    $"アプリ更新の適用に失敗しました。現在のversionで通常利用を続けられます。 {exception.Message}"));
        }
        finally
        {
            ReleaseApplicationUpdateOperation();
        }
    }

    public async Task WaitForOperationsAsync()
    {
#if DEBUG
        Task[] operations =
        [
            .. new[]
            {
                singleCaptureFinished?.Task,
                manualSaveFinished?.Task,
                continuousCaptureFinished?.Task,
                screenshotImportFinished?.Task,
                automaticMonitoringTask,
                monitoringStartFinished?.Task,
                webBestSyncTask,
            }.OfType<Task>(),
        ];
#else
        Task[] operations =
        [
            .. new[]
            {
                continuousCaptureFinished?.Task,
                screenshotImportFinished?.Task,
                automaticMonitoringTask,
                monitoringStartFinished?.Task,
                webBestSyncTask,
            }.OfType<Task>(),
        ];
#endif
        await Task.WhenAll(operations);
    }

    internal void SetMonitoringStartPending(bool value)
    {
        if (isMonitoringStartPending != value)
        {
            isMonitoringStartPending = value;
            OnPropertyChanged(nameof(CanStartMonitoring));
            OnPropertyChanged(nameof(CanStopMonitoring));
            OnPropertyChanged(nameof(CanRunDeveloperOperations));
            OnPropertyChanged(nameof(CanManagePersonalData));
        }
    }

    internal void SetReferenceDataUpdateInProgress(bool value)
    {
        if (referenceDataUpdateInProgress == value)
        {
            return;
        }

        referenceDataUpdateInProgress = value;
        OnPropertyChanged(nameof(IsUpdateProcessing));
        OnPropertyChanged(nameof(CanStartMonitoring));
        OnPropertyChanged(nameof(CanManagePersonalData));
        OnPropertyChanged(nameof(CanStartScreenshotImport));
    }

    internal void StartAutomaticMonitoring(nint ownerWindowHandle)
    {
        if (!IsAutomaticMonitoringEnabled ||
            applicationExitRequested ||
            automaticMonitoringTask is not null)
        {
            return;
        }

        automaticMonitoringCancellation = new CancellationTokenSource();
        automaticMonitoringTask = RunAutomaticMonitoringAsync(
            ownerWindowHandle,
            automaticMonitoringCancellation.Token);
    }

    private async Task RunAutomaticMonitoringAsync(
        nint ownerWindowHandle,
        CancellationToken cancellationToken)
    {
        var consecutiveDetections = 0;
        var consecutiveMisses = 0;
        try
        {
            while (!cancellationToken.IsCancellationRequested && !applicationExitRequested)
            {
                if (IsUpdateProcessing)
                {
                    consecutiveDetections = 0;
                    consecutiveMisses = 0;
                    automaticMonitoringWaitingForUpdate = true;
                    if (!IsContinuousCapturing && !IsMonitoringStartInProgress)
                    {
                        SetAutomaticBlocked(
                            "データを更新しています。終わりしだい自動記録を始めます。",
                            temporary: true);
                    }
                    await DelayAutomaticMonitoringAsync(cancellationToken);
                    continue;
                }

                if (automaticMonitoringWaitingForUpdate)
                {
                    automaticMonitoringWaitingForUpdate = false;
                    if (automaticMonitoringBlocked)
                    {
                        SetAutomaticBlocked(automaticMonitoringBlockReason);
                    }
                    else if (!automaticMonitoringManuallyStopped &&
                             !IsContinuousCapturing &&
                             !IsMonitoringStartInProgress)
                    {
                        SetAutomaticWaiting(
                            "更新処理が完了しました。DDR GRAND PRIX windowを待っています。");
                    }
                }

                if (automaticMonitoringManuallyStopped)
                {
                    consecutiveDetections = 0;
                    consecutiveMisses = 0;
                    if (!IsContinuousCapturing && !IsMonitoringStartInProgress)
                    {
                        SetMonitoringState(
                            MonitoringState.ManuallyStopped,
                            "手動停止済みです。このアプリセッション中は自動再開しません。明示的に監視開始できます。");
                    }
                    await DelayAutomaticMonitoringAsync(cancellationToken);
                    continue;
                }

                if (automaticMonitoringBlocked)
                {
                    consecutiveDetections = 0;
                    consecutiveMisses = 0;
                    if (!IsContinuousCapturing && !IsMonitoringStartInProgress)
                    {
                        SetAutomaticBlocked(automaticMonitoringBlockReason);
                    }
                    await DelayAutomaticMonitoringAsync(cancellationToken);
                    continue;
                }

                if (!IsContinuousCapturing && IsMonitoringStartInProgress)
                {
                    consecutiveDetections = 0;
                    consecutiveMisses = 0;
                    await DelayAutomaticMonitoringAsync(cancellationToken);
                    continue;
                }

                IReadOnlyList<DdrGpWindowCandidate> windows;
                string? detectionFailureReason = null;
                try
                {
                    windows = await ddrGpWindowEnumerator.EnumerateAsync(cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    releaseLog?.Error("automatic_monitoring_window_detection_failed", exception);
                    windows = [];
                    detectionFailureReason = "DDR GRAND PRIXを探しています。";
                }

                if (detectionFailureReason is not null)
                {
                    consecutiveDetections = 0;
                    if (IsContinuousCapturing)
                    {
                        consecutiveMisses++;
                    }
                    else
                    {
                        consecutiveMisses = 0;
                    }

                    if (!IsContinuousCapturing)
                    {
                        SetAutomaticWaiting(detectionFailureReason);
                    }
                    await DelayAutomaticMonitoringAsync(cancellationToken);
                    if (consecutiveMisses < automaticMonitoringOptions.RequiredConsecutiveMisses ||
                        !IsContinuousCapturing ||
                        IsStoppingCapture)
                    {
                        continue;
                    }
                }

                var candidates = windows
                    .Where(DdrGpWindowEnumerator.IsDdrGpTarget)
                    .ToList();
                if (IsContinuousCapturing)
                {
                    consecutiveDetections = 0;
                    if (automaticMonitoringManuallyStopped ||
                        activeMonitoringTargetHandle is not { } activeTargetHandle)
                    {
                        consecutiveMisses = 0;
                    }
                    else if (candidates.Any(candidate => candidate.Handle == activeTargetHandle))
                    {
                        consecutiveMisses = 0;
                    }
                    else
                    {
                        consecutiveMisses++;
                        if (consecutiveMisses >= automaticMonitoringOptions.RequiredConsecutiveMisses &&
                            !IsStoppingCapture)
                        {
                            consecutiveMisses = 0;
                            automaticMonitoringWindowLossStopInProgress = true;
                            try
                            {
                                await StopContinuousCaptureAsync(manualStop: false);
                                if (!applicationExitRequested &&
                                    !automaticMonitoringManuallyStopped &&
                                    !automaticMonitoringBlocked)
                                {
                                    SetAutomaticWaiting(
                                        "対象windowが消失したため安全に停止しました。再出現を待っています。");
                                }
                            }
                            catch (Exception exception)
                            {
                                releaseLog?.Error("automatic_monitoring_window_loss_stop_failed", exception);
                                SetAutomaticBlocked("自動記録を止められませんでした。もう一度お試しください。");
                            }
                        }
                    }

                    await DelayAutomaticMonitoringAsync(cancellationToken);
                    continue;
                }

                if (IsSaving || IsCapturing || IsStoppingCapture)
                {
                    consecutiveDetections = 0;
                    consecutiveMisses = 0;
                    await DelayAutomaticMonitoringAsync(cancellationToken);
                    continue;
                }

                if (!AreAutomaticMonitoringDatabasesReady(out var databaseReason))
                {
                    SetAutomaticBlocked(databaseReason);
                    await DelayAutomaticMonitoringAsync(cancellationToken);
                    continue;
                }

                if (automaticMonitoringRequiresWindowGap)
                {
                    consecutiveDetections = 0;
                    if (candidates.Count == 0)
                    {
                        automaticMonitoringRequiresWindowGap = false;
                        SetAutomaticWaiting(
                            "対象windowの消失を確認しました。再出現を待っています。");
                    }
                    else
                    {
                        SetAutomaticWaiting(
                            "対象windowの再出現を待っています。現在のwindowを推測して再接続しません。");
                    }
                    await DelayAutomaticMonitoringAsync(cancellationToken);
                    continue;
                }

                if (candidates.Count == 1)
                {
                    consecutiveDetections++;
                    consecutiveMisses = 0;
                    if (consecutiveDetections >=
                        automaticMonitoringOptions.RequiredConsecutiveDetections)
                    {
                        consecutiveDetections = 0;
                        BeginAutomaticMonitoringStart(
                            ownerWindowHandle,
                            candidates[0],
                            cancellationToken);
                    }
                }
                else
                {
                    consecutiveDetections = 0;
                    consecutiveMisses = 0;
                    SetAutomaticWaiting(
                        candidates.Count == 0
                            ? "DDR GRAND PRIX windowを待っています。"
                            : "DDR GRAND PRIXの画面が複数開いています。不要なウィンドウを閉じてください。");
                }

                await DelayAutomaticMonitoringAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            releaseLog?.Error("automatic_monitoring_failed", exception);
            SetAutomaticBlocked("自動記録を始められませんでした。アプリを再起動してお試しください。");
        }
        finally
        {
            var cancellation = automaticMonitoringCancellation;
            automaticMonitoringCancellation = null;
            cancellation?.Dispose();
        }
    }

    private void BeginAutomaticMonitoringStart(
        nint ownerWindowHandle,
        DdrGpWindowCandidate detectedTarget,
        CancellationToken automaticMonitoringCancellationToken)
    {
        if (applicationExitRequested ||
            IsUpdateProcessing ||
            automaticMonitoringManuallyStopped ||
            automaticMonitoringBlocked ||
            IsSaving || IsCapturing || IsContinuousCapturing || IsStoppingCapture ||
            IsMonitoringStartInProgress)
        {
            return;
        }

        SetMonitoringState(
            MonitoringState.Starting,
            "安定して検出したDDR GRAND PRIX windowへ監視を接続しています。");
        HasCaptureStatus = true;
        CaptureStatusTitle = "自動監視を開始しています";
        CaptureStatusMessage = "DDR GRAND PRIXの自動記録を準備しています。";
        _ = RunAutomaticMonitoringStartAsync(
            ownerWindowHandle,
            detectedTarget,
            automaticMonitoringCancellationToken);
    }

    private async Task RunAutomaticMonitoringStartAsync(
        nint ownerWindowHandle,
        DdrGpWindowCandidate detectedTarget,
        CancellationToken automaticMonitoringCancellationToken)
    {
        try
        {
            await StartContinuousCaptureAndSaveCoreAsync(
                ownerWindowHandle,
                defaultDatabasePaths.ScoreDatabasePath,
                defaultDatabasePaths.MasterDatabasePath,
                defaultDatabasePaths.JacketCatalogDatabasePath,
                automaticMonitoringCancellationToken,
                automaticWindowDetection: true,
                automaticStart: true,
                detectedTarget: detectedTarget);
        }
        catch (Exception exception)
        {
            releaseLog?.Error("automatic_monitoring_start_failed", exception);
            if (!applicationExitRequested)
            {
                SetAutomaticBlocked("自動記録を始められませんでした。アプリを再起動してお試しください。");
            }
        }
        finally
        {
            if (!applicationExitRequested)
            {
                if (automaticMonitoringManuallyStopped)
                {
                    SetMonitoringState(
                        MonitoringState.ManuallyStopped,
                        "手動停止済みです。このアプリセッション中は自動再開しません。明示的に監視開始できます。");
                }
                else if (CurrentMonitoringState is MonitoringState.CaptureFailed or
                         MonitoringState.DeviceLost or MonitoringState.WorkflowFailed or
                         MonitoringState.Blocked)
                {
                    SetAutomaticBlocked(MonitoringReason);
                }
                else if (CurrentMonitoringState is MonitoringState.TargetClosed or
                         MonitoringState.Resized or MonitoringState.Stopped)
                {
                    if (!automaticMonitoringWindowLossStopInProgress)
                    {
                        automaticMonitoringRequiresWindowGap = true;
                        SetAutomaticWaiting(CurrentMonitoringState is MonitoringState.TargetClosed or MonitoringState.Resized
                            ? MonitoringReason
                            : "ゲームを開き直すと、自動記録を再開します。");
                    }
                }
            }
            automaticMonitoringWindowLossStopInProgress = false;
        }
    }

    private async Task DelayAutomaticMonitoringAsync(CancellationToken cancellationToken) =>
        await Task.Delay(automaticMonitoringOptions.PollInterval, cancellationToken);

    private bool AreAutomaticMonitoringDatabasesReady(out string reason)
    {
        var masterInspection = repository.InspectMasterDatabase(
            defaultDatabasePaths.MasterDatabasePath);
        var catalogInspection = repository.InspectJacketCatalogDatabase(
            defaultDatabasePaths.JacketCatalogDatabasePath);
        ApplyMasterDatabaseInspection(masterInspection);
        ApplyJacketCatalogInspection(catalogInspection);
        if (masterInspection.IsCompatible && catalogInspection.IsCompatible)
        {
            reason = string.Empty;
            return true;
        }

        LogReferenceDataInspection(masterInspection, catalogInspection);
        reason = "曲・譜面の情報を読み込めないため、自動記録を始められません。アプリを再起動してください。解決しない場合は再インストールをお試しください。";
        return false;
    }

    private void SetAutomaticWaiting(string reason)
    {
        if (applicationExitRequested ||
            automaticMonitoringManuallyStopped ||
            automaticMonitoringBlocked ||
            IsUpdateProcessing ||
            IsContinuousCapturing ||
            IsMonitoringStartInProgress)
        {
            return;
        }

        HasCaptureStatus = true;
        CaptureStatusTitle = "自動監視は待機中です";
        CaptureStatusMessage = reason;
        SetMonitoringState(MonitoringState.WaitingForGame, reason);
    }

    private void SetAutomaticBlocked(string reason, bool temporary = false)
    {
        if (applicationExitRequested || IsContinuousCapturing)
        {
            return;
        }

        if (!temporary)
        {
            automaticMonitoringBlocked = true;
            automaticMonitoringBlockReason = string.IsNullOrWhiteSpace(reason) ? "—" : reason;
        }
        HasCaptureStatus = true;
        CaptureStatusTitle = "自動監視を開始できません";
        CaptureStatusMessage = reason;
        SetMonitoringState(MonitoringState.Blocked, reason);
    }

    private bool TryReserveDeveloperOperation()
    {
        if (!CanRunDeveloperOperations ||
            Interlocked.CompareExchange(ref monitoringOperationReserved, 1, 0) != 0)
        {
            return false;
        }

        OnPropertyChanged(nameof(CanRunDeveloperOperations));
        OnPropertyChanged(nameof(CanManagePersonalData));
        return true;
    }

    private bool TryReserveApplicationUpdateOperation()
    {
        if (!CanCheckForApplicationUpdate ||
            Interlocked.CompareExchange(ref applicationUpdateOperationReserved, 1, 0) != 0)
        {
            return false;
        }

        OnPropertyChanged(nameof(IsApplicationUpdateBusy));
        OnPropertyChanged(nameof(IsUpdateProcessing));
        OnPropertyChanged(nameof(CanCheckForApplicationUpdate));
        OnPropertyChanged(nameof(CanDownloadAndApplyApplicationUpdate));
        OnPropertyChanged(nameof(CanStartMonitoring));
        OnPropertyChanged(nameof(CanManagePersonalData));
        OnPropertyChanged(nameof(CanStartScreenshotImport));
        return true;
    }

    private void ReleaseApplicationUpdateOperation()
    {
        Interlocked.Exchange(ref applicationUpdateOperationReserved, 0);
        OnPropertyChanged(nameof(IsApplicationUpdateBusy));
        OnPropertyChanged(nameof(IsUpdateProcessing));
        OnPropertyChanged(nameof(CanCheckForApplicationUpdate));
        OnPropertyChanged(nameof(CanDownloadAndApplyApplicationUpdate));
        OnPropertyChanged(nameof(CanStartMonitoring));
        OnPropertyChanged(nameof(CanManagePersonalData));
        OnPropertyChanged(nameof(CanStartScreenshotImport));
    }

    private void ApplyApplicationUpdateResult(ApplicationUpdateResult result)
    {
        applicationUpdateAvailable = result.Status is
            ApplicationUpdateStatus.Available or
            ApplicationUpdateStatus.Downloaded or
            ApplicationUpdateStatus.ReadyToRestart;
        applicationUpdateDownloaded = result.Status is
            ApplicationUpdateStatus.Downloaded or
            ApplicationUpdateStatus.ReadyToRestart;
        ApplicationUpdateVersion = result.Version ?? "";
        SetApplicationUpdateStatus(
            result.Status switch
            {
                ApplicationUpdateStatus.Unsupported => "アプリ更新は利用できません",
                ApplicationUpdateStatus.NoUpdate => "アプリ更新はありません",
                ApplicationUpdateStatus.Available => "アプリ更新があります",
                ApplicationUpdateStatus.Downloaded => "アプリ更新を準備しました",
                ApplicationUpdateStatus.ReadyToRestart => "アプリ更新を適用しました",
                _ => "アプリ更新に失敗しました",
            },
            result.Message,
            result.Status is ApplicationUpdateStatus.Available or ApplicationUpdateStatus.Downloaded
                ? applicationUpdateProgress
                : result.Status == ApplicationUpdateStatus.ReadyToRestart ? 100 : 0);
        OnPropertyChanged(nameof(CanDownloadAndApplyApplicationUpdate));
    }

    private void SetApplicationUpdateStatus(
        string title,
        string message,
        int progress)
    {
        ApplicationUpdateStatusTitle = title;
        ApplicationUpdateStatusMessage = message;
        ApplicationUpdateProgress = Math.Clamp(progress, 0, 100);
        HasApplicationUpdateStatus = true;
    }

    private void SetApplicationUpdateProgress(int progress)
    {
        if (uiSynchronizationContext is null ||
            ReferenceEquals(SynchronizationContext.Current, uiSynchronizationContext))
        {
            ApplicationUpdateProgress = Math.Clamp(progress, 0, 100);
            return;
        }

        uiSynchronizationContext.Post(
            _ => ApplicationUpdateProgress = Math.Clamp(progress, 0, 100),
            null);
    }

    private bool TryReserveMonitoringOperation()
    {
        if (Interlocked.CompareExchange(ref monitoringOperationReserved, 1, 0) != 0)
        {
            return false;
        }

        OnPropertyChanged(nameof(CanRunDeveloperOperations));
        return true;
    }

    private void ReleaseOperationReservation()
    {
        Interlocked.Exchange(ref monitoringOperationReserved, 0);
        OnPropertyChanged(nameof(CanRunDeveloperOperations));
        OnPropertyChanged(nameof(CanManagePersonalData));
    }

    private bool TryReservePersonalDataOperation(bool allowLiveCapture = false)
    {
        if (!(allowLiveCapture ? CanReplaceWebBests : CanManagePersonalData) ||
            Interlocked.CompareExchange(ref personalDataOperationReserved, 1, 0) != 0)
        {
            return false;
        }

        OnPropertyChanged(nameof(IsPersonalDataOperationBusy));
        OnPropertyChanged(nameof(CanManagePersonalData));
        OnPropertyChanged(nameof(CanStartScreenshotImport));
        OnPropertyChanged(nameof(CanReplaceWebBests));
        NotifyWebAccountActions();
        return true;
    }

    private void ReleasePersonalDataOperation()
    {
        Interlocked.Exchange(ref personalDataOperationReserved, 0);
        OnPropertyChanged(nameof(IsPersonalDataOperationBusy));
        OnPropertyChanged(nameof(CanManagePersonalData));
        OnPropertyChanged(nameof(CanStartScreenshotImport));
        OnPropertyChanged(nameof(CanReplaceWebBests));
        NotifyWebAccountActions();
    }

    public void RestoreSavedPaths() =>
        RestoreSavedPathsAsync().GetAwaiter().GetResult();

    public async Task RestoreSavedPathsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            defaultDatabasePaths.EnsureDefaultDirectories();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            releaseLog?.Error("startup_directory_preparation_failed", exception);
            ShowStartupDataFailure();
            HasSaveStatus = true;
            SaveStatusTitle = "既定の保存先を準備できませんでした";
            SaveStatusMessage =
                $"保存先のdirectoryを作成できません。表示された既定pathを確認してください。{exception.Message}";
            return;
        }

        RestoreUserSettings();

        ViewerPathSelection? selection = null;
        if (pathStore is not null)
        {
            try
            {
                selection = pathStore.Load();
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                releaseLog?.Error("startup_saved_paths_failed", exception);
                HasSaveStatus = true;
                SaveStatusTitle = "保存済みpathを読み込めませんでした";
                SaveStatusMessage = $"保存済みpathを使用せず、既定pathを使います。{exception.Message}";
            }
        }

        ScoreDatabasePath = SafeFullPath(defaultDatabasePaths.ScoreDatabasePath);
        MasterDatabasePath = SafeFullPath(defaultDatabasePaths.MasterDatabasePath);
        var masterInspection = repository.InspectMasterDatabase(
            defaultDatabasePaths.MasterDatabasePath);
        var catalogInspection = repository.InspectJacketCatalogDatabase(
            defaultDatabasePaths.JacketCatalogDatabasePath);
        ApplyMasterDatabaseInspection(masterInspection);
        ApplyJacketCatalogInspection(catalogInspection);
        if (!masterInspection.IsCompatible || !catalogInspection.IsCompatible)
        {
            ClearLoadedData();
            HasSaveStatus = true;
            SaveStatusTitle = "master DBを使用できません";
            SaveStatusMessage = LogReferenceDataInspection(masterInspection, catalogInspection) +
                " 起動時のscore DB初期化、解析、正式保存を開始しません。";
            ShowStartupDataFailure();
            if (selection is not null && !MatchesDefaultDatabasePaths(selection))
            {
                SaveStatusMessage +=
                    $" 保存済みpathは使用せず、現在の{defaultDatabasePaths.Environment}既定DBだけを使用しました。";
            }
            return;
        }

        ScoreDatabaseInitializationResult initialization;
        try
        {
            initialization = await scoreDatabaseInitializer.InitializeIfMissingAsync(
                defaultDatabasePaths.ScoreDatabasePath,
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception)
        {
            releaseLog?.Error("startup_score_database_initialization_failed", exception);
            initialization = new ScoreDatabaseInitializationResult(
                false,
                false,
                $"score DBの初期化処理に失敗しました。{exception.Message}");
        }
        if (!initialization.Succeeded)
        {
            ClearLoadedData();
            HasSaveStatus = true;
            releaseLog?.Information("startup_score_database_initialization", initialization.Message);
            ShowStartupDataFailure();
            SaveStatusTitle = "score DBを準備できませんでした";
            SaveStatusMessage =
                $"{initialization.Message} 起動時の解析・正式保存を開始しません。";
            if (selection is not null && !MatchesDefaultDatabasePaths(selection))
            {
                SaveStatusMessage +=
                    $" 保存済みpathは使用せず、現在の{defaultDatabasePaths.Environment}既定DBだけを使用しました。";
            }
            return;
        }

        Load(
            defaultDatabasePaths.ScoreDatabasePath,
            defaultDatabasePaths.MasterDatabasePath,
            defaultDatabasePaths.JacketCatalogDatabasePath,
            persist: true);

        if (selection is not null && !MatchesDefaultDatabasePaths(selection))
        {
            HasSaveStatus = true;
            SaveStatusTitle = "保存済みpathは使用しませんでした";
            SaveStatusMessage =
                $"保存済みpathが現在の{defaultDatabasePaths.Environment}既定pathと一致しないため、現在の環境の既定DBだけを使用しました。";
        }
    }

    private void ShowStartupDataFailure()
    {
        StatusTitle = "データを読み込めませんでした";
        StatusMessage = "アプリを再起動してください。解決しない場合は再インストールをお試しください。";
    }

    public void ApplyReferenceDataSetUpdateResult(ReferenceDataSetUpdateResult result)
    {
        HasSaveStatus = true;
        SaveStatusTitle = result.Status switch
        {
            ReferenceDataSetUpdateStatus.Installed => "reference DBを初回配置しました",
            ReferenceDataSetUpdateStatus.Updated => "reference DBを更新しました",
            ReferenceDataSetUpdateStatus.Unchanged => "reference DBの更新を確認しました",
            ReferenceDataSetUpdateStatus.DowngradeRejected => "reference DB更新を拒否しました",
            ReferenceDataSetUpdateStatus.Failed => "reference DBを更新できませんでした",
            _ => "reference DBの状態を確認しました",
        };
        SaveStatusMessage =
            $"{result.Message} 正式個人スコアDBとsettingsは変更していません。";
    }

    public Task StartConfiguredContinuousCaptureAndSaveAsync(
        nint ownerWindowHandle,
        CancellationToken cancellationToken = default) =>
        StartContinuousCaptureAndSaveCoreAsync(
            ownerWindowHandle,
            defaultDatabasePaths.ScoreDatabasePath,
            defaultDatabasePaths.MasterDatabasePath,
            defaultDatabasePaths.JacketCatalogDatabasePath,
            cancellationToken,
            automaticWindowDetection: true);

#if DEBUG
    public async Task CaptureOneFrameAsync(
        nint ownerWindowHandle,
        CancellationToken cancellationToken = default)
    {
        if (!TryReserveDeveloperOperation())
        {
            return;
        }

        try
        {
            if (captureService is null)
            {
                HasCaptureStatus = true;
                CaptureStatusTitle = "画面キャプチャを利用できません";
                CaptureStatusMessage = "capture serviceが構成されていません。";
                return;
            }

            IsCapturing = true;
            var captureFinished = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            singleCaptureFinished = captureFinished;
            HasCaptureStatus = true;
            CaptureStatusTitle = "対象windowを選択してください";
            CaptureStatusMessage = "選択したwindowから1フレームだけ取得します。解析やDB保存は実行しません。";
            try
            {
                var result = await captureService.CaptureAsync(ownerWindowHandle, cancellationToken);
                CaptureStatusTitle = result.Status switch
                {
                    CaptureOperationStatus.Saved => "1フレームを保存しました",
                    CaptureOperationStatus.Cancelled => "画面キャプチャをキャンセルしました",
                    CaptureOperationStatus.Unsupported => "画面キャプチャを利用できません",
                    CaptureOperationStatus.AccessDenied => "画面キャプチャが拒否されました",
                    CaptureOperationStatus.TargetClosed => "対象windowが終了しました",
                    CaptureOperationStatus.InvalidSize => "対象windowを取得できません",
                    CaptureOperationStatus.Resized => "対象windowのサイズが変わりました",
                    CaptureOperationStatus.DeviceLost => "GPU deviceが失われました",
                    CaptureOperationStatus.WriteFailed => "キャプチャ出力に失敗しました",
                    _ => "1フレーム取得に失敗しました",
                };
                CaptureStatusMessage = result.UserMessage;
            }
            finally
            {
                IsCapturing = false;
                if (ReferenceEquals(singleCaptureFinished, captureFinished))
                {
                    singleCaptureFinished = null;
                }
                captureFinished.TrySetResult();
            }
        }
        finally
        {
            ReleaseOperationReservation();
        }
    }

    public async Task StartContinuousCaptureAsync(
        nint ownerWindowHandle,
        CancellationToken cancellationToken = default)
    {
        if (applicationExitRequested || cancellationToken.IsCancellationRequested ||
            !TryReserveDeveloperOperation())
        {
            return;
        }

        try
        {
            await StartContinuousCaptureCoreAsync(
                ownerWindowHandle,
                null,
                null,
                null,
                cancellationToken,
                automaticWindowDetection: false,
                automaticStart: false,
                suppliedDetectedTarget: null);
        }
        finally
        {
            ReleaseOperationReservation();
        }
    }
#endif

    public async Task StartContinuousCaptureAndSaveAsync(
        nint ownerWindowHandle,
        string scoreDatabasePath,
        string masterDatabasePath,
        CancellationToken cancellationToken = default)
    {
        await StartContinuousCaptureAndSaveCoreAsync(
            ownerWindowHandle,
            scoreDatabasePath,
            masterDatabasePath,
            catalogDatabasePath: null,
            cancellationToken: cancellationToken,
            automaticWindowDetection: false);
    }

    public async Task StartContinuousCaptureAndSaveAsync(
        nint ownerWindowHandle,
        string scoreDatabasePath,
        string masterDatabasePath,
        string catalogDatabasePath,
        CancellationToken cancellationToken = default)
    {
        await StartContinuousCaptureAndSaveCoreAsync(
            ownerWindowHandle,
            scoreDatabasePath,
            masterDatabasePath,
            catalogDatabasePath,
            cancellationToken,
            automaticWindowDetection: false);
    }

    private async Task StartContinuousCaptureAndSaveCoreAsync(
        nint ownerWindowHandle,
        string scoreDatabasePath,
        string masterDatabasePath,
        string? catalogDatabasePath,
        CancellationToken cancellationToken,
        bool automaticWindowDetection,
        bool automaticStart = false,
        DdrGpWindowCandidate? detectedTarget = null)
    {
        if (applicationExitRequested || IsSaving || IsUpdateProcessing ||
            cancellationToken.IsCancellationRequested)
        {
            return;
        }
        if (!TryReserveMonitoringOperation())
        {
            if (automaticStart)
            {
                SetAutomaticWaiting(
                    "別の処理が終わるのを待っています。");
            }
            return;
        }
        if (!automaticStart)
        {
            automaticMonitoringBlocked = false;
            automaticMonitoringBlockReason = "—";
            automaticMonitoringRequiresWindowGap = false;
        }
        IsSaving = true;
        OnPropertyChanged(nameof(CanStartMonitoring));

        using var startCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        var startFinished = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        monitoringStartCancellation = startCancellation;
        monitoringStartFinished = startFinished;
        OnPropertyChanged(nameof(CanStartMonitoring));
        OnPropertyChanged(nameof(CanStopMonitoring));
        try
        {
            await StartContinuousCaptureCoreAsync(
                ownerWindowHandle,
                scoreDatabasePath,
                masterDatabasePath,
                catalogDatabasePath,
                startCancellation.Token,
                automaticWindowDetection,
                automaticStart,
                detectedTarget);
        }
        finally
        {
            if (ReferenceEquals(monitoringStartCancellation, startCancellation))
            {
                monitoringStartCancellation = null;
            }
            if (ReferenceEquals(monitoringStartFinished, startFinished))
            {
                monitoringStartFinished = null;
            }
            startFinished.TrySetResult();
            OnPropertyChanged(nameof(CanStartMonitoring));
            OnPropertyChanged(nameof(CanStopMonitoring));
            IsSaving = false;
            ReleaseOperationReservation();
        }
    }

    private async Task StartContinuousCaptureCoreAsync(
        nint ownerWindowHandle,
        string? scoreDatabasePath,
        string? masterDatabasePath,
        string? catalogDatabasePath,
        CancellationToken cancellationToken,
        bool automaticWindowDetection,
        bool automaticStart,
        DdrGpWindowCandidate? suppliedDetectedTarget)
    {
        if (applicationExitRequested || cancellationToken.IsCancellationRequested)
        {
            return;
        }
        if (IsUpdateProcessing)
        {
            if (automaticStart)
            {
                SetAutomaticBlocked(
                    "データを更新しています。終わりしだい自動記録を始めます。",
                    temporary: true);
            }
            return;
        }
        if (IsSaving && scoreDatabasePath is null)
        {
            HasCaptureStatus = true;
            CaptureStatusTitle = "保存処理中です";
            CaptureStatusMessage = "保存完了後に監視を開始してください。";
            return;
        }
        if (IsStoppingCapture)
        {
            HasCaptureStatus = true;
            CaptureStatusTitle = "連続キャプチャを停止しています";
            CaptureStatusMessage = "停止完了後にもう一度開始してください。";
            if (automaticStart)
            {
                SetAutomaticWaiting(CaptureStatusMessage);
            }
            return;
        }
        if (IsContinuousCapturing)
        {
            HasCaptureStatus = true;
            CaptureStatusTitle = "連続キャプチャは開始済みです";
            CaptureStatusMessage = "現在のsessionを停止してから再選択してください。";
            return;
        }
        if (IsCapturing)
        {
            HasCaptureStatus = true;
            CaptureStatusTitle = "1フレーム取得中です";
            CaptureStatusMessage = "取得完了後に連続キャプチャを開始してください。";
            return;
        }
        if (continuousCaptureService is null)
        {
            HasCaptureStatus = true;
            releaseLog?.Information("monitoring_unavailable", "Continuous capture service is missing.");
            CaptureStatusTitle = "監視開始に失敗しました";
            CaptureStatusMessage = "自動記録を始められませんでした。アプリを再起動してお試しください。";
            if (automaticStart)
            {
                SetAutomaticBlocked(CaptureStatusMessage);
            }
            return;
        }

        ITargetedMonitoringContinuousCaptureService? targetedMonitoringService = null;
        var liveTargetedMonitoringService = liveMonitoringService;
        var useLiveMonitoring = automaticWindowDetection && liveTargetedMonitoringService is not null;
        DdrGpWindowCandidate? detectedTarget = suppliedDetectedTarget;
        if (automaticWindowDetection)
        {
            targetedMonitoringService = continuousCaptureService as
                ITargetedMonitoringContinuousCaptureService;
            if (!useLiveMonitoring && targetedMonitoringService is null)
            {
                HasCaptureStatus = true;
                CaptureStatusTitle = "監視を開始できません";
                releaseLog?.Information("monitoring_unavailable", "Targeted capture service is missing.");
                CaptureStatusMessage = "自動記録を始められませんでした。アプリを再起動してお試しください。";
                SetMonitoringState(MonitoringState.Stopped, CaptureStatusMessage);
                return;
            }

            ResetMonitoringSession();
            SetMonitoringState(
                automaticStart
                    ? MonitoringState.Starting
                    : MonitoringState.SelectingTarget,
                automaticStart
                    ? "安定して検出したDDR GRAND PRIX windowへ監視を接続しています。"
                    : "DDR GRAND PRIXを探しています。");
            HasCaptureStatus = true;
            CaptureStatusTitle = automaticStart
                ? "監視開始中"
                : "DDR GRAND PRIXを探しています。";
            CaptureStatusMessage = automaticStart
                ? "DDR GRAND PRIXの自動記録を準備しています。"
                : "DDR GRAND PRIXを探しています。";

            if (detectedTarget is null)
            {
                IReadOnlyList<DdrGpWindowCandidate> windows;
                try
                {
                    windows = await ddrGpWindowEnumerator.EnumerateAsync(cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    releaseLog?.Error("monitoring_window_detection_failed", exception);
                    const string reason = "自動記録を始められませんでした。アプリを再起動してお試しください。";
                    HasCaptureStatus = true;
                    CaptureStatusTitle = "監視を開始できません";
                    CaptureStatusMessage = reason;
                    SetMonitoringState(
                        automaticStart ? MonitoringState.Blocked : MonitoringState.CaptureFailed,
                        reason);
                    if (automaticStart)
                    {
                        automaticMonitoringBlocked = true;
                        automaticMonitoringBlockReason = reason;
                    }
                    return;
                }

                var candidates = windows
                    .Where(DdrGpWindowEnumerator.IsDdrGpTarget)
                    .ToList();
                if (candidates.Count == 0)
                {
                    var reason =
                        "DDR GRAND PRIX（1280×720）が見つかりません。ゲームを起動して画面サイズを確認してください。";
                    HasCaptureStatus = true;
                    CaptureStatusTitle = "監視を開始できません";
                    CaptureStatusMessage = reason;
                    SetMonitoringState(
                        automaticStart ? MonitoringState.WaitingForGame : MonitoringState.Stopped,
                        reason);
                    return;
                }
                if (candidates.Count > 1)
                {
                    releaseLog?.Information("monitoring_window_detection", $"eligible_windows={candidates.Count}");
                    const string reason = "DDR GRAND PRIXの画面が複数開いています。不要なウィンドウを閉じてください。";
                    HasCaptureStatus = true;
                    CaptureStatusTitle = "監視を開始できません";
                    CaptureStatusMessage = reason;
                    SetMonitoringState(
                        automaticStart ? MonitoringState.WaitingForGame : MonitoringState.Stopped,
                        reason);
                    return;
                }

                detectedTarget = candidates[0];
            }

            MonitoringTarget = detectedTarget.DisplayName;
            MonitoringTargetSize =
                $"{detectedTarget.ClientWidth} x {detectedTarget.ClientHeight}";
        }

        if (scoreDatabasePath is not null &&
            (masterDatabasePath is null ||
             !ValidateMasterDatabasesForSave(masterDatabasePath, catalogDatabasePath)))
        {
            return;
        }

        if (!automaticWindowDetection)
        {
            ResetMonitoringSession();
            SetMonitoringState(MonitoringState.SelectingTarget, "対象windowの選択を待っています。");
        }
        else if (automaticStart)
        {
            SetMonitoringState(
                MonitoringState.Starting,
                "検出したDDR GRAND PRIX windowへ監視を接続しています。");
        }
        IsContinuousCapturing = true;
        continuousCaptureFinished = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var sessionId = Interlocked.Increment(ref monitoringSessionSequence);
        Volatile.Write(ref activeMonitoringSession, sessionId);
        var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        monitoringCancellation = sessionCancellation;
        activeMonitoringTargetHandle = detectedTarget?.Handle;
        activeLiveMonitoringService = useLiveMonitoring
            ? liveTargetedMonitoringService
            : null;
        HasCaptureStatus = true;
        CaptureStatusTitle = automaticWindowDetection
            ? "監視開始中"
            : "対象windowを選択してください";
        CaptureStatusMessage =
            useLiveMonitoring
                ? "1秒ごとにRESULTSとSCOREを確認し、SCOREが2回安定した候補だけを解析・正式保存します。画像は保管しません。"
                : automaticWindowDetection
                    ? "検出したwindowを明示停止まで取得し、完成manifestだけを解析・正式保存境界へ渡します。"
                : scoreDatabasePath is null
                    ? "選択したwindowを明示停止まで取得します。解析やDB保存は実行しません。"
                    : "選択したwindowを明示停止まで取得し、完成manifestだけを解析・正式保存境界へ渡します。";
        try
        {
            var progress = new CallbackProgress<CaptureSessionProgress>(
                value => ApplyMonitoringProgress(sessionId, value),
                uiSynchronizationContext);
            var result = useLiveMonitoring
                ? await liveTargetedMonitoringService!.RunAsync(
                    detectedTarget!.Handle,
                    detectedTarget.TargetInfo,
                    progress,
                    (frame, observation, context, token) => ProcessLiveCandidateAsync(
                        sessionId,
                        scoreDatabasePath!,
                        masterDatabasePath!,
                        catalogDatabasePath,
                        frame,
                        observation,
                        context,
                        token),
                    sessionCancellation.Token)
                : automaticWindowDetection
                ? await targetedMonitoringService!.RunAsync(
                    detectedTarget!.Handle,
                    detectedTarget.TargetInfo,
                    progress,
                    sessionCancellation.Token)
                : continuousCaptureService is IMonitoringContinuousCaptureService monitoringService
                    ? await monitoringService.RunAsync(
                        ownerWindowHandle,
                        progress,
                        sessionCancellation.Token)
                    : await continuousCaptureService.RunAsync(
                        ownerWindowHandle,
                        sessionCancellation.Token);
            CaptureStatusTitle = result.Status switch
            {
                CaptureOperationStatus.Cancelled when useLiveMonitoring => "監視を停止しました",
                CaptureOperationStatus.Saved => "連続キャプチャを保存しました",
                CaptureOperationStatus.Cancelled => "連続キャプチャをキャンセルしました",
                CaptureOperationStatus.Unsupported => "画面キャプチャを利用できません",
                CaptureOperationStatus.AccessDenied => "画面キャプチャが拒否されました",
                CaptureOperationStatus.TargetClosed => "対象windowが終了しました",
                CaptureOperationStatus.InvalidSize => "対象windowを取得できません",
                CaptureOperationStatus.Resized => "対象windowのサイズが変わりました",
                CaptureOperationStatus.DeviceLost => "GPU deviceが失われました",
                CaptureOperationStatus.WriteFailed => "session outputに失敗しました",
                CaptureOperationStatus.AlreadyRunning => "連続キャプチャは開始済みです",
                _ => "連続キャプチャに失敗しました",
            };
            CaptureStatusMessage = result.UserMessage;
            if (!useLiveMonitoring &&
                result.Status == CaptureOperationStatus.Saved
                && result.Output is not null
                && scoreDatabasePath is not null
                && masterDatabasePath is not null)
            {
                if (!sessionCancellation.IsCancellationRequested &&
                    !applicationExitRequested)
                {
                    await RunCaptureSaveWorkflowAsync(
                        result.Output.ManifestPath,
                        scoreDatabasePath,
                        masterDatabasePath,
                        catalogDatabasePath,
                        sessionId,
                        sessionCancellation.Token);
                }
                else
                {
                    ApplyCaptureCompletion(sessionId, result);
                }
            }
            else
            {
                ApplyCaptureCompletion(sessionId, result);
            }
        }
        catch (OperationCanceledException) when (
            sessionCancellation.IsCancellationRequested || applicationExitRequested)
        {
            if (!applicationExitRequested)
            {
                ApplyCaptureCompletion(
                    sessionId,
                    new CaptureSessionOperationResult(
                        CaptureOperationStatus.Cancelled,
                        "自動記録を止めました。"));
            }
        }
        catch (Exception exception)
        {
            releaseLog?.Error("monitoring_capture_failed", exception);
            if (!applicationExitRequested)
            {
                var message = CurrentMonitoringState == MonitoringState.Monitoring
                    ? "ゲーム画面を取得できなくなったため、自動記録を止めました。タスクトレイから「自動記録を始める」をお試しください。"
                    : "自動記録を始められませんでした。アプリを再起動してお試しください。";
                CaptureStatusTitle = "capture失敗";
                CaptureStatusMessage = message;
                SetMonitoringState(MonitoringState.CaptureFailed, message);
            }
        }
        finally
        {
            IsContinuousCapturing = false;
            IsStoppingCapture = false;
            if (Volatile.Read(ref activeMonitoringSession) == sessionId)
            {
                Volatile.Write(ref activeMonitoringSession, 0);
            }
            if (ReferenceEquals(monitoringCancellation, sessionCancellation))
            {
                monitoringCancellation = null;
            }
            if (ReferenceEquals(activeLiveMonitoringService, liveTargetedMonitoringService))
            {
                activeLiveMonitoringService = null;
            }
            activeMonitoringTargetHandle = null;
            sessionCancellation.Dispose();
            continuousCaptureFinished?.TrySetResult();
            continuousCaptureFinished = null;
        }
    }

    private async Task RunCaptureSaveWorkflowAsync(
        string manifestPath,
        string scoreDatabasePath,
        string masterDatabasePath,
        string? catalogDatabasePath,
        long sessionId,
        CancellationToken cancellationToken)
    {
        if (!CanRunMonitoringWork(sessionId, cancellationToken))
        {
            return;
        }

        HasSaveStatus = true;
        SaveStatusTitle = "キャプチャを解析しています";
        SaveStatusMessage = "confirmed eventを取得順に1件ずつ正式保存境界で処理しています。";
        try
        {
            if (!ValidateMasterDatabasesForSave(masterDatabasePath, catalogDatabasePath) ||
                !CanRunMonitoringWork(sessionId, cancellationToken))
            {
                return;
            }
            if (captureSaveWorkflowRunner is null)
            {
                SaveStatusTitle = "自動保存workflowを利用できません";
                SaveStatusMessage = "capture save workflow runnerが構成されていません。";
                RecordWorkflowFailure(SaveStatusMessage);
                return;
            }
            var result = await captureSaveWorkflowRunner.RunAsync(
                manifestPath,
                scoreDatabasePath,
                masterDatabasePath,
                cancellationToken);
            if (!CanRunMonitoringWork(sessionId, cancellationToken))
            {
                return;
            }
            if (result.Status is not ("completed" or "workflow_failed"))
            {
                SaveStatusTitle = "キャプチャ解析に失敗しました";
                SaveStatusMessage = result.Reasons.Count == 0
                    ? "解析結果を取得できませんでした。"
                    : string.Join(" / ", result.Reasons);
                RecordWorkflowResult(result, workflowFailed: true);
                return;
            }

            if (result.SavedPlayIds.Count > 0)
            {
                var data = catalogDatabasePath is null
                    ? repository.Load(scoreDatabasePath, masterDatabasePath)
                    : repository.Load(scoreDatabasePath, masterDatabasePath, catalogDatabasePath);
                if (result.SavedPlayIds.Any(id => data.Plays.All(play => play.PlayId != id)))
                {
                    SaveStatusTitle = "保存結果を確認できませんでした";
                    SaveStatusMessage = "transaction後のread-only再読込で保存済みplayを確認できませんでした。";
                    RecordWorkflowFailure(SaveStatusMessage);
                    return;
                }
                ApplyData(data);
                if (string.IsNullOrWhiteSpace(data.CatalogDatabasePath))
                {
                    PersistPathsIfConfigured(data.ScoreDatabasePath, data.MasterDatabasePath, persist: true);
                }
                else
                {
                    PersistPathsIfConfigured(
                        data.ScoreDatabasePath,
                        data.MasterDatabasePath,
                        data.CatalogDatabasePath,
                        persist: true);
                }
                QueueWebBestSync();
            }

            if (result.Status == "workflow_failed")
            {
                SaveStatusTitle = result.SavedPlayIds.Count > 0
                    ? Localization.Format(
                        "{0}件を保存し、一部の保存処理に失敗しました",
                        result.SavedPlayIds.Count)
                    : "保存workflowに失敗しました";
                var reasons = result.Reasons.Count == 0
                    ? "失敗理由を取得できませんでした。"
                    : string.Join(" / ", result.Reasons);
                SaveStatusMessage = $"{CaptureSaveStatusMessage(result)} {reasons}";
                RecordWorkflowResult(result, workflowFailed: true);
            }
            else
            {
                SaveStatusTitle = result.SavedPlayIds.Count > 0
                    ? Localization.Format(
                        "{0}件のプレーを保存しました",
                        result.SavedPlayIds.Count)
                    : "保存できるプレーはありませんでした";
                SaveStatusMessage = CaptureSaveStatusMessage(result);
                RecordWorkflowResult(result, workflowFailed: false);
            }
        }
        catch (OperationCanceledException) when (
            cancellationToken.IsCancellationRequested || applicationExitRequested)
        {
            if (!applicationExitRequested)
            {
                SaveStatusTitle = "監視を停止しました";
                SaveStatusMessage = "停止後の解析・保存は開始していません。";
                SetMonitoringState(MonitoringState.Stopped, "自動記録を止めました。");
            }
        }
        catch (ViewerDatabaseException exception)
        {
            SaveStatusTitle = "保存後の再読込に失敗しました";
            SaveStatusMessage = exception.UserMessage;
            RecordWorkflowFailure(exception.UserMessage);
        }
        catch (Exception exception)
        {
            SaveStatusTitle = "保存workflowに失敗しました";
            SaveStatusMessage = exception.Message;
            RecordWorkflowFailure(exception.Message);
        }
    }

    private Task<LiveCandidateProcessingResult> ProcessLiveCandidateAsync(
        long sessionId,
        string scoreDatabasePath,
        string masterDatabasePath,
        string? catalogDatabasePath,
        CapturedFrame frame,
        LiveResultObservation observation,
        LiveCandidateProcessingContext context,
        CancellationToken cancellationToken)
    {
        if (uiSynchronizationContext is null ||
            ReferenceEquals(SynchronizationContext.Current, uiSynchronizationContext))
        {
            return ProcessLiveCandidateCoreAsync(
                sessionId,
                scoreDatabasePath,
                masterDatabasePath,
                catalogDatabasePath,
                frame,
                observation,
                context,
                cancellationToken);
        }

        var completion = new TaskCompletionSource<LiveCandidateProcessingResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        uiSynchronizationContext.Post(
            async _ =>
            {
                try
                {
                    var result = await ProcessLiveCandidateCoreAsync(
                        sessionId,
                        scoreDatabasePath,
                        masterDatabasePath,
                        catalogDatabasePath,
                        frame,
                        observation,
                        context,
                        cancellationToken);
                    completion.TrySetResult(result);
                }
                catch (Exception exception)
                {
                    completion.TrySetException(exception);
                }
            },
            null);
        return completion.Task;
    }

    private async Task<LiveCandidateProcessingResult> ProcessLiveCandidateCoreAsync(
        long sessionId,
        string scoreDatabasePath,
        string masterDatabasePath,
        string? catalogDatabasePath,
        CapturedFrame frame,
        LiveResultObservation observation,
        LiveCandidateProcessingContext context,
        CancellationToken cancellationToken)
    {
        if (!CanRunMonitoringWork(sessionId, cancellationToken))
        {
            return LiveCandidateProcessingResult.Completed;
        }

        HasSaveStatus = true;
        SaveStatusTitle = "RESULT候補を解析しています";
        SaveStatusMessage =
            $"SCORE={observation.Score}の候補を既存の正式保存境界で処理しています。";
        try
        {
            if (!ValidateMasterDatabasesForSave(masterDatabasePath, catalogDatabasePath) ||
                !CanRunMonitoringWork(sessionId, cancellationToken))
            {
                return LiveCandidateProcessingResult.Completed;
            }
            if (captureSaveWorkflowRunner is not ILiveCaptureSaveWorkflowRunner liveRunner)
            {
                RecordLiveWorkflowFailure(
                    sessionId,
                    cancellationToken,
                    "live candidate workflow runnerが構成されていません。");
                return LiveCandidateProcessingResult.Completed;
            }

            var preparation = liveRunner.PrepareCandidate(
                frame,
                observation,
                masterDatabasePath,
                catalogDatabasePath);
            if (preparation.RetryIdentity && !context.FinalizeUnresolved)
            {
                SaveStatusTitle = "RESULT同定根拠を再評価します";
                SaveStatusMessage =
                    $"SCORE={observation.Score}の同じcapture eventを後続frameで再評価します。";
                return LiveCandidateProcessingResult.RetryIdentity;
            }

            var result = await liveRunner.RunPreparedCandidateAsync(
                frame,
                preparation.Observation,
                scoreDatabasePath,
                cancellationToken);
            if (!CanRunMonitoringWork(sessionId, cancellationToken))
            {
                return LiveCandidateProcessingResult.Completed;
            }
            if (result.SavedPlayIds.Count > 0 &&
                !ReloadSavedPlayData(
                    result,
                    scoreDatabasePath,
                    masterDatabasePath,
                    catalogDatabasePath))
            {
                RecordLiveWorkflowFailure(
                    sessionId,
                    cancellationToken,
                    "transaction後のread-only再読込で保存済みplayを確認できませんでした。");
                return LiveCandidateProcessingResult.Completed;
            }
            if (result.SavedPlayIds.Count > 0)
            {
                QueueWebBestSync();
            }

            RecordLiveWorkflowResult(result);
            return LiveCandidateProcessingResult.Completed;
        }
        catch (OperationCanceledException) when (
            cancellationToken.IsCancellationRequested || applicationExitRequested)
        {
            // Stop and abnormal capture boundaries do not start a new candidate save.
            return LiveCandidateProcessingResult.Completed;
        }
        catch (ViewerDatabaseException exception)
        {
            releaseLog?.Error("live_capture_save_failed", exception);
            RecordLiveWorkflowFailure(sessionId, cancellationToken, exception.UserMessage);
            return LiveCandidateProcessingResult.Completed;
        }
        catch (Exception exception)
        {
            releaseLog?.Error("live_capture_save_failed", exception);
            RecordLiveWorkflowFailure(sessionId, cancellationToken, exception.Message);
            return LiveCandidateProcessingResult.Completed;
        }
    }

    private bool ReloadSavedPlayData(
        CaptureSaveWorkflowResult result,
        string scoreDatabasePath,
        string masterDatabasePath,
        string? catalogDatabasePath)
    {
        var data = catalogDatabasePath is null
            ? repository.Load(scoreDatabasePath, masterDatabasePath)
            : repository.Load(scoreDatabasePath, masterDatabasePath, catalogDatabasePath);
        if (result.SavedPlayIds.Any(id => data.Plays.All(play => play.PlayId != id)))
        {
            return false;
        }

        ApplyData(data);
        if (string.IsNullOrWhiteSpace(data.CatalogDatabasePath))
        {
            PersistPathsIfConfigured(data.ScoreDatabasePath, data.MasterDatabasePath, persist: true);
        }
        else
        {
            PersistPathsIfConfigured(
                data.ScoreDatabasePath,
                data.MasterDatabasePath,
                data.CatalogDatabasePath,
                persist: true);
        }
        return true;
    }

    private void RecordLiveWorkflowResult(CaptureSaveWorkflowResult result)
    {
        PublishLevelRecognitionDiagnostics(result);
        PublishUnresolvedCaptureNotifications(result);
        var counts = new Dictionary<string, int>(result.StatusCounts);
        if (result.Status == "analysis_failed" && !counts.ContainsKey("analysis_failed"))
        {
            counts["analysis_failed"] = 1;
        }
        var failed = result.Status is not ("completed" or "workflow_failed");
        if (result.Status == "workflow_failed")
        {
            failed = true;
        }
        var incoming = MonitoringResultSummary.FromWorkflow(
            counts,
            failed,
            DateTimeOffset.UtcNow,
            result.Reasons);
        var reasons = new[]
        {
            MonitoringResults.Reason == "—" ? string.Empty : MonitoringResults.Reason,
            incoming.Reason == "—" ? string.Empty : incoming.Reason,
        }.Where(value => !string.IsNullOrWhiteSpace(value));
        var reason = string.Join(" / ", reasons);
        MonitoringResults = new MonitoringResultSummary(
            MonitoringResults.Saved + incoming.Saved,
            MonitoringResults.Duplicate + incoming.Duplicate,
            MonitoringResults.Excluded + incoming.Excluded,
            MonitoringResults.Unresolved + incoming.Unresolved,
            MonitoringResults.AnalysisFailed + incoming.AnalysisFailed,
            MonitoringResults.DbRejected + incoming.DbRejected,
            MonitoringResults.WorkflowFailed + incoming.WorkflowFailed,
            incoming.RecordedAtUtc,
            string.IsNullOrWhiteSpace(reason) ? "—" : reason);
        OnPropertyChanged(nameof(MonitoringResultsDisplay));
        LogCaptureWorkflowReasons(result);
        SaveStatusTitle = result.SavedPlayIds.Count > 0
            ? Localization.Format(
                "{0}件のプレーを保存しました",
                result.SavedPlayIds.Count)
            : result.Status == "workflow_failed"
                ? "保存workflowに失敗しました"
                : result.Status == "completed"
                    ? "RESULT候補を処理しました"
                    : "RESULT候補の解析に失敗しました";
        SaveStatusMessage = CaptureSaveStatusMessage(result);
        if (CurrentMonitoringState == MonitoringState.Monitoring)
        {
            SetMonitoringState(
                MonitoringState.Monitoring,
                incoming.WorkflowFailed > 0 ? "記録できなかったプレーがあります。" : "次のリザルト画面を待っています。");
        }
    }

    private void RecordLiveWorkflowFailure(
        long sessionId,
        CancellationToken cancellationToken,
        string reason)
    {
        if (!CanRunMonitoringWork(sessionId, cancellationToken))
        {
            return;
        }
        RecordLiveWorkflowResult(new CaptureSaveWorkflowResult(
            "process_failed",
            0,
            new Dictionary<string, int>(),
            [],
            [reason],
            null));
    }

    private static string CaptureSaveStatusMessage(CaptureSaveWorkflowResult result)
    {
        var counts = result.StatusCounts.Count == 0
            ? "対象eventなし"
            : string.Join(
                ", ",
                result.StatusCounts.OrderBy(item => item.Key)
                    .Select(item => $"{item.Key}={item.Value}"));
        var reasons = result.Reasons.Count == 0
            ? string.Empty
            : $" 理由: {string.Join(" / ", result.Reasons.Distinct(StringComparer.Ordinal))}";
        return $"event={result.EventCount}: {counts}。saved以外は成功保存として表示していません。{reasons}";
    }

    private void PublishUnresolvedCaptureNotifications(CaptureSaveWorkflowResult result)
    {
        var eventResults = result.EventResults is { Count: > 0 }
            ? result.EventResults
                .Where(item => item.Status is "unresolved" or "ambiguous")
                .ToArray()
            : BuildFallbackUnresolvedEventResults(result);
        foreach (var eventResult in eventResults)
        {
            var eventId = string.IsNullOrWhiteSpace(eventResult.EventId)
                ? $"capture-unresolved:{result.EventCount}:{eventResult.Status}"
                : eventResult.EventId;
            if (!unresolvedCaptureNotificationEventIds.Add(eventId))
            {
                continue;
            }

            var message = BuildUnresolvedCaptureMessage(eventResult.Reasons);
            var notification = new UnresolvedCaptureNotification(
                eventId,
                message,
                eventResult.Reasons);
            UnresolvedCaptureDiagnosticRecorded?.Invoke(notification);
            if (!appliedNotifyUnresolvedResults)
            {
                continue;
            }

            UnresolvedNotificationTitle = "プレー結果は保存されていません";
            UnresolvedNotificationMessage = message;
            HasUnresolvedNotification = true;
            ScheduleUnresolvedNotificationAutoClear();
            UnresolvedCaptureNotificationRequested?.Invoke(notification);
        }
    }

    private static string BuildUnresolvedCaptureMessage(IReadOnlyList<string> reasons)
    {
        // Translate only known evidence failures. Raw reasons and event IDs remain
        // on the existing diagnostic event; unknown codes must not imply a cause.
        var messages = reasons.Select(reason => reason switch
        {
            "formal_evidence.identity_visual_ambiguous" or
                "formal_evidence.song_id_missing" => "曲を特定できませんでした。",
            "formal_evidence.chart_visual_ambiguous" or
                "formal_evidence.chart_id_missing" => "譜面を特定できませんでした。",
            "formal_evidence.level_visual_ambiguous" => "譜面レベルを読み取れませんでした。",
            "digit_recognition.ambiguous" => "スコアや判定数などの数値を読み取れませんでした。",
            _ => null,
        }).Where(message => message is not null).Distinct(StringComparer.Ordinal).ToArray();
        return messages.Length == 0
            ? Localization.Get("理由を特定できませんでした。")
            : string.Join(" ", messages.Select(message => Localization.Get(message!)));
    }

    private void ScheduleUnresolvedNotificationAutoClear()
    {
        var generation = Interlocked.Increment(ref unresolvedNotificationGeneration);
        _ = UnresolvedNotificationScheduler(
            DefaultUnresolvedNotificationDisplayDuration,
            () => ClearUnresolvedNotificationIfCurrentAsync(generation));
    }

    private static async Task ScheduleUnresolvedNotificationAsync(
        TimeSpan delay,
        Func<Task> clearNotification)
    {
        await Task.Delay(delay).ConfigureAwait(false);
        await clearNotification().ConfigureAwait(false);
    }

    private Task ClearUnresolvedNotificationIfCurrentAsync(long generation)
    {
        void ClearIfCurrent()
        {
            if (Interlocked.CompareExchange(
                    ref unresolvedNotificationGeneration,
                    generation + 1,
                    generation) != generation)
            {
                return;
            }

            HasUnresolvedNotification = false;
            UnresolvedNotificationTitle = "";
            UnresolvedNotificationMessage = "";
        }

        if (uiSynchronizationContext is null ||
            ReferenceEquals(SynchronizationContext.Current, uiSynchronizationContext))
        {
            ClearIfCurrent();
            return Task.CompletedTask;
        }

        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        uiSynchronizationContext.Post(
            _ =>
            {
                try
                {
                    ClearIfCurrent();
                    completion.TrySetResult();
                }
                catch (Exception exception)
                {
                    completion.TrySetException(exception);
                }
            },
            null);
        return completion.Task;
    }

    private void ClearUnresolvedNotificationDisplay()
    {
        Interlocked.Increment(ref unresolvedNotificationGeneration);
        HasUnresolvedNotification = false;
        UnresolvedNotificationTitle = "";
        UnresolvedNotificationMessage = "";
    }

    private void PublishLevelRecognitionDiagnostics(CaptureSaveWorkflowResult result)
    {
        if (result.EventResults is not { Count: > 0 })
        {
            return;
        }

        foreach (var eventResult in result.EventResults)
        {
            if (eventResult.LevelRecognition is not null)
            {
                CaptureSaveDiagnosticRecorded?.Invoke(eventResult);
            }
        }
    }

    private static IReadOnlyList<CaptureSaveEventResult> BuildFallbackUnresolvedEventResults(
        CaptureSaveWorkflowResult result)
    {
        if (!result.StatusCounts.TryGetValue("unresolved", out var count) || count <= 0)
        {
            return [];
        }

        return Enumerable.Range(0, count)
            .Select(index => new CaptureSaveEventResult(
                $"capture-unresolved:{result.EventCount}:{index}",
                "unresolved",
                result.Reasons))
            .ToArray();
    }

    public async Task StopContinuousCaptureAsync(bool manualStop = true)
    {
        if (manualStop && !applicationExitRequested)
        {
            automaticMonitoringManuallyStopped = true;
        }

        var liveStopService = activeLiveMonitoringService;
        var startFinished = monitoringStartFinished;
        if (!IsContinuousCapturing && !IsMonitoringStartInProgress)
        {
            if (manualStop && !applicationExitRequested)
            {
                SetMonitoringState(
                    MonitoringState.ManuallyStopped,
                    "手動停止済みです。このアプリセッション中は自動再開しません。明示的に監視開始できます。");
            }
            return;
        }

        if (!IsContinuousCapturing)
        {
            monitoringStartCancellation?.Cancel();
            if (startFinished is not null)
            {
                await startFinished.Task;
            }
            if (manualStop && !applicationExitRequested)
            {
                SetMonitoringState(
                    MonitoringState.ManuallyStopped,
                    "手動停止済みです。このアプリセッション中は自動再開しません。明示的に監視開始できます。");
            }
            return;
        }

        if (liveStopService is null && continuousCaptureService is null)
        {
            return;
        }

        var captureFinished = continuousCaptureFinished;
        if (!IsStoppingCapture)
        {
            IsStoppingCapture = true;
            SetMonitoringState(MonitoringState.Stopping, "停止とresource解放を待っています。");
            CaptureStatusTitle = "連続キャプチャを停止しています";
            CaptureStatusMessage = "自動記録を止めています。しばらくお待ちください。";
            try
            {
                if (liveStopService is not null)
                {
                    await liveStopService.StopAsync();
                }
                else
                {
                    await continuousCaptureService!.StopAsync();
                }
            }
            catch (Exception exception)
            {
                IsStoppingCapture = false;
                releaseLog?.Error("monitoring_stop_failed", exception);
                CaptureStatusTitle = "監視停止に失敗しました";
                CaptureStatusMessage = "自動記録を止められませんでした。もう一度お試しください。";
                SetMonitoringState(MonitoringState.CaptureFailed, CaptureStatusMessage);
                throw;
            }
        }
        if (captureFinished is not null)
        {
            await captureFinished.Task;
        }
        if (manualStop && !applicationExitRequested)
        {
            SetMonitoringState(
                MonitoringState.ManuallyStopped,
                "手動停止済みです。このアプリセッション中は自動再開しません。明示的に監視開始できます。");
        }
    }

    public void Load(
        string scoreDatabasePath,
        string masterDatabasePath,
        bool persist = true)
    {
        LoadCore(scoreDatabasePath, masterDatabasePath, catalogDatabasePath: null, persist);
    }

    public void Load(
        string scoreDatabasePath,
        string masterDatabasePath,
        string catalogDatabasePath,
        bool persist = true)
    {
        LoadCore(scoreDatabasePath, masterDatabasePath, catalogDatabasePath, persist);
    }

    internal void RefreshHome(DateTimeOffset now, bool forceRefresh = false)
    {
        var period = HomeDisplayPeriod.From(now);
        if (!forceRefresh && homeTodaySummary.DisplayDate == period.DisplayDate)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(ScoreDatabasePath) ||
            string.IsNullOrWhiteSpace(MasterDatabasePath) ||
            ScoreDatabasePath == "—" ||
            MasterDatabasePath == "—")
        {
            return;
        }

        try
        {
            var homeData = repository.LoadHome(ScoreDatabasePath, MasterDatabasePath, now);
            ApplyHomeData(homeData, Plays);
            NotifyRecentPlayListState();
            NotifyDataManagementState();
        }
        catch (ViewerDatabaseException)
        {
            // Keep the last good snapshot; the next timer tick retries the read.
        }
    }

    public void SetFlareSkillPlayStyle(string playStyle)
    {
        var normalized = playStyle == "DOUBLE" ? "DOUBLE" : "SINGLE";
        if (!SetProperty(ref flareSkillPlayStyle, normalized, nameof(FlareSkillPlayStyle)))
        {
            return;
        }
        NotifyFlareSkillState();
    }

    public void RefreshFlareSkill()
    {
        if (string.IsNullOrWhiteSpace(ScoreDatabasePath) ||
            string.IsNullOrWhiteSpace(MasterDatabasePath) ||
            ScoreDatabasePath == "—" || MasterDatabasePath == "—")
        {
            SetFlareSkillUnavailable("プレーデータと楽曲データを読み込むと算出できます。");
            return;
        }

        try
        {
            ApplyFlareSkillData(repository.LoadFlareSkill(ScoreDatabasePath, MasterDatabasePath));
        }
        catch (ViewerDatabaseException exception)
        {
            SetFlareSkillUnavailable(exception.UserMessage);
        }
    }

    private void LoadCore(
        string scoreDatabasePath,
        string masterDatabasePath,
        string? catalogDatabasePath,
        bool persist)
    {
        ScoreDatabasePath = SafeFullPath(scoreDatabasePath);
        MasterDatabasePath = SafeFullPath(masterDatabasePath);
        ApplyMasterDatabaseInspection(repository.InspectMasterDatabase(masterDatabasePath));
        if (catalogDatabasePath is null)
        {
            ApplyJacketCatalogInspection(
                JacketCatalogInspection.Missing(
                    string.Empty,
                    "jacket参照catalogはこの旧path入口では検査していません。現在の環境の固定pathを使用してください."));
        }
        else
        {
            CatalogDatabasePath = SafeFullPath(catalogDatabasePath);
            ApplyJacketCatalogInspection(
                repository.InspectJacketCatalogDatabase(catalogDatabasePath));
        }
        try
        {
            var data = catalogDatabasePath is null
                ? repository.Load(scoreDatabasePath, masterDatabasePath)
                : repository.Load(scoreDatabasePath, masterDatabasePath, catalogDatabasePath);
            ApplyData(data);
            if (string.IsNullOrWhiteSpace(data.CatalogDatabasePath))
            {
                PersistPathsIfConfigured(data.ScoreDatabasePath, data.MasterDatabasePath, persist);
            }
            else
            {
                PersistPathsIfConfigured(
                    data.ScoreDatabasePath,
                    data.MasterDatabasePath,
                    data.CatalogDatabasePath,
                    persist);
            }
            if (totalPlayCount == 0)
            {
                StatusTitle = "まだプレーデータがありません";
                StatusMessage =
                    "DDR GRAND PRIXをプレーするか、データを読み込むとここに表示されます。";
            }
        }
        catch (ViewerDatabaseException exception)
        {
            ClearLoadedData();
            StatusTitle = "データを読み込めませんでした";
            StatusMessage = exception.UserMessage;
        }
    }

#if DEBUG
    public Task SaveAndReloadConfiguredAsync(
        string workflowInputPath,
        CancellationToken cancellationToken = default) =>
        SaveAndReloadCoreAsync(
            workflowInputPath,
            defaultDatabasePaths.ScoreDatabasePath,
            defaultDatabasePaths.MasterDatabasePath,
            defaultDatabasePaths.JacketCatalogDatabasePath,
            cancellationToken);

    public async Task SaveAndReloadAsync(
        string workflowInputPath,
        string scoreDatabasePath,
        string masterDatabasePath,
        CancellationToken cancellationToken = default)
    {
        await SaveAndReloadCoreAsync(
            workflowInputPath,
            scoreDatabasePath,
            masterDatabasePath,
            catalogDatabasePath: null,
            cancellationToken);
    }

    public async Task SaveAndReloadAsync(
        string workflowInputPath,
        string scoreDatabasePath,
        string masterDatabasePath,
        string catalogDatabasePath,
        CancellationToken cancellationToken = default)
    {
        await SaveAndReloadCoreAsync(
            workflowInputPath,
            scoreDatabasePath,
            masterDatabasePath,
            catalogDatabasePath,
            cancellationToken);
    }

    private async Task SaveAndReloadCoreAsync(
        string workflowInputPath,
        string scoreDatabasePath,
        string masterDatabasePath,
        string? catalogDatabasePath,
        CancellationToken cancellationToken)
    {
        if (applicationExitRequested || IsSaving || IsContinuousCapturing ||
            cancellationToken.IsCancellationRequested)
        {
            return;
        }
        if (!TryReserveDeveloperOperation())
        {
            return;
        }
        var saveFinished = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        manualSaveFinished = saveFinished;
        IsSaving = true;
        HasSaveStatus = true;
        SaveStatusTitle = "保存処理を実行しています";
        SaveStatusMessage = "選択したworkflow入力を既存の正式保存境界で1回だけ処理しています。";
        try
        {
            if (workflowRunner is null)
            {
                SaveStatusTitle = "保存workflowを利用できません";
                SaveStatusMessage = "manual save workflowが構成されていません。";
                return;
            }
            if (!ValidateMasterDatabasesForSave(masterDatabasePath, catalogDatabasePath))
            {
                return;
            }
            var result = await workflowRunner.RunAsync(
                workflowInputPath,
                scoreDatabasePath,
                cancellationToken);
            if (result.WorkflowStatus == "saved" && result.Written && result.PlayId is not null)
            {
                var data = catalogDatabasePath is null
                    ? repository.Load(scoreDatabasePath, masterDatabasePath)
                    : repository.Load(scoreDatabasePath, masterDatabasePath, catalogDatabasePath);
                if (!data.Plays.Any(play => play.PlayId == result.PlayId))
                {
                    SaveStatusTitle = "保存結果を確認できませんでした";
                    SaveStatusMessage = "DBへの保存結果をread-only再読込した履歴で確認できませんでした。";
                    return;
                }
                ApplyData(data);
                if (string.IsNullOrWhiteSpace(data.CatalogDatabasePath))
                {
                    PersistPathsIfConfigured(data.ScoreDatabasePath, data.MasterDatabasePath, persist: true);
                }
                else
                {
                    PersistPathsIfConfigured(
                        data.ScoreDatabasePath,
                        data.MasterDatabasePath,
                        data.CatalogDatabasePath,
                        persist: true);
                }
                SaveStatusTitle = "プレーを保存しました";
                SaveStatusMessage = "正式v2 DBをread-onlyで再読込し、履歴と自己ベストへ反映しました。";
                return;
            }
            (SaveStatusTitle, SaveStatusMessage) = Present(result);
        }
        catch (OperationCanceledException) when (
            cancellationToken.IsCancellationRequested || applicationExitRequested)
        {
            if (!applicationExitRequested)
            {
                SaveStatusTitle = "保存処理をキャンセルしました";
                SaveStatusMessage = "DBへ新しいplayは保存していません。";
            }
        }
        catch (ViewerDatabaseException exception)
        {
            SaveStatusTitle = "保存後の再読込に失敗しました";
            SaveStatusMessage = $"保存処理は完了しましたが、{exception.UserMessage}";
        }
        catch (Exception exception)
        {
            SaveStatusTitle = "保存workflowに失敗しました";
            SaveStatusMessage = exception.Message;
        }
        finally
        {
            IsSaving = false;
            if (ReferenceEquals(manualSaveFinished, saveFinished))
            {
                manualSaveFinished = null;
            }
            saveFinished.TrySetResult();
            ReleaseOperationReservation();
        }
    }
#endif

    private void ApplyData(ViewerData data)
    {
        (string SongId, string ChartId)? selectedChartKey = selectedChartBest is null
            ? null
            : (selectedChartBest.SongId, selectedChartBest.ChartId);
        int? preservedDisplayedCount = allChartBests.Count > 0
            ? ChartBestDisplayedCount
            : null;
        ScoreDatabasePath = data.ScoreDatabasePath;
        MasterDatabasePath = data.MasterDatabasePath;
        if (!string.IsNullOrWhiteSpace(data.CatalogDatabasePath))
        {
            CatalogDatabasePath = data.CatalogDatabasePath;
        }
        Replace(Plays, data.Plays);
        totalPlayCount = data.TotalPlayCount >= 0
            ? data.TotalPlayCount
            : data.Plays.Count;
        lastSavedAt = string.IsNullOrWhiteSpace(data.LastSavedAt)
            ? data.Plays.Select(play => play.SavedAt).FirstOrDefault() ?? ""
            : data.LastSavedAt;
        allChartBests = MergeChartBests(data.ChartBests, data.ChartCatalog);
        if (navigationChart is { } openedChart)
        {
            navigationChart = FindChart(openedChart.SongId, openedChart.ChartId);
        }
        titleSearchAliases = data.TitleSearchAliases;
        UpdateBestVersionOptions();
        RefreshChartBests(
            resetDisplayedCount: true,
            selectedChartKey: selectedChartKey,
            preservedDisplayedCount: preservedDisplayedCount);
        if (navigationChart is not null)
        {
            RefreshChartDetail();
        }
        ApplyHomeData(data.Home, data.Plays);
        if (IsFlareSkillPage)
        {
            RefreshFlareSkill();
        }
        bundledChartCount = data.ChartCatalog.Count;
        IsPersonalScoreDataHealthy = true;
        MasterVersion = data.MasterVersion;
        ApplyMasterDatabaseInspection(
            new MasterDatabaseInspection(
                data.MasterDatabasePath,
                MasterDatabaseStatus.Compatible,
                $"master DBを読み込めます（schema compatible、version: {data.MasterVersion}）。",
                data.MasterVersion));
        if (!string.IsNullOrWhiteSpace(data.CatalogDatabasePath))
        {
            ApplyJacketCatalogInspection(
                new JacketCatalogInspection(
                    data.CatalogDatabasePath,
                    MasterDatabaseStatus.Compatible,
                    "jacket参照catalogをread-onlyで検証できます（schema compatible、version: 1）。",
                    "1"));
        }
        SelectedPlay = Plays.FirstOrDefault();
        HasData = totalPlayCount > 0 || data.ChartCatalog.Count > 0;
        NotifyRecentPlayListState();
        NotifyDataManagementState();
    }

    private void ClearLoadedData()
    {
        Plays.Clear();
        totalPlayCount = 0;
        lastSavedAt = "";
        allChartBests = [];
        navigationChart = null;
        BackOrigin = NavigationOrigin.None;
        historyBackOrigin = NavigationOrigin.None;
        titleSearchAliases = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        UpdateBestVersionOptions();
        RefreshChartBests(resetDisplayedCount: true);
        ClearHomeData();
        flareSkillData = FlareSkillData.Empty;
        SetFlareSkillUnavailable("プレーデータまたは楽曲データを読み込めないため、算出できません。");
        ClearChartDetailData();
        SelectedPlay = null;
        MasterVersion = "—";
        bundledChartCount = 0;
        IsPersonalScoreDataHealthy = false;
        HasData = false;
        NotifyRecentPlayListState();
        NotifyDataManagementState();
    }

    private void ApplyFlareSkillData(FlareSkillData data)
    {
        flareSkillData = data;
        isFlareSkillAvailable = true;
        flareSkillUnavailableMessage = "";
        NotifyFlareSkillState();
    }

    private void SetFlareSkillUnavailable(string message)
    {
        isFlareSkillAvailable = false;
        flareSkillUnavailableMessage = Localization.Get(message);
        NotifyFlareSkillState();
    }

    private void NotifyFlareSkillState()
    {
        OnPropertyChanged(nameof(SelectedFlareSkill));
        OnPropertyChanged(nameof(FlareClassic));
        OnPropertyChanged(nameof(FlareWhite));
        OnPropertyChanged(nameof(FlareGold));
        OnPropertyChanged(nameof(FlareTotalDisplay));
        OnPropertyChanged(nameof(FlareRankMainDisplay));
        OnPropertyChanged(nameof(FlareRankSubDisplay));
        OnPropertyChanged(nameof(FlareRankJapaneseDisplay));
        OnPropertyChanged(nameof(FlareNextRankDisplay));
        OnPropertyChanged(nameof(FlareNextRankThresholdDisplay));
        OnPropertyChanged(nameof(FlarePointsToNextDisplay));
        OnPropertyChanged(nameof(FlareRankProgress));
        OnPropertyChanged(nameof(FlareAbnormalExclusionDisplay));
        OnPropertyChanged(nameof(FlareAbnormalExclusionVisibility));
        OnPropertyChanged(nameof(IsFlareSkillAvailable));
        OnPropertyChanged(nameof(FlareSkillUnavailableMessage));
        OnPropertyChanged(nameof(FlareSkillContentVisibility));
        OnPropertyChanged(nameof(FlareSkillUnavailableVisibility));
    }

    public void LoadMoreChartBests()
    {
        if (!CanLoadMoreChartBests)
        {
            return;
        }

        var previousDisplayedCount = ChartBestDisplayedCount;
        ChartBestDisplayedCount = Math.Min(
            previousDisplayedCount + ChartBestPageSize,
            ChartBestTotalCount);
        var filtered = FilterChartBests().ToArray();
        foreach (var chartBest in filtered
            .Skip(previousDisplayedCount)
            .Take(ChartBestDisplayedCount - previousDisplayedCount))
        {
            ChartBests.Add(chartBest);
        }
        NotifyChartBestListState();
    }

    public void LoadMorePlays()
    {
        if (!CanLoadMorePlays)
        {
            return;
        }

        var nextPage = repository.LoadRecentPlays(
            ScoreDatabasePath,
            MasterDatabasePath,
            Plays.Count,
            RecentPlayPageSize);
        foreach (var play in nextPage)
        {
            Plays.Add(play);
        }
        NotifyRecentPlayListState();
        NotifyDataManagementState();
    }

    public void LoadMoreChartDetailHistory()
    {
        if (ChartDetailChart is not { } chart || !CanLoadMoreChartDetailHistory)
        {
            return;
        }

        var detail = repository.LoadChartDetail(
            ScoreDatabasePath,
            MasterDatabasePath,
            chart.SongId,
            chart.ChartId,
            ChartDetailHistory.Count,
            ChartDetailHistoryPageSize);
        foreach (var play in detail.History)
        {
            ChartDetailHistory.Add(play);
        }
        chartDetailTotalCount = detail.TotalPlayCount;
        chartDetailFullComboCount = detail.FullComboCount;
        NotifyChartDetailProperties();
    }

    public void SelectChartBest(ChartBestItem? chartBest)
    {
        if (chartBest is null)
        {
            return;
        }

        ClearNavigationOrigin();
        SelectedChartBest = chartBest;
        BackOrigin = NavigationOrigin.PersonalBests;
        ChartBestSelectionRequested?.Invoke(chartBest);
    }

    internal bool OpenChartFromHome(HomePlayItem play) =>
        OpenChart(play.Play, NavigationOrigin.Home);

    internal bool OpenSelectedHistoryChart() =>
        SelectedPlay is { } play && OpenChart(play, NavigationOrigin.PlayHistory);

    private bool OpenChart(PlayHistoryItem play, NavigationOrigin origin)
    {
        var chart = FindChart(play.SongId, play.ChartId);
        if (chart is null)
        {
            return false;
        }

        navigationChart = chart;
        if (origin == NavigationOrigin.PlayHistory)
        {
            historyBackOrigin = BackOrigin;
        }

        BackOrigin = origin;
        RefreshChartDetail();
        return true;
    }

    internal bool SelectHistoryPlayFromHome(HomePlayItem homePlay)
    {
        var playId = homePlay.Play.PlayId;
        var play = Plays.FirstOrDefault(item => item.PlayId == playId);
        while (play is null && CanLoadMorePlays)
        {
            var previousCount = Plays.Count;
            LoadMorePlays();
            if (previousCount == Plays.Count)
            {
                break;
            }

            play = Plays.Skip(previousCount).FirstOrDefault(item => item.PlayId == playId);
        }

        if (play is null)
        {
            return false;
        }

        ClearNavigationOrigin();
        SelectedPlay = play;
        BackOrigin = NavigationOrigin.Home;
        return true;
    }

    internal void ClearNavigationOrigin()
    {
        BackOrigin = NavigationOrigin.None;
        historyBackOrigin = NavigationOrigin.None;
        if (navigationChart is not null)
        {
            navigationChart = null;
            RefreshChartDetail();
        }
    }

    internal void ReturnToHistory()
    {
        var origin = historyBackOrigin;
        ClearNavigationOrigin();
        BackOrigin = origin;
    }

    private ChartBestItem? FindChart(string songId, string chartId) =>
        allChartBests.FirstOrDefault(item => item.SongId == songId && item.ChartId == chartId);

    public void SetChartDetailGraphMode(string mode)
    {
        var normalized = mode switch
        {
            "全プレー" => ChartDetailAllPlaysMode,
            "自己ベスト推移" => ChartDetailBestProgressionMode,
            _ => mode,
        };
        if (normalized is not (ChartDetailAllPlaysMode or ChartDetailBestProgressionMode))
        {
            return;
        }

        if (!SetProperty(ref chartDetailGraphMode, normalized, nameof(ChartDetailGraphMode)))
        {
            return;
        }

        OnPropertyChanged(nameof(ChartDetailGraphPlays));
        OnPropertyChanged(nameof(ChartDetailBestProgressionEmptyVisibility));
        ChartDetailUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void OnBestFilterChanged()
    {
        RefreshChartBests(resetDisplayedCount: true);
    }

    private void RefreshChartBests(
        bool resetDisplayedCount,
        (string SongId, string ChartId)? selectedChartKey = null,
        int? preservedDisplayedCount = null)
    {
        var filtered = FilterChartBests().ToArray();
        ChartBestTotalCount = filtered.Length;
        if (resetDisplayedCount)
        {
            ChartBestDisplayedCount = Math.Min(
                preservedDisplayedCount ?? ChartBestPageSize,
                filtered.Length);
            var restoredSelection = selectedChartKey is { } key
                ? filtered.FirstOrDefault(item =>
                    item.SongId == key.SongId && item.ChartId == key.ChartId)
                : null;
            var selectionWasUnchanged =
                EqualityComparer<ChartBestItem?>.Default.Equals(
                    selectedChartBest,
                    restoredSelection);
            SelectedChartBest = restoredSelection;
            if (selectionWasUnchanged && restoredSelection is not null && navigationChart is null)
            {
                RefreshChartDetail();
            }
        }
        else
        {
            ChartBestDisplayedCount = Math.Min(ChartBestDisplayedCount, filtered.Length);
        }

        Replace(ChartBests, filtered.Take(ChartBestDisplayedCount));
        UpdateBestProgressSummary();
        NotifyChartBestListState();
        if (resetDisplayedCount)
        {
            ChartBestListReset?.Invoke(this, EventArgs.Empty);
        }
    }

    private void RefreshChartDetail()
    {
        var selected = ChartDetailChart;
        if (selected is null)
        {
            ClearChartDetailData();
            return;
        }

        var detail = repository.LoadChartDetail(
            ScoreDatabasePath,
            MasterDatabasePath,
            selected.SongId,
            selected.ChartId,
            0,
            ChartDetailHistoryPageSize);
        ApplyChartDetailData(detail);
    }

    private void ApplyChartDetailData(ChartDetailData detail)
    {
        Replace(ChartDetailHistory, detail.History);
        chartDetailTotalCount = detail.TotalPlayCount;
        chartDetailFullComboCount = detail.FullComboCount;
        chartDetailLatestPlay = ChartDetailHistory.FirstOrDefault();
        chartDetailScoreBestPlay = detail.ScoreBestPlay;
        chartDetailExScoreBestPlay = detail.ExScoreBestPlay;
        chartDetailAllPlayPoints = detail.AllPlayPoints;
        chartDetailBestPlayPoints = detail.BestPlayPoints;
        ChartDetailGraphMode = ChartDetailAllPlaysMode;

        NotifyChartDetailProperties();
        ChartDetailUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void ClearChartDetailData()
    {
        ChartDetailHistory.Clear();
        chartDetailTotalCount = 0;
        chartDetailFullComboCount = 0;
        chartDetailLatestPlay = null;
        chartDetailScoreBestPlay = null;
        chartDetailExScoreBestPlay = null;
        chartDetailAllPlayPoints = [];
        chartDetailBestPlayPoints = [];
        chartDetailGraphMode = ChartDetailAllPlaysMode;
        NotifyChartDetailProperties();
        ChartDetailUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void NotifyChartDetailProperties()
    {
        foreach (var propertyName in new[]
                 {
                     nameof(ChartDetailGraphMode),
                     nameof(ChartDetailGraphPlays),
                     nameof(ChartDetailAllPlayPoints),
                     nameof(ChartDetailBestPlayPoints),
                     nameof(ChartDetailLatestPlay),
                     nameof(ChartDetailChart),
                     nameof(ChartDetailSongTitle),
                     nameof(ChartDetailPlayStyleDisplay),
                     nameof(ChartDetailDifficultyDisplay),
                     nameof(ChartDetailLevelDisplay),
                     nameof(ChartDetailChartMetadata),
                     nameof(ChartDetailBestScoreDisplay),
                     nameof(ChartDetailBestExScoreDisplay),
                      nameof(ChartDetailRankDisplay),
                      nameof(ChartDetailRankBadgeVisibility),
                      nameof(ChartDetailRankPlaceholderVisibility),
                      nameof(ChartDetailClearDisplay),
                      nameof(ChartDetailClearBadgeVisibility),
                      nameof(ChartDetailClearPlaceholderVisibility),
                      nameof(ChartDetailFlareRankDisplay),
                      nameof(ChartDetailFlareBadgeVisibility),
                      nameof(ChartDetailFlarePlaceholderVisibility),
                     nameof(ChartDetailRankBadgeGroup),
                     nameof(ChartDetailClearBadgeGroup),
                     nameof(ChartDetailFlareBadgeGroup),
                     nameof(ChartDetailScoreBestAtDisplay),
                     nameof(ChartDetailExScoreBestAtDisplay),
                     nameof(ChartDetailDisplayedCount),
                     nameof(ChartDetailTotalCount),
                     nameof(CanLoadMoreChartDetailHistory),
                     nameof(ChartDetailLoadMoreVisibility),
                     nameof(ChartDetailHistoryLoadMoreHintDisplay),
                     nameof(ChartDetailHistoryRangeDisplay),
                     nameof(ChartDetailPlayCountDisplay),
                     nameof(ChartDetailHistoryCountDisplay),
                     nameof(ChartDetailFullComboCount),
                     nameof(ChartDetailFullComboCountDisplay),
                     nameof(ChartDetailPlayVisibility),
                     nameof(ChartDetailEmptyVisibility),
                     nameof(ChartDetailBestProgressionEmptyVisibility),
                     nameof(ChartDetailBestProgressionEmptyMessage),
                 })
        {
            OnPropertyChanged(propertyName);
        }
    }

    private void NotifyChartBestListState()
    {
        OnPropertyChanged(nameof(CanLoadMoreChartBests));
        OnPropertyChanged(nameof(ChartBestRangeDisplay));
        OnPropertyChanged(nameof(ChartBestLoadMoreHintDisplay));
        OnPropertyChanged(nameof(BestSelectionDisplay));
        OnPropertyChanged(nameof(BestProgressTitle));
        OnPropertyChanged(nameof(BestProgressVisibility));
        OnPropertyChanged(nameof(BestSortVisibility));
        OnPropertyChanged(nameof(BestEmptyStateVisibility));
    }

    private void NotifyRecentPlayListState()
    {
        OnPropertyChanged(nameof(RecentPlayDisplayedCount));
        OnPropertyChanged(nameof(RecentPlayTotalCount));
        OnPropertyChanged(nameof(CanLoadMorePlays));
        OnPropertyChanged(nameof(RecentPlayRangeDisplay));
        OnPropertyChanged(nameof(RecentPlayLoadMoreHintDisplay));
    }

    private void UpdateBestVersionOptions()
    {
        BestVersionOptions = UserSettings.SupportedBestVersions
            .Select(version => Localization.Option(version, version))
            .ToArray();
        var normalized = UserSettings.NormalizeBestVersion(bestVersionFilter);
        if (!string.Equals(bestVersionFilter, normalized, StringComparison.Ordinal))
        {
            bestVersionFilter = normalized;
            OnPropertyChanged(nameof(BestVersionFilter));
            OnPropertyChanged(nameof(SelectedBestVersionOption));
            OnPropertyChanged(nameof(BestSelectionDisplay));
        }
    }

    private IEnumerable<ChartBestItem> FilterChartBests()
    {
        var filtered = allChartBests.Where(item => item.PlayStyle == BestPlayStyleFilter);
        if (BestBrowseMode == UserSettings.GoalBrowseMode)
        {
            var targetScore = AppOwnedResultVisualEvidenceProducer.RankBoundaryScore(BestGoalFilter)
                ?? AppOwnedResultVisualEvidenceProducer.RankBoundaryScore(UserSettings.DefaultBestGoal)
                ?? 990_000;
            return filtered
                .Where(item => item.IsPlayed && item.BestScore < targetScore)
                .Select(item => item with
                {
                    GoalRemainingScore = targetScore - item.BestScore,
                })
                .OrderBy(item => item.GoalRemainingScore)
                .ThenBy(item => item.SongTitle, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.ChartId, StringComparer.Ordinal);
        }

        var songQuery = NormalizeTitleSearch(BestSongQuery.Trim());
        filtered = filtered.Where(item =>
            BestBrowseMode switch
            {
                UserSettings.VersionBrowseMode => string.Equals(
                    GetBestVersionLabel(item.Version),
                    BestVersionFilter,
                    StringComparison.OrdinalIgnoreCase),
                UserSettings.TitleBrowseMode => songQuery.Length == 0 ||
                    MatchesTitleSearch(item, songQuery),
                _ => item.Level == ParseBestLevel(BestLevelFilter),
            });

        filtered = filtered.Where(MatchesBestDetailFilters);

        return BestSortFilter switch
        {
            BestSortScoreAscending => filtered
                .OrderBy(item => item.BestScore)
                .ThenBy(item => item.SongTitle, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.ChartId, StringComparer.Ordinal),
            BestSortTitleAscending => filtered
                .OrderBy(item => item.SongTitle, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.Level ?? int.MaxValue)
                .ThenBy(item => item.ChartId, StringComparer.Ordinal),
            BestSortLevelAscending => filtered
                .OrderBy(item => item.Level ?? int.MaxValue)
                .ThenBy(item => item.SongTitle, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.ChartId, StringComparer.Ordinal),
            BestSortLastPlayedDescending => filtered
                .OrderByDescending(item => ParseTimestamp(item.LastPlayedAt))
                .ThenBy(item => item.SongTitle, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.ChartId, StringComparer.Ordinal),
            BestSortPlayCountDescending => filtered
                .OrderByDescending(item => item.PlayCount)
                .ThenBy(item => item.SongTitle, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.ChartId, StringComparer.Ordinal),
            _ => filtered
                .OrderByDescending(item => item.BestScore)
                .ThenBy(item => item.SongTitle, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.ChartId, StringComparer.Ordinal),
        };
    }

    private bool MatchesBestDetailFilters(ChartBestItem item) =>
        (BestDifficultyFilter.Length == 0 || string.Equals(item.Difficulty, BestDifficultyFilter, StringComparison.OrdinalIgnoreCase)) &&
        (BestPlayStatusFilter switch
        {
            "played" => item.IsPlayed,
            "unplayed" => !item.IsPlayed,
            _ => true,
        }) &&
        (BestRankFilter switch
        {
            "AAA" or "AA" or "A" => GetBestRankBand(item) == BestRankFilter,
            "belowAAA" => item.IsPlayed && GetBestRankBand(item) != "AAA",
            _ => true,
        }) &&
        (BestClearFilter switch
        {
            "CLEAR" => item.IsPlayed && GetClearProgressRank(item) >= 2,
            "FC" => item.IsPlayed && GetClearProgressRank(item) >= 3,
            "PFC" => item.IsPlayed && GetClearProgressRank(item) >= 5,
            "MFC" => item.IsPlayed && GetClearProgressRank(item) == 6,
            "FAILED" => item.IsPlayed && string.Equals(GetHighestClear(item), "FAILED", StringComparison.OrdinalIgnoreCase),
            _ => true,
        });

    private bool MatchesTitleSearch(ChartBestItem item, string query)
    {
        if (NormalizeTitleSearch(item.SongTitle).Contains(query, StringComparison.Ordinal))
        {
            return true;
        }
        return titleSearchAliases.TryGetValue(item.SongId, out var aliases) &&
            aliases.Any(alias => NormalizeTitleSearch(alias).Contains(query, StringComparison.Ordinal));
    }

    private static string NormalizeTitleSearch(string value)
    {
        var result = new StringBuilder();
        var latinBase = false;
        foreach (var character in value.ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(character);
            if (category is UnicodeCategory.NonSpacingMark or
                UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
            {
                if (!latinBase)
                {
                    result.Append(character);
                }
                continue;
            }
            latinBase = character is >= 'a' and <= 'z' or
                >= '\u00c0' and <= '\u024f' or >= '\u1e00' and <= '\u1eff';
            result.Append(character switch
            {
                'æ' => "ae",
                'ø' => "o",
                _ => character.ToString(),
            });
        }
        return result.ToString().Normalize(NormalizationForm.FormC);
    }

    private static int ParseBestLevel(string value) =>
        value.StartsWith("level_", StringComparison.Ordinal) &&
        int.TryParse(value[6..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var level)
            ? level
            : 1;

    private IEnumerable<ChartBestItem> BestProgressTargets()
    {
        if (BestBrowseMode is UserSettings.TitleBrowseMode or UserSettings.GoalBrowseMode)
        {
            return [];
        }

        return allChartBests.Where(item =>
            !item.IsRemoved &&
            item.PlayStyle == BestPlayStyleFilter &&
            (BestBrowseMode == UserSettings.VersionBrowseMode
                ? string.Equals(
                    GetBestVersionLabel(item.Version),
                    BestVersionFilter,
                    StringComparison.OrdinalIgnoreCase)
                : item.Level == ParseBestLevel(BestLevelFilter)));
    }

    private void UpdateBestProgressSummary()
    {
        var targets = BestProgressTargets().ToArray();
        bestProgressTargetCount = targets.Length;
        bestProgressRecordedCount = targets.Count(item => item.IsPlayed);
        bestProgressUnrecordedCount = bestProgressTargetCount - bestProgressRecordedCount;
        bestProgressClearCount = targets.Count(item =>
            GetClearProgressRank(item) >= 2);
        bestProgressFullComboCount = targets.Count(item =>
            GetClearProgressRank(item) >= 3);
        bestProgressAaaCount = targets.Count(item => GetBestRankBand(item) == "AAA");
        bestProgressAaBandCount = targets.Count(item => GetBestRankBand(item) == "AA");

        foreach (var propertyName in new[]
                 {
                     nameof(BestProgressTargetCount),
                     nameof(BestProgressRecordedCount),
                     nameof(BestProgressUnrecordedCount),
                     nameof(BestProgressClearCount),
                     nameof(BestProgressFullComboCount),
                     nameof(BestProgressAaaCount),
                     nameof(BestProgressAaBandCount),
                     nameof(BestProgressAOrLowerCount),
                     nameof(BestProgressAaaWidth),
                     nameof(BestProgressAaBandWidth),
                     nameof(BestProgressAOrLowerWidth),
                     nameof(BestProgressUnrecordedWidth),
                     nameof(BestProgressBreakdown),
                 })
        {
            OnPropertyChanged(propertyName);
        }
    }

    private static int GetClearProgressRank(ChartBestItem item) =>
        GetHighestClear(item).ToUpperInvariant() switch
        {
            "MFC" => 6,
            "PFC" => 5,
            "GFC" => 4,
            "FC" or "FULL COMBO" => 3,
            "CLEAR" => 2,
            _ => 0,
        };

    private static string GetHighestClear(ChartBestItem item) =>
        string.IsNullOrWhiteSpace(item.HighestClearType) ? item.ClearType : item.HighestClearType;

    private static string GetBestRankBand(ChartBestItem item) =>
        !item.IsPlayed ? "" : GetHighestRank(item).ToUpperInvariant() switch
        {
            "AAA" => "AAA",
            "AA+" or "AA" or "AA-" => "AA",
            _ => "A",
        };

    private static string GetHighestRank(ChartBestItem item) =>
        string.IsNullOrWhiteSpace(item.HighestRank) ? item.Rank : item.HighestRank;

    private static string GetBestVersionLabel(string version)
    {
        const string DanceDanceRevolutionPrefix = "DanceDanceRevolution ";
        var value = string.Join(
            " ",
            version.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (IsGrandPrixRelease(value))
        {
            return UserSettings.DefaultBestVersion;
        }

        var aliases = new List<string> { value };
        if (value.StartsWith("DDR ", StringComparison.OrdinalIgnoreCase))
        {
            aliases.Add(value[4..]);
        }
        if (value.StartsWith(DanceDanceRevolutionPrefix, StringComparison.OrdinalIgnoreCase))
        {
            aliases.Add(value[DanceDanceRevolutionPrefix.Length..]);
        }
        if (aliases.Contains("A20 PL US", StringComparer.OrdinalIgnoreCase))
        {
            aliases.Add("A20 PLUS");
        }

        foreach (var label in UserSettings.SupportedBestVersions)
        {
            var labelAliases = new[]
            {
                label,
                label.StartsWith("DDR ", StringComparison.OrdinalIgnoreCase)
                    ? label[4..]
                    : label,
            };
            if (aliases.Any(alias => labelAliases.Contains(alias, StringComparer.OrdinalIgnoreCase)))
            {
                return label;
            }
        }

        return value;
    }

    private static bool IsGrandPrixRelease(string value) =>
        value.Contains("GRAND PRIX", StringComparison.OrdinalIgnoreCase) ||
        (value.Length >= 4 && value.StartsWith("2023", StringComparison.Ordinal) &&
         (value.Length == 4 || value[4] is '/' or '-' or '.'));

    private void PersistBestBrowseState()
    {
        if (suppressBestBrowseStatePersistence)
        {
            return;
        }

        var settings = new UserSettings(
            appliedStartMonitoringOnLaunch,
            appliedNotifyUnresolvedResults,
            appliedDefaultPlayStyle,
            appliedStartupPage,
            appliedLanguage,
            BestBrowseMode,
            BestLevelFilter,
            BestVersionFilter,
            BestGoalFilter,
            appliedTheme);
        if (!settings.IsValid)
        {
            return;
        }

        try
        {
            userSettingsStore.Save(settings);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException)
        {
            SettingsStatusMessage = Localization.Format(
                "設定を保存できませんでした。{0}",
                exception.Message);
        }
    }

    private static IReadOnlyList<ChartBestItem> MergeChartBests(
        IReadOnlyList<ChartBestItem> playedChartBests,
        IReadOnlyList<ChartBestItem> chartCatalog)
    {
        var merged = new Dictionary<(string SongId, string ChartId), ChartBestItem>();
        foreach (var item in chartCatalog)
        {
            merged[(item.SongId, item.ChartId)] = item;
        }
        foreach (var item in playedChartBests)
        {
            merged[(item.SongId, item.ChartId)] = item;
        }
        return merged.Values.ToArray();
    }

    private void ApplyHomeData(
        HomeDisplayData? homeData,
        IReadOnlyList<PlayHistoryItem> fallbackPlays)
    {
        if (homeData is null)
        {
            ApplyHomeData(fallbackPlays);
            return;
        }

        HomeLatestPlay = homeData.LatestPlay;
        Replace(HomeRecentPlays, homeData.RecentPlays);
        Replace(HomeBestUpdates, homeData.BestUpdates);
        SetHomeSummary(homeData.TodaySummary);
        totalPlayCount = homeData.TotalPlayCount;
        lastSavedAt = homeData.LastSavedAt;
        OnPropertyChanged(nameof(HasHomeBestUpdates));
        OnPropertyChanged(nameof(HomeBestUpdateSummaryDisplay));
    }

    private void ApplyHomeData(IReadOnlyList<PlayHistoryItem> plays)
    {
        var projectedPlays = BuildHomePlayItems(plays);
        HomeLatestPlay = projectedPlays.FirstOrDefault();
        Replace(HomeRecentPlays, projectedPlays.Skip(1).Take(5));
        Replace(
            HomeBestUpdates,
            projectedPlays
                .Where(play => play.IsScoreBestUpdate || play.IsExScoreBestUpdate)
                .Take(5));

        var period = HomeDisplayPeriod.From(DateTimeOffset.Now);
        var todayPlays = projectedPlays
            .Where(play => period.Contains(play.Play.PlayedAt))
            .ToArray();
        long? totalNotes = todayPlays.Length == 0
            ? null
            : todayPlays.Sum(play =>
                (long)play.Play.Marvelous +
                play.Play.Perfect +
                play.Play.Great +
                play.Play.Good +
                play.Play.Miss +
                (play.Play.Ok ?? 0));
        var calorieValues = todayPlays
            .Select(play => play.Play.Calories)
            .Where(calories => calories is double value && double.IsFinite(value))
            .Select(calories => calories!.Value)
            .ToArray();
        SetHomeSummary(new HomeSummaryData(
            period.DisplayDate,
            todayPlays.Length,
            totalNotes,
            calorieValues.Length == 0 ? null : calorieValues.Sum()));
        OnPropertyChanged(nameof(HasHomeBestUpdates));
        OnPropertyChanged(nameof(HomeBestUpdateSummaryDisplay));
    }

    private void ClearHomeData()
    {
        HomeLatestPlay = null;
        HomeRecentPlays.Clear();
        HomeBestUpdates.Clear();
        SetHomeSummary(HomeSummaryData.Empty(DateTimeOffset.Now));
        OnPropertyChanged(nameof(HasHomeBestUpdates));
        OnPropertyChanged(nameof(HomeBestUpdateSummaryDisplay));
    }

    private void SetHomeSummary(HomeSummaryData value)
    {
        if (EqualityComparer<HomeSummaryData>.Default.Equals(homeTodaySummary, value))
        {
            return;
        }

        homeTodaySummary = value;
        OnPropertyChanged(nameof(HomeTodaySummary));
        OnPropertyChanged(nameof(HomeTodayPlayCount));
        OnPropertyChanged(nameof(HomeTodayTotalNotesDisplay));
        OnPropertyChanged(nameof(HomeTodayCaloriesDisplay));
        OnPropertyChanged(nameof(HomeTodayCaloriesGroupedDisplay));
        OnPropertyChanged(nameof(HomeTodaySummaryCopyText));
        OnPropertyChanged(nameof(HomeTodayDateDisplay));
    }

    private static IReadOnlyList<HomePlayItem> BuildHomePlayItems(
        IReadOnlyList<PlayHistoryItem> plays)
    {
        var bestByChart = new Dictionary<(string SongId, string ChartId), (int Score, int ExScore)>();
        var projectedByPlayId = new Dictionary<string, HomePlayItem>(StringComparer.Ordinal);
        var chronologicalPlays = plays
            .Select((play, index) => new { play, index })
            .OrderBy(item => ParseTimestamp(item.play.PlayedAt))
            .ThenByDescending(item => item.index)
            .ToArray();

        foreach (var entry in chronologicalPlays)
        {
            var key = (entry.play.SongId, entry.play.ChartId);
            var previous = bestByChart.TryGetValue(key, out var best)
                ? best
                : ((int Score, int ExScore)?)null;
            var projected = new HomePlayItem(
                entry.play,
                previous?.Score,
                previous?.ExScore);
            projectedByPlayId[entry.play.PlayId] = projected;

            bestByChart[key] = (
                previous is null ? entry.play.Score : Math.Max(previous.Value.Score, entry.play.Score),
                previous is null
                    ? entry.play.ExScore
                    : Math.Max(previous.Value.ExScore, entry.play.ExScore));
        }

        return plays
            .Where(play => projectedByPlayId.ContainsKey(play.PlayId))
            .Select(play => projectedByPlayId[play.PlayId])
            .ToArray();
    }

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal,
            out var timestamp)
            ? timestamp
            : DateTimeOffset.MinValue;

    private string LogReferenceDataInspection(
        MasterDatabaseInspection masterInspection,
        JacketCatalogInspection? catalogInspection)
    {
        var diagnostic = $"master DB: {masterInspection.Status}: {masterInspection.Message}";
        if (catalogInspection is not null)
        {
            diagnostic += $" / jacket参照catalog: {catalogInspection.Status}: {catalogInspection.Message}";
        }
        releaseLog?.Information("monitoring_reference_data_unavailable", diagnostic);
        return diagnostic;
    }

    private bool ValidateMasterDatabasesForSave(string masterPath, string? catalogPath)
    {
        var masterInspection = repository.InspectMasterDatabase(masterPath);
        ApplyMasterDatabaseInspection(masterInspection);
        var catalogInspection = catalogPath is null
            ? null
            : repository.InspectJacketCatalogDatabase(catalogPath);
        if (catalogInspection is not null)
        {
            ApplyJacketCatalogInspection(catalogInspection);
        }

        if (masterInspection.IsCompatible &&
            (catalogInspection is null || catalogInspection.IsCompatible))
        {
            return true;
        }

        HasSaveStatus = true;
        SaveStatusTitle = "master DBを使用できません";
        SaveStatusMessage = LogReferenceDataInspection(masterInspection, catalogInspection) +
            " いずれかのmaster DBがmissing、read不可、またはschema incompatibleのため、解析・正式保存を開始しません。";
        RecordWorkflowFailure(SaveStatusMessage, "曲・譜面の情報を読み込めないため、自動記録を始められません。アプリを再起動してください。解決しない場合は再インストールをお試しください。");
        return false;
    }

    private void ApplyMasterDatabaseInspection(MasterDatabaseInspection inspection)
    {
        masterDatabaseInspection = inspection;
        MasterDatabasePath = inspection.Path is { Length: > 0 } path ? path : "—";
        MasterVersion = inspection.Version ?? "—";
        OnPropertyChanged(nameof(MasterDatabaseStatus));
        OnPropertyChanged(nameof(MasterDatabaseStatusDisplay));
        OnPropertyChanged(nameof(MasterDatabaseReason));
        OnPropertyChanged(nameof(BundledDataStatusDisplay));
        OnPropertyChanged(nameof(BundledDataVersionDisplay));
        OnPropertyChanged(nameof(BundledChartCountDisplay));
        OnPropertyChanged(nameof(CanStartScreenshotImport));
    }

    private void ApplyJacketCatalogInspection(JacketCatalogInspection inspection)
    {
        jacketCatalogInspection = inspection;
        CatalogDatabasePath = inspection.Path is { Length: > 0 } path ? path : "—";
        OnPropertyChanged(nameof(CatalogDatabaseStatus));
        OnPropertyChanged(nameof(CatalogDatabaseStatusDisplay));
        OnPropertyChanged(nameof(CatalogDatabaseReason));
        OnPropertyChanged(nameof(CanStartScreenshotImport));
    }

    private void NotifyDataManagementState()
    {
        OnPropertyChanged(nameof(DataManagementPlayCountDisplay));
        OnPropertyChanged(nameof(DataManagementBestChartCountDisplay));
        OnPropertyChanged(nameof(DataManagementLastSavedDisplay));
        OnPropertyChanged(nameof(IsPersonalScoreDataHealthy));
        OnPropertyChanged(nameof(PersonalScoreDataStatusDisplay));
        OnPropertyChanged(nameof(BundledDataStatusDisplay));
        OnPropertyChanged(nameof(BundledDataVersionDisplay));
        OnPropertyChanged(nameof(BundledChartCountDisplay));
        OnPropertyChanged(nameof(CanStartScreenshotImport));
    }

    private void SetScreenshotImportState(ScreenshotImportState state)
    {
        screenshotImportState = state;
        NotifyScreenshotImportState();
    }

    private void NotifyScreenshotImportState()
    {
        OnPropertyChanged(nameof(CurrentScreenshotImportState));
        OnPropertyChanged(nameof(IsScreenshotImporting));
        OnPropertyChanged(nameof(CanStartScreenshotImport));
        OnPropertyChanged(nameof(CanCancelScreenshotImport));
        OnPropertyChanged(nameof(CanManagePersonalData));
        OnPropertyChanged(nameof(ScreenshotImportStateDisplay));
        OnPropertyChanged(nameof(ScreenshotImportCompletedCount));
        OnPropertyChanged(nameof(ScreenshotImportTotalCount));
        OnPropertyChanged(nameof(ScreenshotImportProgressDisplay));
        OnPropertyChanged(nameof(ScreenshotImportCurrentFileDisplay));
        OnPropertyChanged(nameof(ScreenshotImportSummaryDisplay));
        OnPropertyChanged(nameof(ScreenshotImportProgressVisibility));
        OnPropertyChanged(nameof(ScreenshotImportResultsVisibility));
    }

    private void PersistPathsIfConfigured(
        string scorePath,
        string masterPath,
        bool persist)
    {
        if (!persist || pathStore is null)
        {
            return;
        }

        try
        {
            pathStore.Save(new ViewerPathSelection(scorePath, masterPath));
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            HasSaveStatus = true;
            SaveStatusTitle = "DBは読み込みましたがpathを保存できませんでした";
            SaveStatusMessage =
                $"次回起動時は現在の環境の既定pathを使います。{exception.Message}";
        }
    }

    private void PersistPathsIfConfigured(
        string scorePath,
        string masterPath,
        string catalogPath,
        bool persist)
    {
        if (!persist || pathStore is null)
        {
            return;
        }

        if (!MatchesDefaultDatabasePaths(
                new ViewerPathSelection(
                    scorePath,
                    masterPath,
                    catalogPath,
                    defaultDatabasePaths.Environment)))
        {
            return;
        }

        try
        {
            pathStore.Save(
                new ViewerPathSelection(
                    scorePath,
                    masterPath,
                    catalogPath,
                    defaultDatabasePaths.Environment));
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            HasSaveStatus = true;
            SaveStatusTitle = "DBは読み込みましたがpathを保存できませんでした";
            SaveStatusMessage =
                $"次回起動時は現在の環境の既定pathを使います。{exception.Message}";
        }
    }

    private bool MatchesDefaultDatabasePaths(ViewerPathSelection selection) =>
        selection.Environment == defaultDatabasePaths.Environment &&
        SamePath(selection.ScoreDatabasePath, defaultDatabasePaths.ScoreDatabasePath) &&
        SamePath(selection.MasterDatabasePath, defaultDatabasePaths.MasterDatabasePath) &&
        SamePath(selection.CatalogDatabasePath, defaultDatabasePaths.JacketCatalogDatabasePath);

    private static bool SamePath(string left, string right)
    {
        try
        {
            return string.Equals(
                Path.GetFullPath(left),
                Path.GetFullPath(right),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static string SafeFullPath(string path)
    {
        try
        {
            return string.IsNullOrWhiteSpace(path) ? "—" : Path.GetFullPath(path);
        }
        catch (ArgumentException)
        {
            return path;
        }
    }

    private static (string Title, string Message) Present(PersonalScoreDbWorkflowResult result)
    {
        var reason = result.Reasons.Count == 0 ? "理由はありません。" : string.Join(" / ", result.Reasons);
        return result.WorkflowStatus switch
        {
            "excluded" => ("保存対象外です", $"play履歴には追加していません。{reason}"),
            "duplicate" => ("重複するプレーです", $"play履歴には追加していません。{reason}"),
            "unresolved" => ("正式保存値が未解決です", $"DBやartifactは変更していません。{reason}"),
            "invalid" => ("workflow入力が不正です", $"DBやartifactは変更していません。{reason}"),
            "db_rejected" => ("保存先DBを使用できません", $"DBは変更していません。{reason}"),
            "artifact_failed" or "artifact_conflict" =>
                ("解析artifactを保存できません", $"DBは変更していません。{reason}"),
            "artifact_created_db_failed" =>
                ("DB保存に失敗しました", $"解析artifactは作成済みですが、play保存は成功していません。{reason}"),
            _ => ("保存workflowに失敗しました", reason),
        };
    }

    private static void Replace<T>(ObservableCollection<T> collection, IEnumerable<T> values)
    {
        collection.Clear();
        foreach (var value in values)
        {
            collection.Add(value);
        }
    }

    private void ApplyMonitoringProgress(long sessionId, CaptureSessionProgress progress)
    {
        if (!CanApplyMonitoringCallback(sessionId))
        {
            return;
        }
        MonitoringTarget = progress.Target.DisplayName;
        MonitoringTargetSize = progress.Target.Width > 0 && progress.Target.Height > 0
            ? $"{progress.Target.Width} x {progress.Target.Height}"
            : "—";
        MonitoringFrameCount = progress.FrameCount;
        MonitoringSampledFrameCount = progress.SampledFrameCount;
        MonitoringResultFrameCount = progress.ResultFrameCount;
        MonitoringConfirmedCandidateCount = progress.ConfirmedCandidateCount;
        MonitoringDiscardedFrameCount = progress.DiscardedFrameCount;
        MonitoringPendingCandidateCount = progress.PendingCandidateCount;
        MonitoringCandidateQueueDropCount = progress.CandidateQueueDropCount;
        monitoringStartedAtUtc = progress.StartedAtUtc;
        monitoringLatestEventAtUtc = progress.LatestEventAtUtc;
        OnPropertyChanged(nameof(MonitoringStartedAtDisplay));
        OnPropertyChanged(nameof(MonitoringLatestEventAtDisplay));
        OnPropertyChanged(nameof(MonitoringResultsDisplay));
        SetMonitoringState(
            MonitoringState.Monitoring,
            string.IsNullOrWhiteSpace(progress.StatusMessage)
                ? "frameを取得しています。"
                : progress.StatusMessage);
        if (!string.IsNullOrWhiteSpace(progress.StatusMessage))
        {
            CaptureStatusMessage = progress.StatusMessage;
        }
    }

    private void ApplyCaptureCompletion(long sessionId, CaptureSessionOperationResult result)
    {
        if (Volatile.Read(ref activeMonitoringSession) != sessionId || applicationExitRequested)
        {
            return;
        }
        var state = result.Status switch
        {
            CaptureOperationStatus.Saved or CaptureOperationStatus.Cancelled => MonitoringState.Stopped,
            CaptureOperationStatus.TargetClosed => MonitoringState.TargetClosed,
            CaptureOperationStatus.Resized => MonitoringState.Resized,
            CaptureOperationStatus.DeviceLost => MonitoringState.DeviceLost,
            CaptureOperationStatus.AlreadyRunning => MonitoringState.Monitoring,
            _ => MonitoringState.CaptureFailed,
        };
        var message = result.Status switch
        {
            CaptureOperationStatus.Saved => "自動記録を止めました。",
            CaptureOperationStatus.TargetClosed when IsAutomaticMonitoringEnabled && !automaticMonitoringManuallyStopped =>
                "ゲーム画面が閉じたため、自動記録を止めました。ゲームを開き直すと再開します。",
            CaptureOperationStatus.TargetClosed => "ゲーム画面が閉じたため、自動記録を止めました。ゲームを開き直してから、自動記録を始めてください。",
            CaptureOperationStatus.Failed when CurrentMonitoringState is MonitoringState.Starting or MonitoringState.SelectingTarget =>
                "自動記録を始められませんでした。アプリを再起動してお試しください。",
            _ => result.UserMessage,
        };
        SetMonitoringState(state, message);
    }

    private bool CanApplyMonitoringCallback(long sessionId) =>
        Volatile.Read(ref activeMonitoringSession) == sessionId &&
        IsContinuousCapturing &&
        !applicationExitRequested &&
        CurrentMonitoringState is MonitoringState.Starting or
            MonitoringState.SelectingTarget or MonitoringState.Monitoring;

    private bool CanRunMonitoringWork(long sessionId, CancellationToken cancellationToken) =>
        Volatile.Read(ref activeMonitoringSession) == sessionId &&
        IsContinuousCapturing &&
        !applicationExitRequested &&
        !cancellationToken.IsCancellationRequested &&
        CurrentMonitoringState is MonitoringState.Starting or MonitoringState.SelectingTarget or
            MonitoringState.Monitoring or MonitoringState.Stopping;

    private void RecordWorkflowResult(CaptureSaveWorkflowResult result, bool workflowFailed)
    {
        PublishLevelRecognitionDiagnostics(result);
        PublishUnresolvedCaptureNotifications(result);
        var counts = new Dictionary<string, int>(result.StatusCounts);
        if (result.Status == "analysis_failed" && !counts.ContainsKey("analysis_failed"))
        {
            counts["analysis_failed"] = 1;
        }
        MonitoringResults = MonitoringResultSummary.FromWorkflow(
            counts,
            workflowFailed,
            DateTimeOffset.UtcNow,
            result.Reasons);
        LogCaptureWorkflowReasons(result);
        SetMonitoringState(
            workflowFailed ? MonitoringState.WorkflowFailed : MonitoringState.Stopped,
            workflowFailed ? "記録できなかったプレーがあります。" : "自動記録を止めました。");
    }

    private void LogCaptureWorkflowReasons(CaptureSaveWorkflowResult result)
    {
        if (result.Reasons.Count > 0)
        {
            releaseLog?.Information("capture_save_reasons", string.Join(" / ", result.Reasons));
        }
    }

    private void RecordWorkflowFailure(string reason, string message = "記録できなかったプレーがあります。")
    {
        MonitoringResults = MonitoringResultSummary.FromWorkflow(
            new Dictionary<string, int>(),
            workflowFailed: true,
            DateTimeOffset.UtcNow,
            [reason]);
        releaseLog?.Information("capture_save_failed", reason);
        SetMonitoringState(MonitoringState.WorkflowFailed, message);
    }

    private void ResetMonitoringSession()
    {
        MonitoringTarget = "未選択";
        MonitoringTargetSize = "—";
        MonitoringFrameCount = 0;
        MonitoringSampledFrameCount = 0;
        MonitoringResultFrameCount = 0;
        MonitoringConfirmedCandidateCount = 0;
        MonitoringDiscardedFrameCount = 0;
        MonitoringPendingCandidateCount = 0;
        MonitoringCandidateQueueDropCount = 0;
        monitoringStartedAtUtc = null;
        monitoringLatestEventAtUtc = null;
        MonitoringResults = MonitoringResultSummary.Empty;
        unresolvedCaptureNotificationEventIds.Clear();
        ClearUnresolvedNotificationDisplay();
        OnPropertyChanged(nameof(MonitoringResultsDisplay));
        OnPropertyChanged(nameof(MonitoringStartedAtDisplay));
        OnPropertyChanged(nameof(MonitoringLatestEventAtDisplay));
    }

    private void SetMonitoringState(MonitoringState state, string reason)
    {
        MonitoringReason = string.IsNullOrWhiteSpace(reason) ? "—" : reason;
        CurrentMonitoringState = state;
    }

    private static string FormatMonitoringTime(DateTimeOffset? value) =>
        value is null ? "—" : value.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    private static LocalizedOption? FindOption(
        IReadOnlyList<LocalizedOption> options,
        string code) =>
        options.FirstOrDefault(option => string.Equals(
            option.Code,
            code,
            StringComparison.Ordinal));

    private sealed class CallbackProgress<T>(
        Action<T> callback,
        SynchronizationContext? synchronizationContext) : IProgress<T>
    {
        public void Report(T value)
        {
            if (synchronizationContext is null ||
                ReferenceEquals(SynchronizationContext.Current, synchronizationContext))
            {
                callback(value);
                return;
            }
            synchronizationContext.Send(_ => callback(value), null);
        }
    }

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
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
